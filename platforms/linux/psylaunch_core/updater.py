"""Transactional GitHub Releases Self-Updater with strict HTTPS allowlist, SHA-256 verification, and rollback."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import tarfile
import threading
import urllib.error
import urllib.parse
import urllib.request
import uuid
from dataclasses import dataclass, field
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Any, Callable, Mapping

ALLOWED_UPDATE_HOSTS = frozenset(
    {
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    }
)

DEFAULT_API_MAX_BYTES = 4 * 1024 * 1024
DEFAULT_MAX_ASSET_BYTES = 256 * 1024 * 1024
DEFAULT_STREAM_TIMEOUT_SEC = 60.0
WATCHDOG_STARTED_ENV = "PSYLAUNCH_UPDATE_STARTED"
_STREAM_CHUNK_BYTES = 64 * 1024

_SEMVER_RE = re.compile(r"^[vV]?(\d+)\.(\d+)\.(\d+)(?:-(alpha|beta|rc)\.(\d+))?(?:\+.*)?$")
_SINGLE_OS_TAG_RE = re.compile(
    r"-(?:windows|win32|win64|macos|darwin|osx|linux|appimage|flatpak|ci|test|nightly|dev)(?:[._-]|$)",
    re.IGNORECASE,
)
_SHA256_LINE_RE = re.compile(r"^([0-9a-fA-F]{64})\s+\*?(\S+)$")


def is_trusted_github_url(url: str) -> bool:
    """Only allow https:// URLs on official GitHub release hosts with no embedded userinfo."""
    if not url or not isinstance(url, str):
        return False
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme != "https":
        return False
    if parsed.username or parsed.password:
        return False
    host = (parsed.hostname or "").lower()
    return host in ALLOWED_UPDATE_HOSTS


_WINDOWS_RESERVED_NAMES = frozenset(
    {"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(1, 10)), *(f"LPT{i}" for i in range(1, 10))}
)


def is_safe_asset_name(name: str) -> bool:
    if not isinstance(name, str) or not name or len(name) > 255:
        return False
    if name in (".", "..") or name != name.strip() or name.endswith(".") or name.endswith(" "):
        return False
    for ch in name:
        code = ord(ch)
        if code < 32 or code == 127 or ch in ("/", "\\", ":"):
            return False
    stem = name.split(".", 1)[0].upper()
    if stem in _WINDOWS_RESERVED_NAMES:
        return False
    return True


def validate_safe_asset_name(name: str) -> str:
    if not is_safe_asset_name(name):
        raise ValueError(f"Unsafe release asset filename rejected: {name!r}")
    return name


def safe_asset_download_path(updates_dir: Path, asset_name: str) -> Path:
    safe_name = validate_safe_asset_name(asset_name)
    base_dir = updates_dir.resolve()
    candidate = updates_dir / safe_name
    if candidate.is_symlink():
        raise ValueError(f"Unsafe release asset symlink destination rejected: {safe_name!r}")
    if candidate.resolve().parent != base_dir:
        raise ValueError(f"Release asset path escapes updates directory: {safe_name!r}")
    return candidate


def is_github_api_url(url: str) -> bool:
    if not url or not isinstance(url, str):
        return False
    parsed = urllib.parse.urlparse(url)
    if parsed.scheme != "https":
        return False
    if parsed.username or parsed.password:
        return False
    try:
        port = parsed.port
    except ValueError:
        return False
    if port not in (None, 443):
        return False
    return (parsed.hostname or "").lower() == "api.github.com"


def resolve_github_token(
    env: Mapping[str, str] | None = None,
    gh_token_runner: Callable[[], str | None] | None = None,
) -> str | None:
    source = os.environ if env is None else env
    for key in ("PSYLAUNCH_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN"):
        val = str(source.get(key) or "").strip()
        if val and "\n" not in val and "\r" not in val:
            return val
    if gh_token_runner is not None:
        try:
            tok = str(gh_token_runner() or "").strip()
            return tok if tok and "\n" not in tok and "\r" not in tok else None
        except Exception:
            return None
    try:
        proc = subprocess.run(
            ["gh", "auth", "token"],
            capture_output=True,
            text=True,
            timeout=2.0,
            check=False,
        )
        if proc.returncode == 0:
            tok = (proc.stdout or "").strip()
            if tok and "\n" not in tok and "\r" not in tok:
                return tok
    except (OSError, subprocess.SubprocessError):
        return None
    return None


class _TrustedRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        resolved = urllib.parse.urljoin(req.full_url, newurl)
        if not is_trusted_github_url(resolved):
            raise ValueError(f"Blocked untrusted redirect URL: {resolved}")
        new_req = super().redirect_request(req, fp, code, msg, headers, resolved)
        if new_req is not None and not is_github_api_url(resolved):
            new_req.remove_header("Authorization")
        return new_req


def parse_semver(tag: str) -> tuple[int, int, int, int, int]:
    """Parse a release tag into (major, minor, patch, rank, pre_num)."""
    m = _SEMVER_RE.match((tag or "").strip())
    if not m:
        return (0, 0, 0, 0, 0)
    major, minor, patch = int(m.group(1)), int(m.group(2)), int(m.group(3))
    kind = (m.group(4) or "").lower()
    pre_num = int(m.group(5) or 0)
    ranks = {"": 3, "rc": 2, "beta": 1, "alpha": 0}
    return (major, minor, patch, ranks.get(kind, 0), pre_num)


def compare_semver(a: str, b: str) -> int:
    ta = parse_semver(a)
    tb = parse_semver(b)
    if ta < tb:
        return -1
    if ta > tb:
        return 1
    return 0


def is_single_os_test_tag(tag: str) -> bool:
    return bool(_SINGLE_OS_TAG_RE.search((tag or "").strip()))


def parse_sha256_sums(content: str) -> dict[str, str]:
    out: dict[str, str] = {}
    for line in (content or "").splitlines():
        m = _SHA256_LINE_RE.match(line.strip())
        if m:
            out[Path(m.group(2)).name] = m.group(1).lower()
    return out


class UpdateCanceledError(RuntimeError):
    """Raised when the user cancels an active update download or install."""


@dataclass(frozen=True)
class ReleaseAsset:
    name: str
    url: str
    sha256: str | None = None
    size: int = 0


@dataclass(frozen=True)
class ReleaseUpdate:
    tag: str
    title: str
    notes: str
    html_url: str
    prerelease: bool = False
    assets: tuple[ReleaseAsset, ...] = ()


@dataclass(frozen=True)
class HttpFetchResult:
    status_code: int
    body: bytes
    final_url: str
    etag: str = ""
    rate_limit_remaining: int | None = None
    rate_limit_reset: int | None = None
    retry_after: int | None = None


@dataclass(frozen=True)
class UpdateCheckResult:
    status: str  # "ok" | "not_modified" | "rate_limited"
    update: ReleaseUpdate | None
    etag: str = ""
    rate_limit_reset_utc: str = ""


@dataclass(frozen=True)
class InstallMode:
    can_self_install: bool
    mode: str  # "tar_swap" | "flatpak_portal" | "app_swap" | "windows_installer" | "open_release_page"
    reason: str = ""


def _parse_int_header(headers: Any, key: str) -> int | None:
    if headers is None:
        return None
    val = headers.get(key)
    if val is None:
        return None
    try:
        return int(str(val).strip())
    except ValueError:
        return None


def _read_bounded_stream(stream: Any, max_bytes: int) -> bytes:
    buf = bytearray()
    while True:
        chunk = stream.read(_STREAM_CHUNK_BYTES)
        if not chunk:
            break
        buf.extend(chunk)
        if len(buf) > max_bytes:
            raise ValueError(f"Update response exceeded maximum allowed size ({max_bytes} bytes).")
    return bytes(buf)


def fetch_trusted_http(
    url: str,
    *,
    headers: dict[str, str] | None = None,
    timeout: float = 20.0,
    max_bytes: int = DEFAULT_API_MAX_BYTES,
    http_fetcher: Callable[[str, dict[str, str]], HttpFetchResult] | None = None,
) -> HttpFetchResult:
    if not is_trusted_github_url(url):
        raise ValueError(f"Blocked untrusted update URL: {url}")
    req_headers = dict(headers or {"User-Agent": "Psylaunch-Updater/1.0"})
    if not is_github_api_url(url):
        for k in list(req_headers.keys()):
            if k.lower() == "authorization":
                del req_headers[k]
    if http_fetcher is not None:
        res = http_fetcher(url, req_headers)
        if not is_trusted_github_url(res.final_url):
            raise ValueError(f"Blocked untrusted redirect destination: {res.final_url}")
        if len(res.body) > max_bytes:
            raise ValueError(f"Update response exceeded maximum allowed size ({max_bytes} bytes).")
        return res

    req = urllib.request.Request(url, headers=req_headers)
    opener = urllib.request.build_opener(_TrustedRedirectHandler())
    try:
        with opener.open(req, timeout=timeout) as resp:
            final_url = resp.geturl()
            if not is_trusted_github_url(final_url):
                raise ValueError(f"Blocked untrusted final URL: {final_url}")
            cl = _parse_int_header(resp.headers, "Content-Length")
            if cl is not None and cl > max_bytes:
                raise ValueError(f"Update response exceeded maximum allowed size ({max_bytes} bytes).")
            body = _read_bounded_stream(resp, max_bytes)
            return HttpFetchResult(
                status_code=int(getattr(resp, "status", 200)),
                body=body,
                final_url=final_url,
                etag=str(resp.headers.get("ETag") or "").strip(),
                rate_limit_remaining=_parse_int_header(resp.headers, "X-RateLimit-Remaining"),
                rate_limit_reset=_parse_int_header(resp.headers, "X-RateLimit-Reset"),
                retry_after=_parse_int_header(resp.headers, "Retry-After"),
            )
    except urllib.error.HTTPError as err:
        code = int(err.code)
        final_url = err.geturl() or url
        err_headers = err.headers
        etag = str(err_headers.get("ETag") or "").strip() if err_headers else ""
        remaining = _parse_int_header(err_headers, "X-RateLimit-Remaining")
        reset = _parse_int_header(err_headers, "X-RateLimit-Reset")
        retry_after = _parse_int_header(err_headers, "Retry-After")
        if code in (304, 403, 429):
            return HttpFetchResult(
                status_code=code,
                body=b"",
                final_url=final_url if is_trusted_github_url(final_url) else url,
                etag=etag,
                rate_limit_remaining=remaining,
                rate_limit_reset=reset,
                retry_after=retry_after,
            )
        raise


def _default_fetch(url: str, headers: dict[str, str], max_bytes: int = DEFAULT_API_MAX_BYTES) -> tuple[bytes, str]:
    res = fetch_trusted_http(url, headers=headers, max_bytes=max_bytes)
    if res.status_code >= 400:
        raise urllib.error.HTTPError(url, res.status_code, f"HTTP {res.status_code}", hdrs=None, fp=None)  # type: ignore[arg-type]
    return res.body, res.final_url


def fetch_trusted_bytes(
    url: str,
    *,
    headers: dict[str, str] | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
    max_bytes: int = DEFAULT_API_MAX_BYTES,
) -> bytes:
    if not is_trusted_github_url(url):
        raise ValueError(f"Blocked untrusted update URL: {url}")
    req_headers = dict(headers or {"User-Agent": "Psylaunch-Updater/1.0"})
    if fetcher is not None:
        data, final_url = fetcher(url, req_headers)
    else:
        data, final_url = _default_fetch(url, req_headers, max_bytes=max_bytes)
    if not is_trusted_github_url(final_url):
        raise ValueError(f"Blocked untrusted redirect destination: {final_url}")
    if len(data) > max_bytes:
        raise ValueError(f"Update response exceeded maximum allowed size ({max_bytes} bytes).")
    return data


def _compute_rate_limit_reset_utc(res: HttpFetchResult, now_utc: datetime) -> str:
    target = now_utc + timedelta(seconds=300)
    if res.retry_after is not None and res.retry_after > 0:
        wait = max(60, min(3600, int(res.retry_after)))
        target = now_utc + timedelta(seconds=wait)
    elif res.rate_limit_reset is not None and res.rate_limit_reset > 0:
        try:
            reset_dt = datetime.fromtimestamp(res.rate_limit_reset, tz=timezone.utc)
            delta = (reset_dt - now_utc).total_seconds()
            wait = max(60, min(3600, int(delta)))
            target = now_utc + timedelta(seconds=wait)
        except (OverflowError, OSError, ValueError):
            target = now_utc + timedelta(seconds=300)
    return target.strftime("%Y-%m-%dT%H:%M:%SZ")


def _load_releases_cache(cache_path: Path | None, repository: str) -> list[dict[str, Any]] | None:
    if cache_path is None or not cache_path.is_file():
        return None
    try:
        obj = json.loads(cache_path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError):
        return None
    if not isinstance(obj, dict) or obj.get("repository") != repository:
        return None
    rels = obj.get("releases")
    return rels if isinstance(rels, list) else None


def _sanitize_cached_releases(releases: list[Any]) -> list[dict[str, Any]]:
    clean: list[dict[str, Any]] = []
    for rel in releases:
        if not isinstance(rel, dict):
            continue
        tag = str(rel.get("tag_name") or "").strip()
        if not tag or parse_semver(tag) == (0, 0, 0, 0, 0):
            continue
        html_raw = str(rel.get("html_url") or "")
        safe_html = html_raw if is_trusted_github_url(html_raw) else ""
        clean_assets: list[dict[str, Any]] = []
        raw_assets = rel.get("assets")
        if isinstance(raw_assets, list):
            for a in raw_assets:
                if not isinstance(a, dict):
                    continue
                asset_name = str(a.get("name") or "")
                if not is_safe_asset_name(asset_name):
                    continue
                dl_raw = str(a.get("browser_download_url") or "")
                safe_dl = dl_raw if is_trusted_github_url(dl_raw) else ""
                raw_size = a.get("size")
                size_int = int(raw_size) if isinstance(raw_size, int) and not isinstance(raw_size, bool) and raw_size >= 0 else 0
                raw_digest = str(a.get("digest") or "").strip()
                safe_digest = ""
                if raw_digest.lower().startswith("sha256:"):
                    cand = raw_digest[7:].strip().lower()
                    if re.fullmatch(r"[0-9a-f]{64}", cand):
                        safe_digest = f"sha256:{cand}"
                clean_assets.append(
                    {
                        "name": asset_name,
                        "browser_download_url": safe_dl,
                        "size": size_int,
                        "digest": safe_digest,
                    }
                )
        clean.append(
            {
                "tag_name": tag,
                "name": str(rel.get("name") or ""),
                "body": str(rel.get("body") or ""),
                "html_url": safe_html,
                "draft": bool(rel.get("draft")),
                "prerelease": bool(rel.get("prerelease")),
                "assets": clean_assets,
            }
        )
    return clean


def _save_releases_cache(cache_path: Path | None, repository: str, releases: list[dict[str, Any]]) -> None:
    if cache_path is None:
        return
    try:
        clean_releases = _sanitize_cached_releases(releases)
        cache_path.parent.mkdir(parents=True, exist_ok=True)
        tmp = cache_path.with_name(cache_path.name + ".tmp")
        tmp.write_text(json.dumps({"repository": repository, "releases": clean_releases}, indent=2) + "\n", encoding="utf-8")
        os.replace(tmp, cache_path)
    except OSError:
        pass


def select_latest_release(
    releases: list[dict[str, Any]],
    current_tag: str,
    *,
    asset_prefix: str = "",
    include_prereleases: bool = False,
    repository: str = "coreydwillis/Psylaunch",
) -> ReleaseUpdate | None:
    best_tuple = parse_semver(current_tag)
    best: ReleaseUpdate | None = None
    low_prefix = (asset_prefix or "").lower()

    for rel in releases:
        if not isinstance(rel, dict) or rel.get("draft"):
            continue
        is_pre = bool(rel.get("prerelease"))
        if is_pre and not include_prereleases:
            continue
        tag = str(rel.get("tag_name") or "").strip()
        if not tag or is_single_os_test_tag(tag):
            continue
        ver = parse_semver(tag)
        if ver == (0, 0, 0, 0, 0) or ver <= best_tuple:
            continue

        raw_assets = [a for a in (rel.get("assets") or []) if isinstance(a, dict)]
        non_sum_names = [str(a.get("name") or "").lower() for a in raw_assets if str(a.get("name") or "").upper() != "SHA256SUMS"]
        if low_prefix and non_sum_names and not any(n.startswith(low_prefix) for n in non_sum_names):
            continue

        assets: list[ReleaseAsset] = []
        for a in raw_assets:
            name = str(a.get("name") or "")
            dl = str(a.get("browser_download_url") or "")
            if not is_safe_asset_name(name) or not is_trusted_github_url(dl):
                continue
            digest = a.get("digest")
            sha: str | None = None
            if isinstance(digest, str) and digest.lower().startswith("sha256:"):
                cand = digest[7:].strip().lower()
                if re.fullmatch(r"[0-9a-f]{64}", cand):
                    sha = cand
            raw_size = a.get("size")
            size_int = int(raw_size) if isinstance(raw_size, int) and not isinstance(raw_size, bool) and raw_size > 0 else 0
            assets.append(ReleaseAsset(name=name, url=dl, sha256=sha, size=size_int))

        html_url = str(rel.get("html_url") or "")
        safe_html = html_url if is_trusted_github_url(html_url) else f"https://github.com/{repository}/releases"
        best_tuple = ver
        best = ReleaseUpdate(
            tag=tag,
            title=str(rel.get("name") or tag),
            notes=str(rel.get("body") or "").strip(),
            html_url=safe_html,
            prerelease=is_pre,
            assets=tuple(assets),
        )
    return best


def _detect_host_arch() -> str:
    import platform as _plat

    mach = (_plat.machine() or "").lower()
    if mach in ("arm64", "aarch64", "arm64e"):
        return "arm64"
    return "x64"


def select_platform_asset(
    update: ReleaseUpdate,
    platform_name: str,
    asset_prefix: str = "",
    arch: str | None = None,
) -> ReleaseAsset | None:
    low_prefix = (asset_prefix or "").lower()
    exts = {
        "linux": (".tar.xz", ".tar.gz"),
        "macos": (".dmg",),
        "windows": (".exe", ".zip"),
    }.get(platform_name, (".tar.xz",))
    target_arch = (arch or _detect_host_arch()).lower()
    if target_arch in ("aarch64", "arm64e"):
        target_arch = "arm64"
    elif target_arch in ("x86_64", "amd64"):
        target_arch = "x64"

    want_tokens = ("arm64", "aarch64") if target_arch == "arm64" else ("x64", "x86_64", "amd64")
    other_tokens = ("x64", "x86_64", "amd64") if target_arch == "arm64" else ("arm64", "aarch64")
    other_platforms = {
        "linux": ("windows", "win32", "win64", "macos", "darwin"),
        "macos": ("windows", "win32", "win64", "linux"),
        "windows": ("macos", "darwin", "linux"),
    }.get(platform_name, ())

    neutral: ReleaseAsset | None = None
    for asset in update.assets:
        low = asset.name.lower()
        if low_prefix and not low.startswith(low_prefix):
            continue
        if not any(low.endswith(ext) for ext in exts):
            continue
        if any(op in low for op in other_platforms):
            continue
        if any(ot in low for ot in other_tokens):
            continue
        if any(wt in low for wt in want_tokens):
            return asset
        if neutral is None:
            neutral = asset
    return neutral


def check_for_updates_detailed(
    repository: str,
    current_tag: str,
    *,
    asset_prefix: str = "",
    include_prereleases: bool = False,
    etag: str = "",
    rate_limit_reset_utc: str = "",
    cache_path: Path | None = None,
    now_utc: datetime | None = None,
    http_fetcher: Callable[[str, dict[str, str]], HttpFetchResult] | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
    env: Mapping[str, str] | None = None,
    gh_token_runner: Callable[[], str | None] | None = None,
) -> UpdateCheckResult:
    now = now_utc or datetime.now(timezone.utc)
    if rate_limit_reset_utc:
        try:
            reset_dt = datetime.fromisoformat(rate_limit_reset_utc.replace("Z", "+00:00"))
            if reset_dt.tzinfo is None:
                reset_dt = reset_dt.replace(tzinfo=timezone.utc)
            if reset_dt > now:
                return UpdateCheckResult("rate_limited", None, etag=etag, rate_limit_reset_utc=rate_limit_reset_utc)
        except ValueError:
            pass

    url = f"https://api.github.com/repos/{repository}/releases?per_page=15"
    headers = {"User-Agent": "Psylaunch-Updater/1.0", "Accept": "application/vnd.github+json"}
    token = resolve_github_token(env=env, gh_token_runner=gh_token_runner)
    if token and is_github_api_url(url):
        headers["Authorization"] = f"Bearer {token}"

    cached = _load_releases_cache(cache_path, repository)
    if etag and cached is not None:
        headers["If-None-Match"] = etag

    if http_fetcher is None and fetcher is not None:
        raw = fetch_trusted_bytes(url, headers=headers, fetcher=fetcher)
        releases = json.loads(raw.decode("utf-8"))
        if not isinstance(releases, list):
            return UpdateCheckResult("ok", None, etag=etag, rate_limit_reset_utc="")
        _save_releases_cache(cache_path, repository, releases)
        found = select_latest_release(
            releases,
            current_tag,
            asset_prefix=asset_prefix,
            include_prereleases=include_prereleases,
            repository=repository,
        )
        return UpdateCheckResult("ok", found, etag=etag, rate_limit_reset_utc="")

    res = fetch_trusted_http(url, headers=headers, http_fetcher=http_fetcher)
    if res.status_code == 304 and cached is not None:
        found = select_latest_release(
            cached,
            current_tag,
            asset_prefix=asset_prefix,
            include_prereleases=include_prereleases,
            repository=repository,
        )
        return UpdateCheckResult("not_modified", found, etag=res.etag or etag, rate_limit_reset_utc="")
    if res.status_code == 429 or (
        res.status_code == 403 and (res.rate_limit_remaining == 0 or res.retry_after is not None)
    ):
        reset_iso = _compute_rate_limit_reset_utc(res, now)
        return UpdateCheckResult("rate_limited", None, etag=etag, rate_limit_reset_utc=reset_iso)
    if res.status_code >= 400:
        raise urllib.error.HTTPError(url, res.status_code, f"HTTP {res.status_code}", hdrs=None, fp=None)  # type: ignore[arg-type]

    releases = json.loads(res.body.decode("utf-8"))
    if not isinstance(releases, list):
        return UpdateCheckResult("ok", None, etag=res.etag or etag, rate_limit_reset_utc="")
    _save_releases_cache(cache_path, repository, releases)
    found = select_latest_release(
        releases,
        current_tag,
        asset_prefix=asset_prefix,
        include_prereleases=include_prereleases,
        repository=repository,
    )
    return UpdateCheckResult("ok", found, etag=res.etag or etag, rate_limit_reset_utc="")


def check_for_updates(
    repository: str,
    current_tag: str,
    *,
    asset_prefix: str = "",
    include_prereleases: bool = False,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
    env: Mapping[str, str] | None = None,
    gh_token_runner: Callable[[], str | None] | None = None,
) -> ReleaseUpdate | None:
    return check_for_updates_detailed(
        repository,
        current_tag,
        asset_prefix=asset_prefix,
        include_prereleases=include_prereleases,
        fetcher=fetcher,
        env=env,
        gh_token_runner=gh_token_runner,
    ).update


def stream_trusted_file(
    url: str,
    dest_path: Path,
    *,
    headers: dict[str, str] | None = None,
    expected_size: int = 0,
    max_bytes: int = DEFAULT_MAX_ASSET_BYTES,
    timeout: float = DEFAULT_STREAM_TIMEOUT_SEC,
    cancel_event: threading.Event | None = None,
    on_progress: Callable[[int, int], None] | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
) -> tuple[str, int]:
    """Stream a trusted GitHub asset directly to disk with SHA-256 hashing, progress, cancellation, and size caps."""
    if not is_trusted_github_url(url):
        raise ValueError(f"Blocked untrusted update URL: {url}")
    if expected_size > 0 and expected_size > max_bytes:
        raise ValueError(f"Asset size {expected_size} exceeds maximum allowed size ({max_bytes} bytes).")
    if cancel_event is not None and cancel_event.is_set():
        raise UpdateCanceledError("Update canceled")

    req_headers = dict(headers or {"User-Agent": "Psylaunch-Updater/1.0"})
    if not is_github_api_url(url):
        for k in list(req_headers.keys()):
            if k.lower() == "authorization":
                del req_headers[k]

    dest_path.parent.mkdir(parents=True, exist_ok=True)
    digest = hashlib.sha256()
    written = 0
    try:
        if fetcher is not None:
            data, final_url = fetcher(url, req_headers)
            if not is_trusted_github_url(final_url):
                raise ValueError(f"Blocked untrusted redirect destination: {final_url}")
            total = expected_size if expected_size > 0 else len(data)
            with open(dest_path, "wb") as out:
                offset = 0
                while offset < len(data):
                    if cancel_event is not None and cancel_event.is_set():
                        raise UpdateCanceledError("Update canceled")
                    chunk = data[offset : offset + _STREAM_CHUNK_BYTES]
                    offset += len(chunk)
                    written += len(chunk)
                    if written > max_bytes:
                        raise ValueError(f"Update download exceeded maximum allowed size ({max_bytes} bytes).")
                    if expected_size > 0 and written > expected_size:
                        raise ValueError(f"Update download exceeded expected asset size ({expected_size} bytes).")
                    out.write(chunk)
                    digest.update(chunk)
                    if on_progress is not None:
                        on_progress(written, total)
            if expected_size > 0 and written != expected_size:
                raise ValueError(f"Asset size mismatch: expected {expected_size}, got {written}")
            return digest.hexdigest(), written

        req = urllib.request.Request(url, headers=req_headers)
        opener = urllib.request.build_opener(_TrustedRedirectHandler())
        with opener.open(req, timeout=timeout) as resp:
            final_url = resp.geturl()
            if not is_trusted_github_url(final_url):
                raise ValueError(f"Blocked untrusted final URL: {final_url}")
            cl = _parse_int_header(resp.headers, "Content-Length")
            if cl is not None and cl > max_bytes:
                raise ValueError(f"Update download exceeded maximum allowed size ({max_bytes} bytes).")
            total = expected_size if expected_size > 0 else (cl if cl is not None and cl > 0 else 0)
            with open(dest_path, "wb") as out:
                while True:
                    if cancel_event is not None and cancel_event.is_set():
                        raise UpdateCanceledError("Update canceled")
                    chunk = resp.read(_STREAM_CHUNK_BYTES)
                    if not chunk:
                        break
                    written += len(chunk)
                    if written > max_bytes:
                        raise ValueError(f"Update download exceeded maximum allowed size ({max_bytes} bytes).")
                    if expected_size > 0 and written > expected_size:
                        raise ValueError(f"Update download exceeded expected asset size ({expected_size} bytes).")
                    out.write(chunk)
                    digest.update(chunk)
                    if on_progress is not None:
                        on_progress(written, total)
        if expected_size > 0 and written != expected_size:
            raise ValueError(f"Asset size mismatch: expected {expected_size}, got {written}")
        return digest.hexdigest(), written
    except BaseException:
        dest_path.unlink(missing_ok=True)
        raise


def verify_and_download_asset(
    update: ReleaseUpdate,
    asset: ReleaseAsset,
    dest_path: Path,
    *,
    expected_sha256: str | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
    max_bytes: int = DEFAULT_MAX_ASSET_BYTES,
    timeout: float = DEFAULT_STREAM_TIMEOUT_SEC,
    cancel_event: threading.Event | None = None,
    on_progress: Callable[[int, int], None] | None = None,
) -> str:
    validate_safe_asset_name(asset.name)
    expected = (expected_sha256 or asset.sha256 or "").strip().lower()
    if not expected:
        sums_asset = next((a for a in update.assets if a.name.upper() == "SHA256SUMS"), None)
        if sums_asset is None:
            raise ValueError("Missing SHA256SUMS checksum manifest for release asset")
        sums_text = fetch_trusted_bytes(sums_asset.url, fetcher=fetcher, max_bytes=DEFAULT_API_MAX_BYTES).decode("utf-8", errors="replace")
        sums = parse_sha256_sums(sums_text)
        expected = sums.get(asset.name, "")
    if not re.fullmatch(r"[0-9a-f]{64}", expected):
        raise ValueError(f"Missing valid SHA-256 digest for {asset.name}")

    dest_path.parent.mkdir(parents=True, exist_ok=True)
    part_path = dest_path.with_name(dest_path.name + ".part")
    try:
        actual, _written = stream_trusted_file(
            asset.url,
            part_path,
            expected_size=asset.size,
            max_bytes=max_bytes,
            timeout=timeout,
            cancel_event=cancel_event,
            on_progress=on_progress,
            fetcher=fetcher,
        )
        if actual != expected:
            raise ValueError(f"SHA-256 mismatch for {asset.name}: expected {expected}, got {actual}")
        os.replace(part_path, dest_path)
        return actual
    except BaseException:
        part_path.unlink(missing_ok=True)
        raise


def detect_install_mode(
    install_path: Path,
    *,
    platform_name: str = "linux",
    flatpak_marker_exists: bool | None = None,
    home_dir: Path | None = None,
) -> InstallMode:
    is_flatpak = Path("/.flatpak-info").is_file() if flatpak_marker_exists is None else flatpak_marker_exists
    text = str(install_path).replace("\\", "/")
    home = str(home_dir or Path.home()).replace("\\", "/").rstrip("/")
    if platform_name == "linux":
        if is_flatpak:
            return InstallMode(True, "flatpak_portal", "")
        if text.startswith("/usr/") or text.startswith("/opt/"):
            return InstallMode(False, "open_release_page", "System-managed install under /usr or /opt; open the release page to update.")
        parent = install_path.parent
        writable = os.access(parent, os.W_OK) if parent.exists() else text.startswith(home + "/.local")
        if not writable:
            return InstallMode(False, "open_release_page", "Install directory is read-only; open the release page to update.")
        return InstallMode(True, "tar_swap", "")
    if platform_name == "macos":
        if "/AppTranslocation/" in text or text.startswith("/Volumes/") or text.startswith(home + "/Downloads/"):
            return InstallMode(False, "open_release_page", "Move the app to /Applications before installing updates.")
        if not os.access(install_path.parent, os.W_OK):
            return InstallMode(False, "open_release_page", "Application directory is not writable.")
        return InstallMode(True, "app_swap", "")
    return InstallMode(True, "windows_installer", "")


def safe_extract_tar_archive(archive_path: Path, dest_dir: Path) -> None:
    """Safely extract a .tar.xz/.tar.gz archive, blocking traversal, escaping links, and special files."""
    if dest_dir.is_symlink() or dest_dir.parent.is_symlink():
        raise ValueError(f"Destination directory must not be or sit under a symlink: {dest_dir}")
    dest_dir.mkdir(parents=True, exist_ok=True)
    if dest_dir.is_symlink():
        raise ValueError(f"Destination directory must not be a symlink: {dest_dir}")
    dest_root = dest_dir.resolve()
    with tarfile.open(archive_path, mode="r:*") as tf:
        for member in tf.getmembers():
            name = member.name.replace("\\", "/")
            if not name or name.startswith("/") or ".." in name.split("/"):
                raise ValueError(f"Unsafe tar member path rejected: {member.name!r}")
            if member.isdev() or member.isfifo():
                raise ValueError(f"Unsupported special file in update archive: {member.name!r}")
            target = (dest_root / name).resolve()
            if not target.is_relative_to(dest_root):
                raise ValueError(f"Tar member escapes destination: {member.name!r}")
            if member.issym() or member.islnk():
                link_target = Path(member.linkname)
                if link_target.is_absolute():
                    raise ValueError(f"Absolute link rejected in update archive: {member.linkname!r}")
                resolved = (target.parent / link_target).resolve()
                if not resolved.is_relative_to(dest_root):
                    raise ValueError(f"Link escapes destination in update archive: {member.linkname!r}")
        for member in tf.getmembers():
            tf.extract(member, path=dest_root, filter="data")


class UpdateTransactionManager:
    """Tracks staged update swaps and rolls back automatically on repeated startup failure."""

    def __init__(self, data_dir: Path) -> None:
        self.data_dir = data_dir
        self.state_path = data_dir / "updates" / "update-state.json"
        self.failed_note_path = data_dir / "updates" / "update-failed-version.txt"

    def _load(self) -> dict[str, Any]:
        if not self.state_path.exists():
            return {}
        try:
            data = json.loads(self.state_path.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError) as exc:
            return {"status": "rollback_failed", "lastError": f"Failed to read update state: {exc}"}
        if not isinstance(data, dict):
            return {"status": "rollback_failed", "lastError": "Update state file is not a JSON object."}
        return data

    def _save(self, state: dict[str, Any]) -> None:
        self.state_path.parent.mkdir(parents=True, exist_ok=True)
        tmp = self.state_path.with_name(self.state_path.name + ".tmp")
        tmp.write_text(json.dumps(state, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        os.replace(tmp, self.state_path)

    def record_pending_boot_verify(
        self,
        *,
        version: str,
        install_path: Path,
        backup_path: Path,
        max_boot_attempts: int = 2,
    ) -> None:
        self._save(
            {
                "status": "pending_boot_verify",
                "version": version,
                "installPath": str(install_path),
                "backupPath": str(backup_path),
                "bootAttempts": 0,
                "maxBootAttempts": max_boot_attempts,
            }
        )

    def on_startup_check(self) -> str:
        """Return 'none' | 'verifying' | 'rolled_back' | 'rollback_failed'."""
        state = self._load()
        if state.get("status") == "rollback_failed":
            return "rollback_failed"
        if state.get("status") != "pending_boot_verify":
            return "none"
        attempts = int(state.get("bootAttempts") or 0) + 1
        max_attempts = int(state.get("maxBootAttempts") or 2)
        state["bootAttempts"] = attempts
        if attempts >= max_attempts:
            install_p = Path(str(state.get("installPath") or ""))
            backup_p = Path(str(state.get("backupPath") or ""))
            if not str(backup_p) or not backup_p.exists():
                state["status"] = "rollback_failed"
                state["lastError"] = "Backup directory missing during startup rollback."
                self._save(state)
                return "rollback_failed"
            failed_p = install_p.with_name(install_p.name + ".failed")
            try:
                if failed_p.exists():
                    shutil.rmtree(failed_p, ignore_errors=True)
                if install_p.exists():
                    install_p.rename(failed_p)
                backup_p.rename(install_p)
            except OSError as exc:
                if failed_p.exists() and not install_p.exists():
                    try:
                        failed_p.rename(install_p)
                    except OSError:
                        pass
                state["status"] = "rollback_failed"
                state["lastError"] = str(exc)
                self._save(state)
                return "rollback_failed"
            shutil.rmtree(failed_p, ignore_errors=True)
            state["status"] = "rolled_back"
            state.pop("lastError", None)
            self._save(state)
            return "rolled_back"
        self._save(state)
        return "verifying"

    def mark_startup_healthy(self) -> None:
        state = self._load()
        if state.get("status") != "pending_boot_verify":
            return
        backup_raw = state.get("backupPath")
        state["status"] = "healthy"
        self._save(state)
        if isinstance(backup_raw, str) and backup_raw:
            bp = Path(backup_raw)
            if bp.is_symlink():
                bp.unlink(missing_ok=True)
            elif bp.is_dir():
                shutil.rmtree(bp, ignore_errors=True)
            elif bp.is_file():
                bp.unlink(missing_ok=True)

    def apply_tar_swap(self, archive_path: Path, install_dir: Path, new_version: str) -> Path:
        """Atomically swap an extracted .tar.xz/.tar.gz update into install_dir with .bak rollback backup."""
        parent = install_dir.parent
        parent.mkdir(parents=True, exist_ok=True)
        new_dir = parent / f".{install_dir.name}.new"
        bak_dir = parent / f".{install_dir.name}.bak"
        if new_dir.is_symlink():
            new_dir.unlink()
        elif new_dir.exists():
            shutil.rmtree(new_dir, ignore_errors=True)
        if bak_dir.is_symlink():
            bak_dir.unlink()
        elif bak_dir.exists():
            shutil.rmtree(bak_dir, ignore_errors=True)
        safe_extract_tar_archive(archive_path, new_dir)
        entries = list(new_dir.iterdir())
        source_dir = entries[0] if len(entries) == 1 and entries[0].is_dir() else new_dir
        self.record_pending_boot_verify(version=new_version, install_path=install_dir, backup_path=bak_dir)
        moved_existing = False
        try:
            if install_dir.exists():
                install_dir.rename(bak_dir)
                moved_existing = True
            source_dir.rename(install_dir)
        except Exception as exc:
            rollback_ok = True
            if moved_existing and bak_dir.exists() and not install_dir.exists():
                try:
                    bak_dir.rename(install_dir)
                except OSError:
                    rollback_ok = False
            shutil.rmtree(new_dir, ignore_errors=True)
            self._save(
                {
                    "status": "failed" if rollback_ok else "rollback_failed",
                    "version": new_version,
                    "installPath": str(install_dir),
                    "backupPath": str(bak_dir),
                    "lastError": str(exc),
                }
            )
            raise
        if new_dir.exists():
            shutil.rmtree(new_dir, ignore_errors=True)
        return install_dir

    _WATCHDOG_SCRIPT = (
        'pid="$1"; started="$2"; inst="$3"; bak="$4"; note="$5"; oldver="$6"; wait_tenths="$7"; state="$8"; shift 8\n'
        'i=0\n'
        'while [ "$pid" -gt 0 ] 2>/dev/null && kill -0 "$pid" 2>/dev/null && [ "$i" -lt 600 ]; do\n'
        '  i=$((i + 1)); sleep 0.1\n'
        'done\n'
        'PSYLAUNCH_UPDATE_STARTED="$started" "$@" >/dev/null 2>&1 &\n'
        'new_pid=$!\n'
        'i=0\n'
        'while [ ! -e "$started" ] && [ "$i" -lt "$wait_tenths" ]; do\n'
        '  i=$((i + 1)); sleep 0.1\n'
        'done\n'
        'if [ -e "$started" ]; then\n'
        '  rm -f "$started"\n'
        '  if [ -n "$bak" ] && [ -e "$bak" ]; then rm -rf "$bak"; fi\n'
        '  exit 0\n'
        'fi\n'
        'kill "$new_pid" 2>/dev/null || true\n'
        'failed="${inst}.failed"\n'
        'rm -rf "$failed" 2>/dev/null || true\n'
        'rb_ok=0\n'
        'if [ -e "$bak" ]; then\n'
        '  mv_ok=1\n'
        '  if [ -e "$inst" ]; then mv "$inst" "$failed" || mv_ok=0; fi\n'
        '  if [ "$mv_ok" -eq 1 ]; then\n'
        '    if mv "$bak" "$inst"; then\n'
        '      rb_ok=1\n'
        '    elif [ -e "$failed" ] && [ ! -e "$inst" ]; then\n'
        '      mv "$failed" "$inst" 2>/dev/null || true\n'
        '    fi\n'
        '  fi\n'
        'fi\n'
        'if [ "$rb_ok" -eq 1 ]; then\n'
        '  rm -rf "$failed" 2>/dev/null || true\n'
        '  mkdir -p "$(dirname "$state")"\n'
        '  printf \'{"status": "rolled_back"}\\n\' > "${state}.tmp" && mv "${state}.tmp" "$state"\n'
        '  mkdir -p "$(dirname "$note")"\n'
        '  printf "%s" "$oldver" > "$note"\n'
        '  "$@" >/dev/null 2>&1 &\n'
        'else\n'
        '  mkdir -p "$(dirname "$state")"\n'
        '  printf \'{"status": "rollback_failed", "lastError": "Watchdog failed to restore backup directory."}\\n\' > "${state}.tmp" && mv "${state}.tmp" "$state"\n'
        '  if [ -e "$inst" ]; then "$@" >/dev/null 2>&1 & fi\n'
        '  exit 1\n'
        'fi\n'
    )

    def launch_watchdog_relaunch(
        self,
        *,
        pid: int,
        launch_argv: list[str],
        install_dir: Path,
        backup_dir: Path,
        old_version: str,
        wait_seconds: int = 120,
        popen_fn: Callable[..., Any] | None = None,
    ) -> Path:
        if not launch_argv:
            raise ValueError("launch_argv must not be empty.")
        updates_dir = self.data_dir / "updates"
        updates_dir.mkdir(parents=True, exist_ok=True)
        started_path = updates_dir / f"watchdog-started-{uuid.uuid4().hex}"
        wait_tenths = max(1, int(wait_seconds) * 10)
        cmd = [
            "/bin/sh",
            "-c",
            self._WATCHDOG_SCRIPT,
            "sh",
            str(max(0, int(pid))),
            str(started_path),
            str(install_dir),
            str(backup_dir),
            str(self.failed_note_path),
            str(old_version or ""),
            str(wait_tenths),
            str(self.state_path),
            *launch_argv,
        ]
        launcher = popen_fn or subprocess.Popen
        launcher(
            cmd,
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            close_fds=True,
            start_new_session=True,
        )
        return started_path

    def confirm_watchdog_started(self) -> bool:
        raw = os.environ.pop(WATCHDOG_STARTED_ENV, "")
        if not raw:
            return False
        updates_dir = (self.data_dir / "updates").resolve()
        candidate = Path(raw)
        if candidate.is_symlink():
            return False
        try:
            resolved_parent = candidate.parent.resolve()
        except OSError:
            return False
        if resolved_parent != updates_dir or not candidate.name.startswith("watchdog-started-"):
            return False
        try:
            updates_dir.mkdir(parents=True, exist_ok=True)
            candidate.write_text("", encoding="utf-8")
        except OSError:
            return False
        self.mark_startup_healthy()
        return True

    def take_failed_update_note(self) -> str | None:
        if not self.failed_note_path.is_file():
            return None
        try:
            text = self.failed_note_path.read_text(encoding="utf-8").strip()
            self.failed_note_path.unlink(missing_ok=True)
        except OSError:
            return None
        state = self._load()
        if state.get("status") == "pending_boot_verify":
            state["status"] = "rolled_back"
            state.pop("lastError", None)
            self._save(state)
        return text[:32] if text else None
