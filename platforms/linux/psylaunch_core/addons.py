"""Generic mod package manager, conflict analyzer, and staged transactional add-on installer."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import stat
import struct
import uuid
import zipfile
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from .manifest import ManifestError, ResolvedManifest

ADDON_ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,64}$")
DRIVE_RE = re.compile(r"^[A-Za-z]:")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
DEFAULT_MAX_MOD_ZIP_BYTES = 512 * 1024 * 1024
MIN_MAX_MOD_ZIP_BYTES = 1024 * 1024
MAX_MAX_MOD_ZIP_BYTES = 2 * 1024 * 1024 * 1024
MAX_MOD_METADATA_BYTES = 1024 * 1024
IMAGE_EXTENSIONS = frozenset({".png", ".jpg", ".jpeg", ".webp"})
IGNORED_FILENAMES = frozenset({"mod.json", ".ds_store", "thumbs.db"})
DEFAULT_THUMBNAIL_NAMES = ("thumbnail.png", "preview.png", "icon.png")
RESERVED_DEVICE_NAMES = frozenset(
    {"con", "prn", "aux", "nul"}
    | {f"com{i}" for i in range(1, 10)}
    | {f"lpt{i}" for i in range(1, 10)}
)


@dataclass(frozen=True)
class ModConflictSummary:
    mod_id: str
    conflict_files: tuple[str, ...] = ()
    overridden_by: dict[str, str] = field(default_factory=dict)
    winning_count: int = 0
    overridden_count: int = 0


@dataclass(frozen=True)
class ModPackageInfo:
    id: str
    name: str
    version: str = ""
    author: str = ""
    description: str = ""
    thumbnail_path: str | None = None
    rel_files: tuple[str, ...] = ()
    enabled: bool = True


@dataclass(frozen=True)
class ModImportResult:
    mod: ModPackageInfo
    file_count: int
    total_bytes: int


@dataclass(frozen=True)
class ModSuspensionResult:
    suspended_count: int
    restored_count: int
    control_ids: tuple[str, ...] = ()
    mod_ids: tuple[str, ...] = ()


@dataclass(frozen=True)
class StagedAddonEntry:
    rel_path: str
    existed_before: bool
    original_sha256: str
    installed_sha256: str
    size: int


@dataclass(frozen=True)
class StagedAddonRecord:
    id: str
    version: str
    installed_at_utc: str
    file_count: int
    total_bytes: int
    entries: tuple[StagedAddonEntry, ...] = ()


@dataclass(frozen=True)
class AddonInstallResult:
    id: str
    file_count: int
    total_bytes: int
    recovered_count: int = 0


def _validate_id(raw_id: str, label: str = "add-on") -> str:
    aid = str(raw_id or "").strip()
    if ".." in aid or not ADDON_ID_RE.match(aid):
        raise ManifestError(f"Invalid {label} id: {raw_id!r}")
    return aid


def _is_reserved_name(segment: str) -> bool:
    stem = segment.split(".", 1)[0].strip().lower()
    return stem in RESERVED_DEVICE_NAMES


def is_unsafe_relative_path(rel: str) -> bool:
    """Return True if rel escapes a root directory or contains reserved/control path segments."""
    if not rel or "\x00" in rel:
        return True
    norm = rel.replace("\\", "/")
    if norm.startswith("/") or DRIVE_RE.match(norm):
        return True
    parts = norm.split("/")
    for seg in parts:
        if not seg or seg == "." or seg == "..":
            return True
        if ":" in seg:
            return True
        if _is_reserved_name(seg):
            return True
        if seg.endswith(" ") or seg.endswith("."):
            return True
    return False


def _normalize_rel_slashes(rel: str) -> str:
    parts = [p for p in rel.replace("\\", "/").split("/") if p and p != "."]
    return "/".join(parts)


def _is_symlink_or_unreadable(path: Path) -> bool:
    try:
        st = os.lstat(path)
        return stat.S_ISLNK(st.st_mode)
    except FileNotFoundError:
        return False
    except OSError:
        return True


def _ensure_no_symlink_chain(root: Path, candidate: Path, *, allow_root_equal: bool = False) -> Path:
    """Reject symlinks on root and every component down to candidate BEFORE resolving."""
    root_lex = Path(os.path.abspath(root))
    cand_lex = Path(os.path.abspath(candidate))
    if _is_symlink_or_unreadable(root_lex):
        raise ManifestError(f"Refusing symlinked directory: {root_lex.name}")
    try:
        rel = cand_lex.relative_to(root_lex)
    except ValueError as exc:
        raise ManifestError(f"Path escapes root directory: {cand_lex.name}") from exc
    if not rel.parts and not allow_root_equal:
        raise ManifestError("Path must reference a child inside root directory.")
    cur = root_lex
    for part in rel.parts:
        cur = cur / part
        if _is_symlink_or_unreadable(cur):
            raise ManifestError(f"Refusing symlinked path: {part}")
    root_res = root_lex.resolve()
    cand_res = cand_lex.resolve()
    if allow_root_equal and cand_res == root_res:
        return cand_res
    try:
        cand_res.relative_to(root_res)
    except ValueError as exc:
        raise ManifestError(f"Resolved path escapes root directory: {cand_lex.name}") from exc
    if cand_res == root_res and not allow_root_equal:
        raise ManifestError("Resolved path must reference a child inside root directory.")
    return cand_res


def _sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _atomic_write_bytes(target: Path, data: bytes) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.parent / f".{target.name}.{uuid.uuid4().hex[:8]}.tmp"
    try:
        tmp.write_bytes(data)
        os.replace(tmp, target)
    except Exception:
        try:
            tmp.unlink(missing_ok=True)
        except OSError:
            pass
        raise


def _atomic_write_json(target: Path, obj: dict[str, Any]) -> None:
    raw = (json.dumps(obj, indent=2, sort_keys=True) + "\n").encode("utf-8")
    _atomic_write_bytes(target, raw)


def _atomic_copy_file(src: Path, dest: Path) -> None:
    dest.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest.parent / f".{dest.name}.{uuid.uuid4().hex[:8]}.tmp"
    try:
        shutil.copy2(src, tmp)
        os.replace(tmp, dest)
    except Exception:
        try:
            tmp.unlink(missing_ok=True)
        except OSError:
            pass
        raise


def _free_disk_bytes(path: Path) -> int:
    probe = Path(os.path.abspath(path))
    while not probe.exists() and probe.parent != probe:
        probe = probe.parent
    return shutil.disk_usage(probe).free


def required_disk_bytes(total_bytes: int) -> int:
    """Return conservative free space headroom required for staging/backup operations (2.2x)."""
    clamped = max(0, int(total_bytes))
    return max(1, (clamped * 22 + 9) // 10)


def _format_bytes(num_bytes: int) -> str:
    val = float(max(0, num_bytes))
    for unit in ("B", "KB", "MB", "GB"):
        if val < 1024.0 or unit == "GB":
            return f"{int(val)} B" if unit == "B" else f"{val:.1f} {unit}"
        val /= 1024.0
    return f"{num_bytes} B"


def _prune_empty_parents(start_dir: Path, stop_root: Path) -> None:
    root_res = stop_root.resolve()
    cur = start_dir
    while True:
        try:
            if cur.resolve() == root_res:
                break
            cur.resolve().relative_to(root_res)
        except (OSError, ValueError):
            break
        if _is_symlink_or_unreadable(cur):
            break
        try:
            cur.rmdir()
        except OSError:
            break
        if cur.parent == cur:
            break
        cur = cur.parent


def _mods_cap(manifest: ResolvedManifest) -> dict[str, Any]:
    raw = manifest.capabilities.get("mods")
    return raw if isinstance(raw, dict) else {}


def max_mod_zip_bytes(manifest: ResolvedManifest) -> int:
    val = _mods_cap(manifest).get("maxZipBytes")
    if isinstance(val, int) and not isinstance(val, bool):
        return max(MIN_MAX_MOD_ZIP_BYTES, min(MAX_MAX_MOD_ZIP_BYTES, val))
    return DEFAULT_MAX_MOD_ZIP_BYTES


def mods_root(game_dir: Path, manifest: ResolvedManifest) -> Path:
    """Resolve capabilities.mods.modsDir under game_dir without allowing symlinks or traversal."""
    gd_lex = Path(os.path.abspath(game_dir))
    if _is_symlink_or_unreadable(gd_lex):
        raise ManifestError("Refusing symlinked game directory.")
    raw_dir = _mods_cap(manifest).get("modsDir")
    rel = str(raw_dir).strip() if isinstance(raw_dir, str) and raw_dir.strip() else "mods"
    if is_unsafe_relative_path(rel):
        raise ManifestError(f"Unsafe capabilities.mods.modsDir: {rel!r}")
    candidate = gd_lex / Path(_normalize_rel_slashes(rel))
    _ensure_no_symlink_chain(gd_lex, candidate, allow_root_equal=False)
    return candidate


def _read_mod_metadata(mod_dir: Path, mod_id: str) -> tuple[str, str, str, str, str | None]:
    name = mod_id
    version = ""
    author = ""
    description = ""
    thumb_rel: str | None = None
    meta_path = mod_dir / "mod.json"
    if meta_path.exists() or _is_symlink_or_unreadable(meta_path):
        if _is_symlink_or_unreadable(meta_path):
            raise ManifestError(f"Refusing symlinked mod.json in {mod_id}")
        if meta_path.is_file() and meta_path.stat().st_size <= MAX_MOD_METADATA_BYTES:
            try:
                raw = json.loads(meta_path.read_text(encoding="utf-8"))
            except (OSError, UnicodeError, json.JSONDecodeError):
                raw = None
            if isinstance(raw, dict):
                if isinstance(raw.get("name"), str) and raw["name"].strip():
                    name = raw["name"].strip()
                if isinstance(raw.get("version"), str):
                    version = raw["version"].strip()
                if isinstance(raw.get("author"), str):
                    author = raw["author"].strip()
                if isinstance(raw.get("description"), str):
                    description = raw["description"].strip()
                if isinstance(raw.get("thumbnail"), str) and raw["thumbnail"].strip():
                    thumb_rel = raw["thumbnail"].strip()

    thumb_abs: str | None = None
    candidates: list[str] = []
    if thumb_rel and not is_unsafe_relative_path(thumb_rel):
        candidates.append(_normalize_rel_slashes(thumb_rel))
    candidates.extend(DEFAULT_THUMBNAIL_NAMES)
    for rel in candidates:
        p = mod_dir / Path(rel)
        if p.suffix.lower() not in IMAGE_EXTENSIONS:
            continue
        try:
            _ensure_no_symlink_chain(mod_dir, p, allow_root_equal=False)
        except ManifestError:
            continue
        if p.is_file():
            thumb_abs = str(p.resolve())
            break
    return name, version, author, description, thumb_abs


def _collect_mod_files(mod_dir: Path) -> tuple[str, ...]:
    files: list[str] = []
    for dirpath, dirnames, filenames in os.walk(mod_dir, followlinks=False):
        cur = Path(dirpath)
        dirnames[:] = sorted(d for d in dirnames if not _is_symlink_or_unreadable(cur / d))
        for fname in sorted(filenames):
            fp = cur / fname
            if _is_symlink_or_unreadable(fp):
                continue
            rel = fp.relative_to(mod_dir).as_posix()
            if rel.lower() in IGNORED_FILENAMES or fname.lower() in IGNORED_FILENAMES:
                continue
            files.append(rel)
    files.sort(key=lambda s: s.lower())
    return tuple(files)


def _load_single_mod(mod_dir: Path, mod_id: str) -> ModPackageInfo:
    name, version, author, description, thumb_abs = _read_mod_metadata(mod_dir, mod_id)
    rel_files = _collect_mod_files(mod_dir)
    return ModPackageInfo(
        id=mod_id,
        name=name,
        version=version,
        author=author,
        description=description,
        thumbnail_path=thumb_abs,
        rel_files=rel_files,
        enabled=True,
    )


def discover_mods(game_dir: Path, manifest: ResolvedManifest) -> list[ModPackageInfo]:
    """Discover valid mod subdirectories inside capabilities.mods.modsDir."""
    root = mods_root(game_dir, manifest)
    if not root.exists():
        return []
    if _is_symlink_or_unreadable(root) or not root.is_dir():
        raise ManifestError("Mods directory is not a valid regular directory.")
    found: list[ModPackageInfo] = []
    try:
        children = sorted(root.iterdir(), key=lambda p: p.name.lower())
    except OSError:
        return []
    for child in children:
        if child.name.startswith(".") or _is_symlink_or_unreadable(child) or not child.is_dir():
            continue
        if ".." in child.name or not ADDON_ID_RE.match(child.name):
            continue
        try:
            found.append(_load_single_mod(child, child.name))
        except ManifestError:
            continue
    return found


def compute_mod_conflicts(mods_in_load_order: list[ModPackageInfo] | tuple[ModPackageInfo, ...]) -> dict[str, ModConflictSummary]:
    """Compute file overlaps across enabled mods. Index 0 is highest priority (wins overlaps)."""
    claims: dict[str, list[tuple[str, str]]] = {}
    for mod in mods_in_load_order:
        if not mod.enabled:
            continue
        seen_in_mod: set[str] = set()
        for rel in mod.rel_files:
            norm = _normalize_rel_slashes(rel)
            key = norm.lower()
            if not norm or key in seen_in_mod:
                continue
            seen_in_mod.add(key)
            claims.setdefault(key, []).append((mod.id, norm))

    conflict_files: dict[str, set[str]] = {m.id: set() for m in mods_in_load_order}
    overridden_by: dict[str, dict[str, str]] = {m.id: {} for m in mods_in_load_order}
    winning_counts: dict[str, int] = {m.id: 0 for m in mods_in_load_order}
    for claimants in claims.values():
        if len(claimants) < 2:
            continue
        winner_id, winner_rel = claimants[0]
        conflict_files[winner_id].add(winner_rel)
        winning_counts[winner_id] += 1
        for loser_id, loser_rel in claimants[1:]:
            conflict_files[loser_id].add(loser_rel)
            overridden_by[loser_id][loser_rel] = winner_id

    out: dict[str, ModConflictSummary] = {}
    for mod in mods_in_load_order:
        cfiles = tuple(sorted(conflict_files[mod.id], key=lambda s: s.lower()))
        ob = dict(sorted(overridden_by[mod.id].items(), key=lambda kv: kv[0].lower()))
        out[mod.id] = ModConflictSummary(
            mod_id=mod.id,
            conflict_files=cfiles,
            overridden_by=ob,
            winning_count=winning_counts[mod.id],
            overridden_count=len(ob),
        )
    return out


def _sanitize_mod_id_from_name(raw_name: str) -> str:
    stem = Path(raw_name).stem
    cleaned = re.sub(r"[^A-Za-z0-9_-]+", "-", stem).strip("-_")[:64]
    if not cleaned or ".." in cleaned or not ADDON_ID_RE.match(cleaned):
        return "mod"
    return cleaned


def _has_zip64_extra(extra: bytes) -> bool:
    pos = 0
    end = len(extra)
    while pos + 4 <= end:
        hdr_id, data_sz = struct.unpack_from("<HH", extra, pos)
        if pos + 4 + data_sz > end:
            break
        if hdr_id == 0x0001:
            return True
        pos += 4 + data_sz
    return False


def import_mod_zip(
    zip_path: Path,
    game_dir: Path,
    manifest: ResolvedManifest,
    *,
    mod_id: str | None = None,
    available_bytes_override: int | None = None,
) -> ModImportResult:
    """Safely inspect, disk-check, extract, and commit a mod .zip into modsDir."""
    if _mods_cap(manifest).get("allowZipImport") is not True:
        raise ManifestError("Mod zip import is disabled in manifest.")
    zlex = Path(os.path.abspath(zip_path))
    if _is_symlink_or_unreadable(zlex) or not zlex.is_file():
        raise ManifestError("Mod archive does not exist or is a symlink.")
    root = mods_root(game_dir, manifest)
    max_bytes = max_mod_zip_bytes(manifest)

    if mod_id is not None:
        explicit_id = _validate_id(mod_id, "mod")
    else:
        explicit_id = None

    with zipfile.ZipFile(zlex, "r") as zf:
        infos = zf.infolist()
        file_entries: list[tuple[zipfile.ZipInfo, str]] = []
        raw_total = 0
        seen_raw: set[str] = set()
        for info in infos:
            if (
                info.file_size >= 0xFFFFFFFF
                or info.compress_size >= 0xFFFFFFFF
                or info.header_offset >= 0xFFFFFFFF
                or _has_zip64_extra(info.extra)
            ):
                raise ManifestError(f"ZIP64 zip entries are not supported: {info.filename}")
            if info.flag_bits & 0x0001:
                raise ManifestError(f"Encrypted zip entries are not supported: {info.filename}")
            unix_type = (info.external_attr >> 16) & 0xF000
            if unix_type == 0xA000:
                raise ManifestError(f"Symlink zip entries are not allowed: {info.filename}")
            name = info.filename.replace("\\", "/")
            if not name:
                continue
            is_dir = info.is_dir() or name.endswith("/")
            trimmed = name.rstrip("/")
            if not trimmed:
                continue
            if is_unsafe_relative_path(trimmed):
                raise ManifestError(f"Unsafe archive entry path rejected: {info.filename}")
            norm = _normalize_rel_slashes(trimmed)
            if is_dir:
                continue
            if info.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                raise ManifestError(f"Unsupported zip compression method ({info.compress_type}) for {norm}")
            low = norm.lower()
            if low in seen_raw:
                raise ManifestError(f"Duplicate zip entry path rejected: {norm}")
            seen_raw.add(low)
            raw_total += max(0, int(info.file_size))
            if raw_total > max_bytes:
                raise ManifestError(f"Mod archive exceeds maximum extracted size ({_format_bytes(max_bytes)}).")
            file_entries.append((info, norm))

        if not file_entries:
            raise ManifestError("Mod archive contains no files.")

        top_segments = {rel.split("/", 1)[0].lower() for _, rel in file_entries}
        has_root_file = any("/" not in rel for _, rel in file_entries)
        strip_len = 0
        if len(top_segments) == 1 and not has_root_file:
            strip_len = len(file_entries[0][1].split("/", 1)[0]) + 1

        mapped_entries: list[tuple[zipfile.ZipInfo, str]] = []
        seen_mapped: set[str] = set()
        for info, rel in file_entries:
            out_rel = rel[strip_len:] if strip_len > 0 else rel
            if is_unsafe_relative_path(out_rel):
                raise ManifestError(f"Unsafe normalized entry path rejected: {out_rel}")
            low = out_rel.lower()
            if low in seen_mapped:
                raise ManifestError(f"Duplicate normalized entry path rejected: {out_rel}")
            seen_mapped.add(low)
            mapped_entries.append((info, out_rel))

        req_bytes = required_disk_bytes(raw_total)
        avail = available_bytes_override if available_bytes_override is not None else _free_disk_bytes(root)
        if avail < req_bytes:
            raise ManifestError(
                f"Not enough disk space to import mod ({_format_bytes(req_bytes)} needed, {_format_bytes(avail)} available)."
            )

        root.mkdir(parents=True, exist_ok=True)
        staging = root / f".import-{uuid.uuid4().hex[:8]}"
        staging.mkdir(parents=True, exist_ok=False)
        extracted_total = 0
        try:
            for info, out_rel in mapped_entries:
                dest = staging / Path(out_rel)
                _ensure_no_symlink_chain(staging, dest, allow_root_equal=False)
                dest.parent.mkdir(parents=True, exist_ok=True)
                entry_written = 0
                with zf.open(info, "r") as src, dest.open("wb") as out_fh:
                    while True:
                        chunk = src.read(1 << 16)
                        if not chunk:
                            break
                        entry_written += len(chunk)
                        extracted_total += len(chunk)
                        if extracted_total > max_bytes:
                            raise ManifestError(f"Mod archive exceeds maximum extracted size ({_format_bytes(max_bytes)}).")
                        out_fh.write(chunk)
                if entry_written != info.file_size:
                    raise ManifestError(f"Zip entry size mismatch: {out_rel}")

            target_id = explicit_id
            if target_id is None:
                meta_file = staging / "mod.json"
                if meta_file.is_file() and not _is_symlink_or_unreadable(meta_file) and meta_file.stat().st_size <= MAX_MOD_METADATA_BYTES:
                    try:
                        mdoc = json.loads(meta_file.read_text(encoding="utf-8"))
                        raw_id = mdoc.get("id") if isinstance(mdoc, dict) else None
                        if isinstance(raw_id, str) and ".." not in raw_id.strip() and ADDON_ID_RE.match(raw_id.strip()):
                            target_id = raw_id.strip()
                    except (OSError, UnicodeError, json.JSONDecodeError):
                        pass
            if target_id is None:
                target_id = _sanitize_mod_id_from_name(zlex.name)

            target_dir = root / target_id
            if target_dir.exists() or _is_symlink_or_unreadable(target_dir):
                raise ManifestError(f"Mod '{target_id}' is already installed.")
            _ensure_no_symlink_chain(root, target_dir, allow_root_equal=False)
            os.rename(staging, target_dir)
        except Exception:
            shutil.rmtree(staging, ignore_errors=True)
            raise

    mod_info = _load_single_mod(target_dir, target_id)
    return ModImportResult(mod=mod_info, file_count=len(mapped_entries), total_bytes=extracted_total)


def merge_discovered_mods(current_items: list[Any], discovered: list[ModPackageInfo]) -> list[dict[str, Any]]:
    """Merge discovered mod metadata into an ordered_list preserving load order and enabled flags."""
    by_id = {m.id: m for m in discovered}
    result: list[dict[str, Any]] = []
    seen: set[str] = set()
    for entry in current_items:
        if isinstance(entry, dict):
            eid = str(entry.get("id") or "")
            item = dict(entry)
            if eid and eid in by_id:
                meta = by_id[eid]
                seen.add(eid)
                item.setdefault("name", meta.name)
                if meta.version:
                    item["version"] = meta.version
                if meta.author:
                    item["author"] = meta.author
                if meta.description:
                    item["description"] = meta.description
                if meta.thumbnail_path:
                    item["thumbnailPath"] = meta.thumbnail_path
                item["files"] = list(meta.rel_files)
            result.append(item)
        elif isinstance(entry, str):
            if entry in by_id:
                meta = by_id[entry]
                seen.add(entry)
                item = {
                    "id": meta.id,
                    "name": meta.name,
                    "enabled": True,
                    "files": list(meta.rel_files),
                }
                if meta.version:
                    item["version"] = meta.version
                if meta.author:
                    item["author"] = meta.author
                if meta.description:
                    item["description"] = meta.description
                if meta.thumbnail_path:
                    item["thumbnailPath"] = meta.thumbnail_path
                result.append(item)
            else:
                result.append({"id": entry, "name": entry, "enabled": True})
    for meta in discovered:
        if meta.id in seen:
            continue
        item = {
            "id": meta.id,
            "name": meta.name,
            "enabled": meta.enabled,
            "files": list(meta.rel_files),
        }
        if meta.version:
            item["version"] = meta.version
        if meta.author:
            item["author"] = meta.author
        if meta.description:
            item["description"] = meta.description
        if meta.thumbnail_path:
            item["thumbnailPath"] = meta.thumbnail_path
        result.append(item)
    return result


def mp_suspension_path(data_dir: Path) -> Path:
    dd = Path(os.path.abspath(data_dir))
    if _is_symlink_or_unreadable(dd):
        raise ManifestError("Refusing symlinked data directory.")
    return dd / "mp-mod-suspension.json"


def _mod_list_control_ids(manifest: ResolvedManifest) -> list[str]:
    ids: list[str] = []
    seen: set[str] = set()
    for tab in manifest.tabs:
        for sec in tab.sections:
            for ctrl in sec.controls:
                if ctrl.type != "ordered_list" or ctrl.id in seen:
                    continue
                bind_key = ""
                if isinstance(ctrl.bind, dict):
                    bind_key = str(ctrl.bind.get("key") or ctrl.bind.get("settingKey") or "")
                is_mod_ctrl = (
                    tab.id == "mods"
                    or ctrl.id.startswith("mods")
                    or bind_key.startswith("mods.")
                    or ctrl.details_pane
                    or ctrl.show_conflicts
                    or ctrl.allow_zip_drop
                )
                if is_mod_ctrl:
                    seen.add(ctrl.id)
                    ids.append(ctrl.id)
    return ids


def _entry_key(entry: Any, idx: int) -> str:
    if isinstance(entry, dict):
        eid = entry.get("id")
        if isinstance(eid, str) and eid:
            return eid
    return f"__index__:{idx}"


def suspend_mods_for_mp(session: Any) -> ModSuspensionResult:
    """Persist enabled mod IDs to mp-mod-suspension.json and disable them for multiplayer."""
    manifest: ResolvedManifest = session.manifest
    if _mods_cap(manifest).get("suspendInMultiplayer") is not True:
        return ModSuspensionResult(0, 0)
    state_file = mp_suspension_path(session.data_dir)
    if _is_symlink_or_unreadable(state_file):
        raise ManifestError("Refusing symlinked mp-mod-suspension.json.")
    if state_file.exists():
        return ModSuspensionResult(0, 0)

    saved_controls: dict[str, list[str]] = {}
    originals: dict[str, list[Any]] = {}
    suspended_ids: list[str] = []
    for cid in _mod_list_control_ids(manifest):
        val = session.get_value(cid)
        if not isinstance(val, (list, tuple)):
            continue
        items = list(val)
        enabled_keys: list[str] = []
        for idx, entry in enumerate(items):
            if isinstance(entry, dict) and entry.get("enabled", True) is not False:
                enabled_keys.append(_entry_key(entry, idx))
        if enabled_keys:
            saved_controls[cid] = enabled_keys
            originals[cid] = items
            suspended_ids.extend(enabled_keys)

    if not saved_controls:
        return ModSuspensionResult(0, 0)

    payload = {
        "version": 1,
        "createdAtUtc": datetime.now(timezone.utc).isoformat(),
        "controls": saved_controls,
    }
    _atomic_write_json(state_file, payload)
    attempted: list[str] = []
    try:
        for cid, items in originals.items():
            updated: list[Any] = []
            for entry in items:
                if isinstance(entry, dict) and entry.get("enabled", True) is not False:
                    nxt = dict(entry)
                    nxt["enabled"] = False
                    updated.append(nxt)
                else:
                    updated.append(entry)
            attempted.append(cid)
            session.set_value(cid, updated, save=True)
    except Exception:
        rollback_ok = True
        for cid in attempted:
            try:
                session.set_value(cid, originals[cid], save=True)
            except Exception:
                rollback_ok = False
        if rollback_ok:
            try:
                state_file.unlink(missing_ok=True)
            except OSError:
                pass
        raise
    return ModSuspensionResult(
        suspended_count=len(suspended_ids),
        restored_count=0,
        control_ids=tuple(sorted(saved_controls.keys())),
        mod_ids=tuple(suspended_ids),
    )


def restore_suspended_mods(session: Any, *, is_game_running: bool = False) -> ModSuspensionResult:
    """Restore mods saved in mp-mod-suspension.json and delete the state file only after save."""
    if is_game_running:
        return ModSuspensionResult(0, 0)
    state_file = mp_suspension_path(session.data_dir)
    if not state_file.exists():
        if _is_symlink_or_unreadable(state_file):
            raise ManifestError("Refusing symlinked mp-mod-suspension.json.")
        return ModSuspensionResult(0, 0)
    if _is_symlink_or_unreadable(state_file):
        raise ManifestError("Refusing symlinked mp-mod-suspension.json.")
    try:
        doc = json.loads(state_file.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ManifestError(f"Corrupt mp-mod-suspension.json: {exc}") from exc
    if not isinstance(doc, dict) or doc.get("version") != 1 or not isinstance(doc.get("controls"), dict):
        raise ManifestError("Invalid mp-mod-suspension.json format.")

    pending_updates: list[tuple[str, list[Any]]] = []
    restored_ids: list[str] = []
    touched_controls: list[str] = []
    for cid, raw_keys in doc["controls"].items():
        if not isinstance(cid, str) or not isinstance(raw_keys, list) or not all(isinstance(k, str) for k in raw_keys):
            raise ManifestError("Invalid control entry in mp-mod-suspension.json.")
        want = set(raw_keys)
        if not want:
            continue
        cur = session.get_value(cid)
        if not isinstance(cur, (list, tuple)):
            raise ManifestError(f"Cannot restore suspended mods: control '{cid}' is missing or invalid.")
        updated: list[Any] = []
        found_keys: set[str] = set()
        for idx, entry in enumerate(cur):
            ek = _entry_key(entry, idx)
            if isinstance(entry, dict) and ek in want:
                nxt = dict(entry)
                nxt["enabled"] = True
                updated.append(nxt)
                restored_ids.append(ek)
                found_keys.add(ek)
            else:
                updated.append(entry)
        missing = want - found_keys
        if missing:
            raise ManifestError(f"Cannot restore suspended mods: missing recorded mod entries in '{cid}'.")
        pending_updates.append((cid, updated))

    for cid, updated in pending_updates:
        session.set_value(cid, updated, save=True)
        touched_controls.append(cid)

    state_file.unlink(missing_ok=True)
    return ModSuspensionResult(
        suspended_count=0,
        restored_count=len(restored_ids),
        control_ids=tuple(touched_controls),
        mod_ids=tuple(restored_ids),
    )


def addons_root(data_dir: Path) -> Path:
    dd = Path(os.path.abspath(data_dir))
    if _is_symlink_or_unreadable(dd):
        raise ManifestError("Refusing symlinked data directory.")
    root = dd / "addons"
    if _is_symlink_or_unreadable(root):
        raise ManifestError("Refusing symlinked addons directory.")
    return root


def _addons_journal_path(data_dir: Path) -> Path:
    return addons_root(data_dir) / "journal.json"


def _addons_installed_root(data_dir: Path) -> Path:
    root = addons_root(data_dir)
    inst = root / "installed"
    if _is_symlink_or_unreadable(inst):
        raise ManifestError("Refusing symlinked addons/installed directory.")
    return inst


def _parse_addon_entry(raw: Any) -> StagedAddonEntry | None:
    if not isinstance(raw, dict):
        return None
    rel = raw.get("relPath")
    existed = raw.get("existedBefore")
    orig_sha = raw.get("originalSha256")
    inst_sha = raw.get("installedSha256")
    size = raw.get("size")
    if (
        not isinstance(rel, str)
        or is_unsafe_relative_path(rel)
        or not isinstance(existed, bool)
        or not isinstance(orig_sha, str)
        or not isinstance(inst_sha, str)
        or isinstance(size, bool)
        or not isinstance(size, int)
        or size < 0
    ):
        return None
    if existed and not SHA256_RE.match(orig_sha.lower()):
        return None
    if not SHA256_RE.match(inst_sha.lower()):
        return None
    return StagedAddonEntry(
        rel_path=_normalize_rel_slashes(rel),
        existed_before=existed,
        original_sha256=orig_sha.lower(),
        installed_sha256=inst_sha.lower(),
        size=size,
    )


def _parse_addon_record(doc: dict[str, Any], *, expected_id: str | None = None, strict: bool = True) -> StagedAddonRecord | None:
    aid = doc.get("id")
    if not isinstance(aid, str) or ".." in aid or not ADDON_ID_RE.match(aid):
        return None
    if expected_id is not None and aid != expected_id:
        return None
    raw_entries = doc.get("entries")
    if not isinstance(raw_entries, list):
        return None
    entries: list[StagedAddonEntry] = []
    seen: set[str] = set()
    for raw in raw_entries:
        parsed = _parse_addon_entry(raw)
        if parsed is None:
            if strict:
                return None
            continue
        low = parsed.rel_path.lower()
        if low in seen:
            if strict:
                return None
            continue
        seen.add(low)
        entries.append(parsed)
    file_count_raw = doc.get("fileCount")
    if isinstance(file_count_raw, bool) or not isinstance(file_count_raw, int):
        if strict:
            return None
        file_count = len(entries)
    else:
        file_count = file_count_raw
    if strict and file_count != len(entries):
        return None
    total_raw = doc.get("totalBytes")
    total_bytes = total_raw if isinstance(total_raw, int) and not isinstance(total_raw, bool) else sum(e.size for e in entries)
    return StagedAddonRecord(
        id=aid,
        version=str(doc.get("version") or ""),
        installed_at_utc=str(doc.get("installedAtUtc") or ""),
        file_count=file_count,
        total_bytes=max(0, total_bytes),
        entries=tuple(entries),
    )


def list_installed_addons(data_dir: Path) -> list[StagedAddonRecord]:
    """List installed staged add-ons from <data_dir>/addons/installed."""
    inst = _addons_installed_root(data_dir)
    if not inst.exists():
        if _is_symlink_or_unreadable(inst):
            raise ManifestError("Installed add-on directory is symlinked or unreadable.")
        return []
    found: list[StagedAddonRecord] = []
    try:
        children = sorted(inst.iterdir(), key=lambda p: p.name.lower())
    except OSError as exc:
        raise ManifestError(f"Failed to read installed add-on directory: {exc}") from exc
    for child in children:
        if child.name.startswith(".") or _is_symlink_or_unreadable(child) or not child.is_dir():
            continue
        if ".." in child.name or not ADDON_ID_RE.match(child.name):
            continue
        meta = child / "manifest.json"
        if _is_symlink_or_unreadable(meta) or not meta.is_file():
            raise ManifestError(f"Missing or invalid add-on manifest for '{child.name}'.")
        try:
            doc = json.loads(meta.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError) as exc:
            raise ManifestError(f"Corrupt add-on manifest for '{child.name}': {exc}") from exc
        if not isinstance(doc, dict):
            raise ManifestError(f"Invalid add-on manifest for '{child.name}'.")
        rec = _parse_addon_record(doc, expected_id=child.name, strict=True)
        if rec is None:
            raise ManifestError(f"Corrupt or incomplete add-on manifest for '{child.name}'.")
        found.append(rec)
    return found


def _restore_addon_entries(
    entries: list[StagedAddonEntry] | tuple[StagedAddonEntry, ...],
    backup_dir: Path,
    game_dir: Path,
    *,
    verify_installed: bool = False,
) -> int:
    gd_lex = Path(os.path.abspath(game_dir))
    if _is_symlink_or_unreadable(gd_lex) or not gd_lex.is_dir():
        raise ManifestError("Game directory is invalid or symlinked.")
    # Pre-verify all backups (and destination hashes when removing) before modifying game_dir.
    for entry in entries:
        if is_unsafe_relative_path(entry.rel_path):
            raise ManifestError(f"Unsafe add-on entry path: {entry.rel_path!r}")
        if entry.existed_before:
            bak = backup_dir / Path(entry.rel_path)
            _ensure_no_symlink_chain(backup_dir, bak, allow_root_equal=False)
            if not bak.is_file():
                raise ManifestError(f"Missing add-on backup file: {entry.rel_path}")
            if _sha256_file(bak) != entry.original_sha256:
                raise ManifestError(f"Add-on backup checksum mismatch: {entry.rel_path}")
        if verify_installed:
            dest = gd_lex / Path(entry.rel_path)
            _ensure_no_symlink_chain(gd_lex, dest, allow_root_equal=False)
            if entry.existed_before:
                if not dest.is_file():
                    raise ManifestError(f"Add-on destination file was modified externally: {entry.rel_path}")
                cur_sha = _sha256_file(dest)
                if cur_sha not in (entry.installed_sha256, entry.original_sha256):
                    raise ManifestError(f"Add-on destination file was modified externally: {entry.rel_path}")
            elif dest.exists():
                if not dest.is_file() or _sha256_file(dest) != entry.installed_sha256:
                    raise ManifestError(f"Add-on destination file was modified externally: {entry.rel_path}")
    restored = 0
    for entry in reversed(entries):
        dest = gd_lex / Path(entry.rel_path)
        _ensure_no_symlink_chain(gd_lex, dest, allow_root_equal=False)
        if entry.existed_before:
            bak = backup_dir / Path(entry.rel_path)
            _atomic_copy_file(bak, dest)
            restored += 1
        elif dest.exists():
            if dest.is_dir():
                raise ManifestError(f"Refusing to delete directory during add-on restore: {entry.rel_path}")
            dest.unlink()
            _prune_empty_parents(dest.parent, gd_lex)
            restored += 1
    return restored


def recover_interrupted_addon(data_dir: Path, game_dir: Path) -> AddonInstallResult | None:
    """Roll back an interrupted staged add-on transaction if journal.json exists."""
    jpath = _addons_journal_path(data_dir)
    if not jpath.exists():
        if _is_symlink_or_unreadable(jpath):
            raise ManifestError("Refusing symlinked add-on journal.")
        return None
    if _is_symlink_or_unreadable(jpath):
        raise ManifestError("Refusing symlinked add-on journal.")
    try:
        doc = json.loads(jpath.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ManifestError(f"Corrupt add-on journal.json: {exc}") from exc
    if not isinstance(doc, dict):
        raise ManifestError("Invalid add-on journal.json.")
    rec = _parse_addon_record(doc, strict=True)
    if rec is None:
        raise ManifestError("Invalid add-on journal record.")
    addon_dir = _addons_installed_root(data_dir) / rec.id
    backup_dir = addon_dir / "backups"
    _ensure_no_symlink_chain(addons_root(data_dir), addon_dir, allow_root_equal=False)
    phase = doc.get("phase")
    if phase == "committed":
        jpath.unlink(missing_ok=True)
        return AddonInstallResult(id=rec.id, file_count=rec.file_count, total_bytes=rec.total_bytes, recovered_count=0)
    if phase == "installing":
        meta = addon_dir / "manifest.json"
        if meta.exists() or _is_symlink_or_unreadable(meta):
            if _is_symlink_or_unreadable(meta) or not meta.is_file():
                raise ManifestError("Refusing symlinked or invalid add-on manifest during recovery.")
            try:
                mdoc = json.loads(meta.read_text(encoding="utf-8"))
            except (OSError, UnicodeError, json.JSONDecodeError) as exc:
                raise ManifestError(f"Corrupt add-on manifest during recovery for '{rec.id}': {exc}") from exc
            if not isinstance(mdoc, dict) or _parse_addon_record(mdoc, expected_id=rec.id, strict=True) is None:
                raise ManifestError(f"Corrupt or incomplete add-on manifest during recovery for '{rec.id}'.")
            jpath.unlink(missing_ok=True)
            return AddonInstallResult(id=rec.id, file_count=rec.file_count, total_bytes=rec.total_bytes, recovered_count=0)
    if phase in ("restored", "preparing"):
        restored = 0
    else:
        restored = _restore_addon_entries(
            rec.entries,
            backup_dir,
            game_dir,
            verify_installed=(phase == "removing"),
        )
        jdoc = dict(doc)
        jdoc["phase"] = "restored"
        _atomic_write_json(jpath, jdoc)
    if addon_dir.exists() and not _is_symlink_or_unreadable(addon_dir):
        shutil.rmtree(addon_dir)
    jpath.unlink(missing_ok=True)
    return AddonInstallResult(id=rec.id, file_count=rec.file_count, total_bytes=rec.total_bytes, recovered_count=restored)


def install_staged_addon(
    addon_id: str,
    version: str,
    source_dir: Path,
    game_dir: Path,
    data_dir: Path,
    *,
    allow_conflict: bool = False,
    available_bytes_override: int | None = None,
) -> AddonInstallResult:
    """Atomically install staged files into game_dir with SHA-256 backups and crash journal."""
    aid = _validate_id(addon_id, "add-on")
    jpath = _addons_journal_path(data_dir)
    if jpath.exists() or _is_symlink_or_unreadable(jpath):
        raise ManifestError("An interrupted add-on transaction must be recovered first.")
    gd_lex = Path(os.path.abspath(game_dir))
    src_lex = Path(os.path.abspath(source_dir))
    if _is_symlink_or_unreadable(gd_lex) or not gd_lex.is_dir():
        raise ManifestError("Game directory is invalid or symlinked.")
    if _is_symlink_or_unreadable(src_lex) or not src_lex.is_dir():
        raise ManifestError("Add-on source directory is invalid or symlinked.")

    inst_root = _addons_installed_root(data_dir)
    addon_dir = inst_root / aid
    if addon_dir.exists() or _is_symlink_or_unreadable(addon_dir):
        raise ManifestError(f"Add-on '{aid}' is already installed.")

    # Walk payload strictly without following symlinks.
    payload: list[tuple[str, Path, int]] = []
    seen_low: set[str] = set()
    for dirpath, dirnames, filenames in os.walk(src_lex, followlinks=False):
        cur = Path(dirpath)
        for d in dirnames:
            if _is_symlink_or_unreadable(cur / d):
                raise ManifestError(f"Refusing symlink inside add-on source: {d}")
        dirnames.sort()
        for fname in sorted(filenames):
            fp = cur / fname
            if _is_symlink_or_unreadable(fp):
                raise ManifestError(f"Refusing symlink inside add-on source: {fname}")
            rel = _normalize_rel_slashes(fp.relative_to(src_lex).as_posix())
            if is_unsafe_relative_path(rel):
                raise ManifestError(f"Unsafe add-on source path: {rel!r}")
            low = rel.lower()
            if low in seen_low:
                raise ManifestError(f"Duplicate add-on file path (case-insensitive): {rel}")
            seen_low.add(low)
            payload.append((rel, fp, fp.stat().st_size))

    if not payload:
        raise ManifestError("Add-on source directory contains no files.")

    # Detect conflicts with already installed staged add-ons.
    if not allow_conflict:
        existing_claims: dict[str, str] = {}
        for rec in list_installed_addons(data_dir):
            for e in rec.entries:
                existing_claims[e.rel_path.lower()] = rec.id
        for rel, _, _ in payload:
            other = existing_claims.get(rel.lower())
            if other is not None:
                raise ManifestError(f"Add-on {aid} conflicts with installed add-on {other} on {rel}.")

    backup_bytes = 0
    payload_bytes = 0
    entries: list[StagedAddonEntry] = []
    for rel, src_file, size in payload:
        dest = gd_lex / Path(rel)
        _ensure_no_symlink_chain(gd_lex, dest, allow_root_equal=False)
        payload_bytes += size
        if dest.exists():
            if dest.is_dir():
                raise ManifestError(f"Cannot overwrite directory with add-on file: {rel}")
            existed = True
            backup_bytes += dest.stat().st_size
            orig_sha = _sha256_file(dest)
        else:
            existed = False
            orig_sha = ""
        inst_sha = _sha256_file(src_file)
        entries.append(
            StagedAddonEntry(
                rel_path=rel,
                existed_before=existed,
                original_sha256=orig_sha,
                installed_sha256=inst_sha,
                size=size,
            )
        )

    req_bytes = required_disk_bytes(payload_bytes + backup_bytes)
    avail_data = available_bytes_override if available_bytes_override is not None else _free_disk_bytes(data_dir)
    avail_game = available_bytes_override if available_bytes_override is not None else _free_disk_bytes(gd_lex)
    avail = min(avail_data, avail_game)
    if avail < req_bytes:
        raise ManifestError(
            f"Not enough disk space to install add-on ({_format_bytes(req_bytes)} needed, {_format_bytes(avail)} available)."
        )

    now_iso = datetime.now(timezone.utc).isoformat()
    doc: dict[str, Any] = {
        "id": aid,
        "version": str(version or ""),
        "installedAtUtc": now_iso,
        "phase": "preparing",
        "fileCount": len(entries),
        "totalBytes": payload_bytes,
        "entries": [
            {
                "relPath": e.rel_path,
                "existedBefore": e.existed_before,
                "originalSha256": e.original_sha256,
                "installedSha256": e.installed_sha256,
                "size": e.size,
            }
            for e in entries
        ],
    }
    _atomic_write_json(jpath, doc)
    backup_dir = addon_dir / "backups"
    try:
        backup_dir.mkdir(parents=True, exist_ok=True)
        for entry in entries:
            if not entry.existed_before:
                continue
            src_orig = gd_lex / Path(entry.rel_path)
            bak = backup_dir / Path(entry.rel_path)
            _ensure_no_symlink_chain(backup_dir, bak, allow_root_equal=False)
            _atomic_copy_file(src_orig, bak)
            if _sha256_file(bak) != entry.original_sha256:
                raise ManifestError(f"Backup checksum verification failed for {entry.rel_path}.")
        doc["phase"] = "installing"
        _atomic_write_json(jpath, doc)
    except Exception:
        shutil.rmtree(addon_dir, ignore_errors=True)
        if not addon_dir.exists() and not _is_symlink_or_unreadable(addon_dir):
            try:
                jpath.unlink(missing_ok=True)
            except OSError:
                pass
        raise

    # Journal is durable; any failure before manifest commit rolls back game_dir.
    committed = False
    try:
        for (rel, src_file, _), entry in zip(payload, entries):
            dest = gd_lex / Path(rel)
            _ensure_no_symlink_chain(gd_lex, dest, allow_root_equal=False)
            _atomic_copy_file(src_file, dest)
            if _sha256_file(dest) != entry.installed_sha256:
                raise ManifestError(f"Installed checksum verification failed for {rel}.")
        manifest_doc = {k: v for k, v in doc.items() if k != "phase"}
        _atomic_write_json(addon_dir / "manifest.json", manifest_doc)
        committed = True
        cdoc = dict(doc)
        cdoc["phase"] = "committed"
        _atomic_write_json(jpath, cdoc)
        jpath.unlink(missing_ok=True)
    except Exception:
        if not committed:
            try:
                _restore_addon_entries(entries, backup_dir, gd_lex)
                rdoc = dict(doc)
                rdoc["phase"] = "restored"
                _atomic_write_json(jpath, rdoc)
                if addon_dir.exists() and not _is_symlink_or_unreadable(addon_dir):
                    shutil.rmtree(addon_dir)
                jpath.unlink(missing_ok=True)
            except Exception:
                pass
        raise

    return AddonInstallResult(id=aid, file_count=len(entries), total_bytes=payload_bytes, recovered_count=0)


def remove_staged_addon(addon_id: str, game_dir: Path, data_dir: Path) -> AddonInstallResult:
    """Remove an installed staged add-on and restore all backed-up original game files."""
    aid = _validate_id(addon_id, "add-on")
    jpath = _addons_journal_path(data_dir)
    if jpath.exists() or _is_symlink_or_unreadable(jpath):
        raise ManifestError("An interrupted add-on transaction must be recovered first.")
    inst_root = _addons_installed_root(data_dir)
    addon_dir = inst_root / aid
    _ensure_no_symlink_chain(addons_root(data_dir), addon_dir, allow_root_equal=False)
    meta = addon_dir / "manifest.json"
    if not meta.is_file() or _is_symlink_or_unreadable(meta):
        raise ManifestError(f"Add-on '{aid}' is not installed.")
    try:
        doc = json.loads(meta.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ManifestError(f"Corrupt add-on manifest for '{aid}': {exc}") from exc
    if not isinstance(doc, dict):
        raise ManifestError(f"Invalid add-on manifest for '{aid}'.")
    rec = _parse_addon_record(doc, expected_id=aid, strict=True)
    if rec is None:
        raise ManifestError(f"Corrupt or incomplete add-on manifest for '{aid}'.")

    # Refuse removal if another installed add-on owns any overlapping path.
    my_paths = {e.rel_path.lower() for e in rec.entries}
    for other in list_installed_addons(data_dir):
        if other.id == aid:
            continue
        for oe in other.entries:
            if oe.rel_path.lower() in my_paths:
                raise ManifestError(f"Add-on {aid} conflicts with installed add-on {other.id} on {oe.rel_path}.")

    backup_dir = addon_dir / "backups"
    jdoc = dict(doc)
    jdoc["phase"] = "removing"
    _atomic_write_json(jpath, jdoc)
    try:
        restored = _restore_addon_entries(rec.entries, backup_dir, game_dir, verify_installed=True)
        jdoc["phase"] = "restored"
        _atomic_write_json(jpath, jdoc)
        shutil.rmtree(addon_dir)
        jpath.unlink(missing_ok=True)
    except Exception:
        raise
    return AddonInstallResult(id=aid, file_count=rec.file_count, total_bytes=rec.total_bytes, recovered_count=restored)


def is_multiplayer_launch_mode(launch_mode: str | None) -> bool:
    """Return True when launch_mode enters multiplayer hosting or joining."""
    return launch_mode in ("multiplayer_host", "multiplayer_join")


def is_safe_mod_thumbnail(path: str | Path | None, game_dir: Path, manifest: ResolvedManifest) -> bool:
    """Return True if path is a regular image file inside mods_root with no symlink chain."""
    if not path:
        return False
    try:
        p = Path(path)
        if p.suffix.lower() not in IMAGE_EXTENSIONS:
            return False
        root = mods_root(game_dir, manifest)
        if not root.is_dir():
            return False
        resolved = _ensure_no_symlink_chain(root, p, allow_root_equal=False)
        return resolved.is_file()
    except (OSError, ManifestError):
        return False

