"""Generic save and config snapshot backup, verification, and restore framework."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import uuid
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Callable

from .manifest import ManifestError, ResolvedManifest, resolve_safe_path

SNAPSHOT_ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")


@dataclass(frozen=True)
class SnapshotEntry:
    target_id: str
    base: str
    target_path: str
    rel_path: str
    size: int
    sha256: str
    is_file: bool = False


@dataclass(frozen=True)
class SnapshotInfo:
    id: str
    created_at_utc: str
    product_id: str
    product_version: str
    label: str
    file_count: int
    total_bytes: int
    entries: tuple[SnapshotEntry, ...] = ()


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _is_unsafe_rel(rel: str) -> bool:
    if not rel or "\x00" in rel:
        return True
    norm = rel.replace("\\", "/")
    if norm.startswith("/") or re.match(r"^[A-Za-z]:", norm):
        return True
    return any(seg == ".." for seg in norm.split("/"))


def _validate_snapshot_id(snapshot_id: str) -> str:
    sid = str(snapshot_id or "").strip()
    if not SNAPSHOT_ID_RE.match(sid) or ".." in sid:
        raise ManifestError(f"Invalid snapshot id: {snapshot_id!r}")
    return sid


def _has_symlink_ancestor(root: Path, candidate: Path) -> bool:
    """Return True if candidate or any component strictly under root is a symlink."""
    root_lex = Path(os.path.abspath(root))
    cur = Path(os.path.abspath(candidate))
    root_res = root.resolve()
    while True:
        try:
            if cur.is_symlink():
                return True
        except OSError:
            return True
        if cur == root_lex:
            break
        try:
            if cur.resolve() == root_res:
                break
        except OSError:
            return True
        if cur.parent == cur:
            break
        cur = cur.parent
    return False


def snapshots_root(data_dir: Path) -> Path:
    return data_dir.resolve() / "snapshots"


def _parse_snapshot_doc(doc: dict[str, Any], *, strict: bool = False) -> SnapshotInfo | None:
    sid = doc.get("id")
    if not isinstance(sid, str) or not SNAPSHOT_ID_RE.match(sid):
        return None
    raw_entries = doc.get("entries")
    if raw_entries is None:
        if strict:
            return None
        raw_entries = []
    if not isinstance(raw_entries, list):
        return None
    entries: list[SnapshotEntry] = []
    for raw in raw_entries:
        if not isinstance(raw, dict):
            if strict:
                return None
            continue
        tid = str(raw.get("targetId") or "")
        base = str(raw.get("base") or "")
        tpath = str(raw.get("targetPath") or "")
        rel = str(raw.get("relPath") or "")
        sha = str(raw.get("sha256") or "")
        if not tid or not base or not tpath or not rel or not sha or not SNAPSHOT_ID_RE.match(tid):
            if strict:
                return None
            continue
        entries.append(
            SnapshotEntry(
                target_id=tid,
                base=base,
                target_path=tpath,
                rel_path=rel,
                size=int(raw.get("size") or 0),
                sha256=sha.lower(),
                is_file=bool(raw.get("isFile", False)),
            )
        )
    file_count = int(doc.get("fileCount") if doc.get("fileCount") is not None else len(entries))
    if strict and file_count != len(entries):
        return None
    return SnapshotInfo(
        id=sid,
        created_at_utc=str(doc.get("createdAtUtc") or ""),
        product_id=str(doc.get("productId") or ""),
        product_version=str(doc.get("productVersion") or ""),
        label=str(doc.get("label") or ""),
        file_count=file_count,
        total_bytes=int(doc.get("totalBytes") or sum(e.size for e in entries)),
        entries=tuple(entries),
    )


def list_snapshots(data_dir: Path) -> list[SnapshotInfo]:
    """List saved snapshots under <data_dir>/snapshots sorted newest-first."""
    root = snapshots_root(data_dir)
    if root.is_symlink() or not root.is_dir():
        return []
    found: list[SnapshotInfo] = []
    try:
        children = list(root.iterdir())
    except OSError:
        return []
    for child in children:
        if child.name.startswith(".") or not child.is_dir() or child.is_symlink():
            continue
        meta_file = child / "snapshot.json"
        if not meta_file.is_file() or meta_file.is_symlink():
            continue
        try:
            raw = json.loads(meta_file.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError):
            continue
        if isinstance(raw, dict):
            info = _parse_snapshot_doc(raw)
            if info is not None and info.id == child.name:
                found.append(info)
    found.sort(key=lambda s: (s.created_at_utc, s.id), reverse=True)
    return found


def _prune_snapshots(root: Path, max_snapshots: int) -> None:
    if max_snapshots <= 0:
        return
    all_snaps = list_snapshots(root.parent)
    for old in all_snaps[max_snapshots:]:
        target = root / old.id
        if target.is_dir() and not target.is_symlink():
            shutil.rmtree(target, ignore_errors=True)


def create_snapshot(
    manifest: ResolvedManifest,
    data_dir: Path,
    resolve_base_fn: Callable[[str], Path],
    *,
    label: str = "",
) -> SnapshotInfo:
    """Atomically capture configured save/config targets and launcher settings into a snapshot."""
    cap = manifest.capabilities.get("snapshots")
    cap_dict = cap if isinstance(cap, dict) else {}
    if cap_dict.get("enabled") is not True:
        raise ManifestError("Snapshots capability is not enabled.")
    max_snaps = int(cap_dict.get("maxSnapshots") or 10)
    include_settings = cap_dict.get("includeLauncherSettings", True) is not False

    root = snapshots_root(data_dir)
    if root.is_symlink():
        raise ManifestError("Refusing to write to symlinked snapshots directory")
    root.mkdir(parents=True, exist_ok=True)

    now = datetime.now(timezone.utc)
    ms = now.microsecond // 1000
    snap_id = f"{now.strftime('%Y%m%dT%H%M%S')}{ms:03d}Z-{uuid.uuid4().hex[:8]}"
    staging = root / f".staging-{uuid.uuid4().hex[:8]}"
    files_dir = staging / "files"
    files_dir.mkdir(parents=True, exist_ok=True)

    entries: list[SnapshotEntry] = []

    def _capture_file(target_id: str, base: str, target_path: str, base_root: Path, src_file: Path, rel_posix: str, is_file: bool) -> None:
        if not SNAPSHOT_ID_RE.match(target_id):
            raise ManifestError(f"Unsafe snapshot target id: {target_id!r}")
        if src_file.is_symlink() or _has_symlink_ancestor(base_root, src_file):
            raise ManifestError(f"Refusing to snapshot symlinked path: {src_file.name}")
        if _is_unsafe_rel(rel_posix):
            raise ManifestError(f"Unsafe snapshot relative path: {rel_posix!r}")
        dest = files_dir / target_id / Path(rel_posix)
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src_file, dest)
        size = dest.stat().st_size
        digest = _sha256_file(dest)
        entries.append(
            SnapshotEntry(
                target_id=target_id,
                base=base,
                target_path=target_path,
                rel_path=rel_posix,
                size=size,
                sha256=digest,
                is_file=is_file,
            )
        )

    try:
        if include_settings:
            dd = resolve_base_fn("data_dir")
            store_rel = str((manifest.settings_schema or {}).get("storeFile") or "settings.json")
            for rel_name in (store_rel, "registry-store.json"):
                if _is_unsafe_rel(rel_name):
                    continue
                src = resolve_safe_path(dd, rel_name, "snapshots.launcherSettings")
                if src.is_file():
                    _capture_file("_launcher", "data_dir", rel_name, dd, src, rel_name.replace("\\", "/"), True)

        for raw_tgt in cap_dict.get("targets") or []:
            if not isinstance(raw_tgt, dict):
                continue
            tid = str(raw_tgt.get("id") or "").strip()
            base = str(raw_tgt.get("base") or "").strip()
            tpath = str(raw_tgt.get("path") or "").strip()
            optional = raw_tgt.get("optional", True) is not False
            if not tid or not base or not tpath or _is_unsafe_rel(tpath):
                continue
            if not SNAPSHOT_ID_RE.match(tid):
                raise ManifestError(f"Unsafe snapshot target id: {tid!r}")
            base_root = resolve_base_fn(base)
            resolved = resolve_safe_path(base_root, tpath, f"snapshots.targets.{tid}")
            if not resolved.exists():
                if optional:
                    continue
                raise FileNotFoundError(f"Required snapshot target missing: {tid} ({tpath})")
            if resolved.is_symlink() or _has_symlink_ancestor(base_root, resolved):
                raise ManifestError(f"Refusing to snapshot symlinked target: {tid}")
            if resolved.is_file():
                _capture_file(tid, base, tpath.replace("\\", "/"), base_root, resolved, Path(tpath.replace("\\", "/")).name, True)
            elif resolved.is_dir():
                for dirpath, dirnames, filenames in os.walk(resolved, followlinks=False):
                    cur = Path(dirpath)
                    for dname in list(dirnames):
                        sub = cur / dname
                        if sub.is_symlink():
                            raise ManifestError(f"Refusing to snapshot symlinked directory: {dname}")
                    for fname in sorted(filenames):
                        f = cur / fname
                        rel_posix = f.relative_to(resolved).as_posix()
                        _capture_file(tid, base, tpath.replace("\\", "/"), base_root, f, rel_posix, False)

        total_bytes = sum(e.size for e in entries)
        doc = {
            "schemaVersion": 1,
            "id": snap_id,
            "createdAtUtc": f"{now.strftime('%Y-%m-%dT%H:%M:%S')}.{ms:03d}Z",
            "productId": str(manifest.product.get("id") or ""),
            "productVersion": manifest.product_version,
            "label": str(label or "")[:120],
            "fileCount": len(entries),
            "totalBytes": total_bytes,
            "entries": [
                {
                    "targetId": e.target_id,
                    "base": e.base,
                    "targetPath": e.target_path,
                    "relPath": e.rel_path,
                    "size": e.size,
                    "sha256": e.sha256,
                    "isFile": e.is_file,
                }
                for e in entries
            ],
        }
        (staging / "snapshot.json").write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        final_dir = root / snap_id
        staging.rename(final_dir)
        _prune_snapshots(root, max_snaps)
        info = _parse_snapshot_doc(doc)
        assert info is not None
        return info
    finally:
        if staging.exists():
            shutil.rmtree(staging, ignore_errors=True)


def restore_snapshot(
    data_dir: Path,
    snapshot_id: str,
    resolve_base_fn: Callable[[str], Path],
) -> SnapshotInfo:
    """Verify SHA-256 digests and safely restore all files from a snapshot with rollback on failure."""
    sid = _validate_snapshot_id(snapshot_id)
    root = snapshots_root(data_dir)
    if root.is_symlink():
        raise ManifestError("Refusing to restore from symlinked snapshots directory")
    snap_dir = root / sid
    if not snap_dir.is_dir() or snap_dir.is_symlink():
        raise FileNotFoundError(f"Snapshot not found: {sid}")
    meta_file = snap_dir / "snapshot.json"
    if not meta_file.is_file() or meta_file.is_symlink():
        raise ManifestError(f"Snapshot metadata missing: {sid}")
    raw = json.loads(meta_file.read_text(encoding="utf-8"))
    info = _parse_snapshot_doc(raw, strict=True) if isinstance(raw, dict) else None
    if info is None:
        raise ManifestError(f"Invalid snapshot metadata: {sid}")

    raw_files_root = snap_dir / "files"
    if raw_files_root.is_symlink():
        raise ManifestError(f"Refusing to restore from symlinked snapshot files directory: {sid}")
    if info.entries and not raw_files_root.is_dir():
        raise ManifestError(f"Snapshot files directory missing: {sid}")
    files_root = raw_files_root.resolve()
    planned: list[tuple[Path, Path, Path]] = []
    # Phase 1: Validate all sources, digests, and destinations before touching live files
    for entry in info.entries:
        if _is_unsafe_rel(entry.target_id) or _is_unsafe_rel(entry.target_path) or _is_unsafe_rel(entry.rel_path):
            raise ManifestError(f"Unsafe path in snapshot {sid}")
        raw_src = raw_files_root / entry.target_id / Path(entry.rel_path.replace("\\", "/"))
        if raw_src.is_symlink() or _has_symlink_ancestor(raw_files_root, raw_src):
            raise ManifestError(f"Missing or unsafe snapshot file: {entry.target_id}/{entry.rel_path}")
        src = raw_src.resolve()
        if not src.is_relative_to(files_root) or not src.is_file() or src.is_symlink():
            raise ManifestError(f"Missing or unsafe snapshot file: {entry.target_id}/{entry.rel_path}")
        if _sha256_file(src) != entry.sha256:
            raise ManifestError(f"Snapshot checksum mismatch: {entry.target_id}/{entry.rel_path}")

        base_root = resolve_base_fn(entry.base)
        if entry.target_id == "_launcher":
            dest = resolve_safe_path(base_root, entry.rel_path, "snapshot.restore")
        elif entry.is_file:
            dest = resolve_safe_path(base_root, entry.target_path, "snapshot.restore")
        else:
            target_root = resolve_safe_path(base_root, entry.target_path, "snapshot.restore")
            dest = resolve_safe_path(target_root, entry.rel_path, "snapshot.restore")
        if dest.is_symlink() or _has_symlink_ancestor(base_root, dest):
            raise ManifestError(f"Refusing to restore over symlinked path: {dest}")
        planned.append((src, dest, base_root))

    # Phase 2: Copy live originals into rollback dir, then restore atomically with rollback on error
    rollback_dir = root / f".rollback-{uuid.uuid4().hex[:8]}"
    rollback_dir.mkdir(parents=True, exist_ok=True)
    backups: list[tuple[Path, Path | None]] = []
    try:
        for idx, (_src, dest, _base_root) in enumerate(planned):
            if dest.is_file():
                bpath = rollback_dir / str(idx)
                shutil.copy2(dest, bpath)
                backups.append((dest, bpath))
            else:
                backups.append((dest, None))
        for src, dest, _base_root in planned:
            dest.parent.mkdir(parents=True, exist_ok=True)
            tmp = dest.with_name(dest.name + f".restore-{uuid.uuid4().hex[:6]}.tmp")
            try:
                shutil.copy2(src, tmp)
                os.replace(tmp, dest)
            finally:
                if tmp.exists():
                    try:
                        tmp.unlink()
                    except OSError:
                        pass
    except Exception:
        for dest, bpath in reversed(backups):
            try:
                if bpath is not None and bpath.is_file():
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(bpath, dest)
                elif bpath is None and dest.is_file():
                    dest.unlink()
            except OSError:
                pass
        raise
    finally:
        if rollback_dir.exists():
            shutil.rmtree(rollback_dir, ignore_errors=True)
    return info


def delete_snapshot(data_dir: Path, snapshot_id: str) -> bool:
    """Delete a validated snapshot directory inside <data_dir>/snapshots."""
    sid = _validate_snapshot_id(snapshot_id)
    root = snapshots_root(data_dir)
    if root.is_symlink():
        raise ManifestError("Refusing to delete from symlinked snapshots directory")
    target = root / sid
    if not target.is_dir() or target.is_symlink():
        return False
    shutil.rmtree(target)
    return True
