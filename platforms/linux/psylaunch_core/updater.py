"""Transactional GitHub Releases Self-Updater with strict HTTPS allowlist, SHA-256 verification, and rollback."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import tarfile
import urllib.parse
import urllib.request
from dataclasses import dataclass, field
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


@dataclass(frozen=True)
class ReleaseAsset:
    name: str
    url: str
    sha256: str | None = None


@dataclass(frozen=True)
class ReleaseUpdate:
    tag: str
    title: str
    notes: str
    html_url: str
    prerelease: bool = False
    assets: tuple[ReleaseAsset, ...] = ()


@dataclass(frozen=True)
class InstallMode:
    can_self_install: bool
    mode: str  # "tar_swap" | "app_swap" | "windows_installer" | "open_release_page"
    reason: str = ""


def _default_fetch(url: str, headers: dict[str, str]) -> tuple[bytes, str]:
    if not is_trusted_github_url(url):
        raise ValueError(f"Blocked untrusted update URL: {url}")
    req = urllib.request.Request(url, headers=headers)
    opener = urllib.request.build_opener(_TrustedRedirectHandler())
    with opener.open(req, timeout=20) as resp:
        final_url = resp.geturl()
        if not is_trusted_github_url(final_url):
            raise ValueError(f"Blocked untrusted final URL: {final_url}")
        return resp.read(), final_url


def fetch_trusted_bytes(
    url: str,
    *,
    headers: dict[str, str] | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
) -> bytes:
    if not is_trusted_github_url(url):
        raise ValueError(f"Blocked untrusted update URL: {url}")
    fn = fetcher or _default_fetch
    data, final_url = fn(url, headers or {"User-Agent": "Psylaunch-Updater/1.0"})
    if not is_trusted_github_url(final_url):
        raise ValueError(f"Blocked untrusted redirect destination: {final_url}")
    return data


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
            if not name or not is_trusted_github_url(dl):
                continue
            digest = a.get("digest")
            sha: str | None = None
            if isinstance(digest, str) and digest.lower().startswith("sha256:"):
                cand = digest[7:].strip().lower()
                if re.fullmatch(r"[0-9a-f]{64}", cand):
                    sha = cand
            assets.append(ReleaseAsset(name=name, url=dl, sha256=sha))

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
    url = f"https://api.github.com/repos/{repository}/releases?per_page=15"
    headers = {"User-Agent": "Psylaunch-Updater/1.0", "Accept": "application/vnd.github+json"}
    token = resolve_github_token(env=env, gh_token_runner=gh_token_runner)
    if token and is_github_api_url(url):
        headers["Authorization"] = f"Bearer {token}"
    raw = fetch_trusted_bytes(url, headers=headers, fetcher=fetcher)
    releases = json.loads(raw.decode("utf-8"))
    if not isinstance(releases, list):
        return None
    return select_latest_release(
        releases,
        current_tag,
        asset_prefix=asset_prefix,
        include_prereleases=include_prereleases,
        repository=repository,
    )


def verify_and_download_asset(
    update: ReleaseUpdate,
    asset: ReleaseAsset,
    dest_path: Path,
    *,
    expected_sha256: str | None = None,
    fetcher: Callable[[str, dict[str, str]], tuple[bytes, str]] | None = None,
) -> str:
    expected = (expected_sha256 or asset.sha256 or "").strip().lower()
    if not expected:
        sums_asset = next((a for a in update.assets if a.name.upper() == "SHA256SUMS"), None)
        if sums_asset is None:
            raise ValueError("Missing SHA256SUMS checksum manifest for release asset")
        sums_text = fetch_trusted_bytes(sums_asset.url, fetcher=fetcher).decode("utf-8", errors="replace")
        sums = parse_sha256_sums(sums_text)
        expected = sums.get(asset.name, "")
    if not re.fullmatch(r"[0-9a-f]{64}", expected):
        raise ValueError(f"Missing valid SHA-256 digest for {asset.name}")

    dest_path.parent.mkdir(parents=True, exist_ok=True)
    part_path = dest_path.with_name(dest_path.name + ".part")
    try:
        data = fetch_trusted_bytes(asset.url, fetcher=fetcher)
        actual = hashlib.sha256(data).hexdigest()
        if actual != expected:
            raise ValueError(f"SHA-256 mismatch for {asset.name}: expected {expected}, got {actual}")
        part_path.write_bytes(data)
        os.replace(part_path, dest_path)
        return actual
    except Exception:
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
            return InstallMode(False, "open_release_page", "Managed Flatpak installs update via the release page or software store.")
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
