#!/usr/bin/env python3
"""Build a deterministic Psylaunch release tarball and SHA256SUMS."""
from __future__ import annotations

import argparse
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import tarfile

ROOT = Path(__file__).resolve().parents[1]

INCLUDE_TOP = (
    "VERSION",
    "LICENSE",
    "core",
    "schemas",
    "platforms",
    "tools",
    "packaging",
    "docs",
)

SKIP_PARTS = {
    ".git",
    ".build",
    "__pycache__",
    ".pytest_cache",
    "bin",
    "obj",
    ".vs",
}


def _should_include(rel: Path) -> bool:
    for part in rel.parts:
        if part in SKIP_PARTS or part.endswith(".pyc"):
            return False
    return True


def _collect_files(repo_root: Path) -> list[Path]:
    files: list[Path] = []
    for top in INCLUDE_TOP:
        p = repo_root / top
        if not p.exists():
            continue
        if p.is_file():
            files.append(p.relative_to(repo_root))
        elif p.is_dir():
            for child in sorted(p.rglob("*")):
                if child.is_file() or child.is_symlink():
                    rel = child.relative_to(repo_root)
                    if _should_include(rel):
                        files.append(rel)
    return sorted(set(files))


def _git_commit(repo_root: Path) -> str:
    env_sha = os.environ.get("GITHUB_SHA", "").strip()
    if len(env_sha) == 40 and all(c in "0123456789abcdefABCDEF" for c in env_sha):
        return env_sha.lower()
    try:
        out = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=str(repo_root), text=True).strip()
        if len(out) == 40:
            return out.lower()
    except Exception:
        pass
    return "0" * 40


def build_tarball(repo_root: Path, out_dir: Path, *, version: str | None = None, commit: str | None = None) -> tuple[Path, str]:
    ver = (version or (repo_root / "VERSION").read_text(encoding="utf-8").strip()).lstrip("v")
    sha = (commit or _git_commit(repo_root)).lower()
    out_dir.mkdir(parents=True, exist_ok=True)
    tar_name = f"psylaunch-{ver}.tar.gz"
    tar_path = out_dir / tar_name
    prefix = f"psylaunch-{ver}"

    meta_bytes = (json.dumps({"version": ver, "commit": sha}, indent=2, sort_keys=True) + "\n").encode("utf-8")
    files = _collect_files(repo_root)

    buf = io.BytesIO()
    with gzip.GzipFile(filename="", mode="wb", fileobj=buf, mtime=0) as gz:
        with tarfile.open(fileobj=gz, mode="w", format=tarfile.USTAR_FORMAT) as tf:
            meta_info = tarfile.TarInfo(name=f"{prefix}/.psylaunch-release.json")
            meta_info.size = len(meta_bytes)
            meta_info.mode = 0o644
            meta_info.mtime = 0
            meta_info.uid = 0
            meta_info.gid = 0
            meta_info.uname = "root"
            meta_info.gname = "root"
            tf.addfile(meta_info, io.BytesIO(meta_bytes))

            for rel in files:
                src = repo_root / rel
                arcname = f"{prefix}/{rel.as_posix()}"
                if src.is_symlink():
                    target = os.readlink(src)
                    ti = tarfile.TarInfo(name=arcname)
                    ti.type = tarfile.SYMTYPE
                    ti.linkname = target
                    ti.mode = 0o777
                    ti.mtime = 0
                    ti.uid = 0
                    ti.gid = 0
                    ti.uname = "root"
                    ti.gname = "root"
                    tf.addfile(ti)
                else:
                    data = src.read_bytes()
                    st_mode = src.stat().st_mode
                    ti = tarfile.TarInfo(name=arcname)
                    ti.size = len(data)
                    ti.mode = 0o755 if (st_mode & 0o111) else 0o644
                    ti.mtime = 0
                    ti.uid = 0
                    ti.gid = 0
                    ti.uname = "root"
                    ti.gname = "root"
                    tf.addfile(ti, io.BytesIO(data))

    payload = buf.getvalue()
    digest = hashlib.sha256(payload).hexdigest()
    tar_path.write_bytes(payload)
    (out_dir / "SHA256SUMS").write_text(f"{digest}  {tar_name}\n", encoding="utf-8")
    return tar_path, digest


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Build deterministic Psylaunch release tarball")
    parser.add_argument("--out-dir", default="dist", help="Output directory for tarball and SHA256SUMS")
    parser.add_argument("--version", default=None, help="Override version (defaults to VERSION file)")
    parser.add_argument("--commit", default=None, help="Override git commit SHA")
    args = parser.parse_args(argv)
    tar_path, digest = build_tarball(ROOT, Path(args.out_dir).resolve(), version=args.version, commit=args.commit)
    print(f"{tar_path.name}  sha256={digest}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
