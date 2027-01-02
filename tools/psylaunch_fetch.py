#!/usr/bin/env python3
"""Fetch, verify, and update pinned Psylaunch releases from psylaunch.lock.json (stdlib only)."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tarfile
import tempfile
import urllib.request

HEX_40_RE = re.compile(r"^[0-9a-fA-F]{40}$")
HEX_64_RE = re.compile(r"^[0-9a-fA-F]{64}$")
SEMVER_RE = re.compile(r"^(\d+)\.(\d+)\.(\d+)(?:-(alpha|beta|rc)\.(\d+))?$")


class FetchError(RuntimeError):
    pass


def parse_semver_key(version: str) -> tuple[int, int, int, int, int] | None:
    m = SEMVER_RE.match((version or "").lstrip("v").strip())
    if not m:
        return None
    major, minor, patch = int(m.group(1)), int(m.group(2)), int(m.group(3))
    kind = (m.group(4) or "").lower()
    pre_num = int(m.group(5) or 0)
    ranks = {"": 3, "rc": 2, "beta": 1, "alpha": 0}
    return (major, minor, patch, ranks.get(kind, 0), pre_num)


def _github_api_headers(url: str) -> dict[str, str]:
    headers = {"User-Agent": "Psylaunch-Fetch/1.0", "Accept": "application/vnd.github+json"}
    if url.startswith("https://api.github.com/"):
        token = (os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or "").strip()
        if token:
            headers["Authorization"] = f"Bearer {token}"
    return headers


def validate_lock(lock: dict) -> tuple[str, str, str, str]:
    if not isinstance(lock, dict):
        raise FetchError("psylaunch.lock.json must be a JSON object")
    if lock.get("schemaVersion") != 1:
        raise FetchError("psylaunch.lock.json requires schemaVersion == 1")
    repo = str(lock.get("repo") or "").strip()
    version = str(lock.get("version") or "").strip()
    commit = str(lock.get("commit") or "").strip().lower()
    sha256 = str(lock.get("sha256") or "").strip().lower()
    if not repo or "/" not in repo:
        raise FetchError("Invalid repo in psylaunch.lock.json")
    if not SEMVER_RE.match(version):
        raise FetchError(f"Invalid version in psylaunch.lock.json: {version!r}")
    if not HEX_40_RE.match(commit) or commit == "0" * 40:
        raise FetchError("Invalid or all-zero placeholder commit in psylaunch.lock.json")
    if not HEX_64_RE.match(sha256) or sha256 == "0" * 64:
        raise FetchError("Invalid or all-zero placeholder sha256 in psylaunch.lock.json")
    return repo, version, commit, sha256


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        while True:
            chunk = fh.read(65536)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest().lower()


def _safe_extract_tarball(tar_path: Path, dest_dir: Path) -> None:
    dest_resolved = dest_dir.resolve()
    with tarfile.open(tar_path, mode="r:gz") as tf:
        members = tf.getmembers()
        if not members:
            raise FetchError("Empty tarball")
        # Strip single top-level directory prefix (psylaunch-X.Y.Z/) if uniform
        first_parts = {Path(m.name).parts[0] for m in members if Path(m.name).parts}
        strip_prefix = len(first_parts) == 1
        for m in members:
            raw_parts = Path(m.name).parts
            if not raw_parts:
                continue
            rel_parts = raw_parts[1:] if strip_prefix else raw_parts
            if not rel_parts:
                continue
            if any(p in ("..", "") for p in rel_parts) or Path(m.name).is_absolute():
                raise FetchError(f"Unsafe archive member path: {m.name}")
            target = (dest_resolved / Path(*rel_parts)).resolve()
            if target != dest_resolved and dest_resolved not in target.parents:
                raise FetchError(f"Archive path escapes target: {m.name}")
            if m.issym() or m.islnk():
                link_target = Path(m.linkname)
                if link_target.is_absolute():
                    raise FetchError(f"Absolute link rejected: {m.name} -> {m.linkname}")
                resolved_link = (target.parent / link_target).resolve()
                if resolved_link != dest_resolved and dest_resolved not in resolved_link.parents:
                    raise FetchError(f"Link escapes target directory: {m.name} -> {m.linkname}")
                target.parent.mkdir(parents=True, exist_ok=True)
                if m.issym():
                    os.symlink(m.linkname, target)
                else:
                    os.link(resolved_link, target)
            elif m.isdir():
                target.mkdir(parents=True, exist_ok=True)
            elif m.isfile():
                target.parent.mkdir(parents=True, exist_ok=True)
                src_f = tf.extractfile(m)
                if src_f is None:
                    continue
                with src_f, target.open("wb") as out_f:
                    shutil.copyfileobj(src_f, out_f)
                os.chmod(target, m.mode & 0o777)


def _download_file(url: str, dest: Path) -> None:
    if not url.startswith("https://"):
        raise FetchError(f"Refusing non-HTTPS URL: {url}")
    req = urllib.request.Request(url, headers={"User-Agent": "Psylaunch-Fetch/1.0"})
    with urllib.request.urlopen(req, timeout=30) as resp:
        if resp.status != 200:
            raise FetchError(f"Download failed ({resp.status}) for {url}")
        with dest.open("wb") as out:
            shutil.copyfileobj(resp, out)


def _fetch_json(url: str) -> object:
    if not url.startswith("https://"):
        raise FetchError(f"Refusing non-HTTPS URL: {url}")
    req = urllib.request.Request(url, headers=_github_api_headers(url))
    with urllib.request.urlopen(req, timeout=30) as resp:
        if resp.status != 200:
            raise FetchError(f"GitHub API request failed ({resp.status}) for {url}")
        return json.loads(resp.read().decode("utf-8"))


def resolve_latest_version(repo: str, *, channel: str = "stable", fetcher=None) -> str | None:
    """Return the highest matching semver release version (without leading v) for repo."""
    if channel not in ("stable", "prerelease"):
        raise FetchError(f"Invalid channel: {channel!r}")
    fn = fetcher or _fetch_json
    best_key: tuple[int, int, int, int, int] | None = None
    best_ver: str | None = None
    per_page = 100
    for page in range(1, 21):
        url = f"https://api.github.com/repos/{repo}/releases?per_page={per_page}&page={page}"
        releases = fn(url)
        if not isinstance(releases, list):
            raise FetchError("Unexpected GitHub releases API response")
        if not releases:
            break
        for rel in releases:
            if not isinstance(rel, dict) or rel.get("draft"):
                continue
            is_pre = bool(rel.get("prerelease"))
            if is_pre and channel != "prerelease":
                continue
            tag = str(rel.get("tag_name") or "").strip()
            ver = tag.lstrip("v")
            key = parse_semver_key(ver)
            if key is None:
                continue
            if best_key is None or key > best_key:
                best_key = key
                best_ver = ver
        if len(releases) < per_page:
            break
    return best_ver


def fetch_psylaunch(
    lock_path: Path,
    dest_dir: Path,
    *,
    release_mode: bool = False,
    offline: bool = False,
    tarball_path: Path | None = None,
) -> Path:
    local_override = os.environ.get("PSYLAUNCH_PATH", "").strip()
    if local_override:
        if release_mode:
            raise FetchError("PSYLAUNCH_PATH is forbidden in --release builds")
        override_path = Path(local_override).resolve()
        if not override_path.is_dir():
            raise FetchError(f"PSYLAUNCH_PATH directory does not exist: {override_path}")
        print(f"WARNING: using local PSYLAUNCH_PATH={override_path}", file=sys.stderr)
        return override_path

    lock = json.loads(lock_path.read_text(encoding="utf-8"))
    repo, version, expected_commit, expected_sha = validate_lock(lock)

    dest_dir = dest_dir.resolve()
    dest_dir.parent.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory(dir=str(dest_dir.parent), prefix=".psylaunch-fetch-") as td:
        td_path = Path(td)
        if tarball_path is not None:
            archive = tarball_path.resolve()
            if not archive.is_file():
                raise FetchError(f"Tarball not found: {archive}")
        else:
            tar_name = f"psylaunch-{version}.tar.gz"
            cached = dest_dir.parent / tar_name
            if offline:
                if not cached.is_file():
                    raise FetchError(f"Offline mode requested and cached tarball not found: {cached}")
                archive = cached
            else:
                archive = td_path / tar_name
                url = f"https://github.com/{repo}/releases/download/v{version}/{tar_name}"
                _download_file(url, archive)

        actual_sha = _sha256_file(archive)
        if actual_sha != expected_sha:
            raise FetchError(f"SHA-256 mismatch: expected {expected_sha}, got {actual_sha}")

        stage_dir = td_path / "extracted"
        stage_dir.mkdir(parents=True, exist_ok=True)
        _safe_extract_tarball(archive, stage_dir)

        meta_path = stage_dir / ".psylaunch-release.json"
        if not meta_path.is_file():
            raise FetchError("Missing .psylaunch-release.json in tarball")
        meta = json.loads(meta_path.read_text(encoding="utf-8"))
        tar_commit = str(meta.get("commit") or "").strip().lower()
        if tar_commit != expected_commit:
            raise FetchError(f"Commit mismatch: lockfile expects {expected_commit}, tarball has {tar_commit}")

        if dest_dir.exists():
            shutil.rmtree(dest_dir)
        shutil.move(str(stage_dir), str(dest_dir))
        return dest_dir


def update_lock(
    lock_path: Path,
    *,
    version: str,
    repo: str | None = None,
    tarball_path: Path | None = None,
) -> dict:
    cur = {}
    if lock_path.is_file():
        cur = json.loads(lock_path.read_text(encoding="utf-8"))
    target_repo = (repo or str(cur.get("repo") or "coreydwillis/Psylaunch")).strip()
    ver = version.lstrip("v").strip()
    if not SEMVER_RE.match(ver):
        raise FetchError(f"Invalid version: {ver}")

    with tempfile.TemporaryDirectory(prefix="psylaunch-upd-") as td:
        td_path = Path(td)
        if tarball_path is not None:
            archive = tarball_path.resolve()
        else:
            archive = td_path / f"psylaunch-{ver}.tar.gz"
            url = f"https://github.com/{target_repo}/releases/download/v{ver}/psylaunch-{ver}.tar.gz"
            _download_file(url, archive)
        sha = _sha256_file(archive)
        stage_dir = td_path / "extracted"
        stage_dir.mkdir(parents=True, exist_ok=True)
        _safe_extract_tarball(archive, stage_dir)
        meta = json.loads((stage_dir / ".psylaunch-release.json").read_text(encoding="utf-8"))
        commit = str(meta.get("commit") or "").strip().lower()
        new_lock = {
            "schemaVersion": 1,
            "repo": target_repo,
            "version": ver,
            "commit": commit,
            "sha256": sha,
        }
        validate_lock(new_lock)
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        lock_path.write_text(json.dumps(new_lock, indent=2) + "\n", encoding="utf-8")
        return new_lock


def _write_github_output(out_path: Path | None, values: dict[str, str]) -> None:
    if out_path is None:
        return
    with out_path.open("a", encoding="utf-8") as fh:
        for k, v in values.items():
            fh.write(f"{k}={v}\n")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Fetch or update pinned Psylaunch release")
    sub = parser.add_subparsers(dest="cmd")

    p_fetch = sub.add_parser("fetch", help="Fetch and verify Psylaunch from psylaunch.lock.json")
    p_fetch.add_argument("--lock", default="psylaunch.lock.json")
    p_fetch.add_argument("--dest", default=".psylaunch")
    p_fetch.add_argument("--release", action="store_true", help="Refuse PSYLAUNCH_PATH local overrides")
    p_fetch.add_argument("--offline", action="store_true", help="Use local/cached tarball only")
    p_fetch.add_argument("--tarball", default=None, help="Explicit local tarball path")

    p_upd = sub.add_parser("update", help="Update psylaunch.lock.json to a new release version")
    p_upd.add_argument("--lock", default="psylaunch.lock.json")
    p_upd.add_argument("--version", default=None, help="Target version (X.Y.Z or vX.Y.Z)")
    p_upd.add_argument("--latest", action="store_true", help="Resolve latest release matching --channel")
    p_upd.add_argument("--channel", choices=("stable", "prerelease"), default="stable")
    p_upd.add_argument("--repo", default=None, help="Override GitHub owner/repo")
    p_upd.add_argument("--tarball", default=None, help="Optional local tarball for offline testing")
    p_upd.add_argument("--write-github-output", default=None, help="Optional path to append GitHub Actions outputs")

    args = parser.parse_args(argv)
    try:
        if args.cmd == "update":
            lock_path = Path(args.lock)
            gh_out = Path(args.write_github_output) if args.write_github_output else None
            cur = {}
            if lock_path.is_file():
                cur = json.loads(lock_path.read_text(encoding="utf-8"))
            prev_ver = str(cur.get("version") or "").strip()
            target_repo = (args.repo or str(cur.get("repo") or "coreydwillis/Psylaunch")).strip()

            if args.latest and args.version:
                raise FetchError("Pass either --version or --latest, not both")
            if args.latest:
                target_ver = resolve_latest_version(target_repo, channel=args.channel)
                if not target_ver:
                    print(f"No published {args.channel} releases found for {target_repo}.")
                    _write_github_output(gh_out, {"changed": "false", "previous_version": prev_ver})
                    return 0
            elif args.version:
                target_ver = args.version.lstrip("v").strip()
            else:
                raise FetchError("Specify --version <X.Y.Z> or --latest")

            if prev_ver and prev_ver == target_ver and not args.tarball:
                print(f"Already on Psylaunch {target_ver}.")
                _write_github_output(
                    gh_out,
                    {"changed": "false", "version": target_ver, "tag": f"v{target_ver}", "previous_version": prev_ver},
                )
                return 0

            new_lock = update_lock(
                lock_path,
                version=target_ver,
                repo=target_repo,
                tarball_path=Path(args.tarball) if args.tarball else None,
            )
            _write_github_output(
                gh_out,
                {
                    "changed": "true",
                    "version": new_lock["version"],
                    "tag": f"v{new_lock['version']}",
                    "previous_version": prev_ver,
                },
            )
            print(f"Updated {args.lock} -> {new_lock['version']} ({new_lock['commit'][:12]})")
            return 0
        # Default to fetch
        lock = Path(getattr(args, "lock", "psylaunch.lock.json"))
        dest = Path(getattr(args, "dest", ".psylaunch"))
        tb = getattr(args, "tarball", None)
        out = fetch_psylaunch(
            lock,
            dest,
            release_mode=bool(getattr(args, "release", False)),
            offline=bool(getattr(args, "offline", False)),
            tarball_path=Path(tb) if tb else None,
        )
        print(str(out))
        return 0
    except FetchError as exc:
        print(f"Error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
