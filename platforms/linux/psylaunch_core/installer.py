"""Multi-store game discovery, SHA-256 edition verification, and GOG offline installer extraction."""
from __future__ import annotations

import fnmatch
import hashlib
import json
import os
import re
import shutil
import subprocess
import threading
import uuid
from collections import deque
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable

from .adapter import GameAdapterRunner, terminate_process_tree
from .manifest import ResolvedManifest, ui_text

_PORTAL_DOC_RE = re.compile(r"^/run/user/\d+/doc(?:/|$)")
_VDF_PATH_RE = re.compile(r'"path"\s+"([^"]+)"', re.IGNORECASE)
_ACF_INSTALLDIR_RE = re.compile(r'"installdir"\s+"([^"]+)"', re.IGNORECASE)
_BIN_PART_RE = re.compile(r"-(\d+)\.bin$", re.IGNORECASE)
_DRIVE_LETTER_RE = re.compile(r"^[A-Za-z]:")
_MAX_DISCOVERY_DIRS = 2000

DEFAULT_SKIP_DIRS = frozenset({
    "$recycle.bin",
    "system volume information",
    "node_modules",
    ".git",
    ".hg",
    ".svn",
    ".cache",
    ".trash",
    ".trash-1000",
    "windows",
    "winsxs",
    "system32",
    "syswow64",
    "__pycache__",
    "proc",
    "sys",
    "dev",
})


class InstallerCanceledError(RuntimeError):
    """Raised when GOG offline installer extraction is canceled by the user."""


def is_portal_path(path: Path | str) -> bool:
    """Return True when path is backed by an XDG Document Portal mount."""
    text = str(path).replace("\\", "/")
    if _PORTAL_DOC_RE.match(text):
        return True
    runtime = os.environ.get("XDG_RUNTIME_DIR", "").rstrip("/")
    if runtime and (text == f"{runtime}/doc" or text.startswith(f"{runtime}/doc/")):
        return True
    return False


def display_game_path(
    path: Path | str,
    *,
    home_dir: Path | None = None,
    xattr_fn: Callable[[Path, str], bytes] | None = None,
    shorten_home: bool = False,
) -> str:
    """Return a human-readable host path, resolving XDG Document Portal xattrs when available."""
    raw = str(path)
    norm = raw.replace("\\", "/")
    resolved_text = str(normalize_game_path(path))
    if is_portal_path(norm) or "/doc/" in norm:
        getter = xattr_fn
        if getter is None and hasattr(os, "getxattr"):
            getter = os.getxattr  # type: ignore[assignment]
        if getter is not None:
            cur = Path(norm)
            suffix_parts: list[str] = []
            for _ in range(16):
                cur_str = str(cur).replace("\\", "/")
                if "/doc/" not in cur_str and not cur_str.endswith("/doc"):
                    break
                try:
                    val = getter(cur, "user.document-portal.host-path")
                    host = val.rstrip(b"\x00").decode("utf-8").strip()
                    if host:
                        if suffix_parts:
                            resolved_text = os.path.normpath(os.path.join(host, *reversed(suffix_parts)))
                        else:
                            resolved_text = host
                        break
                except (OSError, UnicodeDecodeError):
                    pass
                if cur.parent == cur:
                    break
                if cur.parent.name == "doc":
                    break
                suffix_parts.append(cur.name)
                cur = cur.parent
    if shorten_home:
        home_str = str(home_dir or Path.home()).rstrip("/\\")
        if home_str and resolved_text.startswith(home_str + "/"):
            return "~" + resolved_text[len(home_str):]
    return resolved_text


def normalize_game_path(path: Path | str) -> Path:
    """Normalize a path while preserving XDG Document Portal symlinks/mounts lexically."""
    p = Path(path).expanduser()
    if is_portal_path(p):
        return Path(os.path.normpath(str(p)))
    try:
        return p.resolve()
    except OSError:
        return Path(os.path.normpath(str(p)))


def sha256_file(path: Path) -> str | None:
    try:
        digest = hashlib.sha256()
        with path.open("rb") as fh:
            for chunk in iter(lambda: fh.read(1 << 20), b""):
                digest.update(chunk)
        return digest.hexdigest()
    except OSError:
        return None


def _format_bytes(num_bytes: int) -> str:
    value = float(max(0, num_bytes))
    for unit in ("B", "KB", "MB", "GB", "TB"):
        if value < 1024.0 or unit == "TB":
            if unit == "B":
                return f"{int(value)} {unit}"
            return f"{value:.1f} {unit}"
        value /= 1024.0
    return f"{num_bytes} B"


@dataclass(frozen=True)
class GameInstallCandidate:
    path: Path
    source: str
    label: str = ""


@dataclass(frozen=True)
class EditionVerification:
    ready: bool
    status: str  # "missing" | "supported" | "compatible" | "unsupported" | "unknown"
    edition_id: str | None
    title: str
    subtitle: str
    missing_files: tuple[str, ...] = ()


@dataclass(frozen=True)
class GogInstallerInfo:
    installer_exe: Path | None
    expected_parts: tuple[str, ...] = ()
    missing_parts: tuple[str, ...] = ()

    @property
    def found(self) -> bool:
        return self.installer_exe is not None

    @property
    def complete(self) -> bool:
        return self.installer_exe is not None and not self.missing_parts


@dataclass
class SearchEnvironment:
    home_dir: Path | None = None
    platform: str = "linux"
    steam_roots: list[Path] = field(default_factory=list)
    gog_registry_paths: list[Path] = field(default_factory=list)
    fixed_drives: list[Path] = field(default_factory=list)
    removable_roots: list[Path] = field(default_factory=list)
    applications_dirs: list[Path] = field(default_factory=list)
    extra_roots: list[Path] = field(default_factory=list)
    env_vars: dict[str, str] | None = None
    registry_values: dict[str, str] | None = None


def _dir_names_for_manifest(manifest: ResolvedManifest) -> list[str]:
    inst = manifest.capabilities.get("installer") or {}
    names: list[str] = []
    for raw in inst.get("installDirNames") or []:
        if isinstance(raw, str):
            clean = raw.strip()
            if clean and not _is_unsafe_rel(clean) and clean not in names:
                names.append(clean)
    if manifest.product_name and not _is_unsafe_rel(manifest.product_name) and manifest.product_name not in names:
        names.append(manifest.product_name)
    pid = str(manifest.product.get("id") or "")
    if pid and not _is_unsafe_rel(pid) and pid not in names:
        names.append(pid)
    return names


def _resolve_case_insensitive(root: Path, rel: str) -> Path | None:
    parts = [p for p in rel.replace("\\", "/").split("/") if p and p != "."]
    if not parts:
        return None
    cur = root
    for part in parts:
        direct = cur / part
        if direct.exists():
            cur = direct
            continue
        if not cur.is_dir():
            return None
        low = part.lower()
        match: Path | None = None
        try:
            for entry in cur.iterdir():
                if entry.name.lower() == low:
                    match = entry
                    break
        except OSError:
            return None
        if match is None:
            return None
        cur = match
    return cur


def has_file_markers(directory: Path, manifest: ResolvedManifest) -> tuple[bool, tuple[str, ...]]:
    inst = manifest.capabilities.get("installer") or {}
    markers = [str(m) for m in (inst.get("fileMarkers") or []) if isinstance(m, str) and m]
    if not directory.is_dir():
        return False, tuple(markers)
    root = directory.resolve()
    missing: list[str] = []
    for m in markers:
        if _is_unsafe_rel(m):
            missing.append(m)
            continue
        cand = (root / m.replace("\\", "/")).resolve()
        if cand.is_relative_to(root) and cand.exists():
            continue
        ci_cand = _resolve_case_insensitive(root, m)
        if ci_cand is not None:
            ci_res = ci_cand.resolve()
            if ci_res.is_relative_to(root) and ci_res.exists():
                continue
        missing.append(m)
    return len(missing) == 0, tuple(missing)


def _parse_steam_libraries(vdf_path: Path) -> list[Path]:
    try:
        text = vdf_path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return []
    libs: list[Path] = []
    for match in _VDF_PATH_RE.finditer(text):
        raw = match.group(1).replace("\\\\", "\\").strip()
        if raw:
            libs.append(Path(raw))
    return libs


def _parse_acf_installdir(acf_path: Path) -> str | None:
    try:
        text = acf_path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return None
    match = _ACF_INSTALLDIR_RE.search(text)
    if match:
        val = match.group(1).strip()
        if val and not _is_unsafe_rel(val):
            return val
    return None


def _parse_heroic_installs(config_file: Path, gog_ids: set[str], dir_names: list[str]) -> list[Path]:
    try:
        data = json.loads(config_file.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError):
        return []
    entries = data.get("installed") if isinstance(data, dict) else data
    if not isinstance(entries, list):
        return []
    results: list[Path] = []
    lower_names = {n.lower() for n in dir_names}
    for entry in entries:
        if not isinstance(entry, dict):
            continue
        install_path = entry.get("install_path") or entry.get("installPath")
        if not isinstance(install_path, str) or not install_path.strip():
            continue
        app_name = str(entry.get("appName") or entry.get("app_name") or "")
        title = str(entry.get("title") or "")
        p = Path(install_path)
        if (gog_ids and app_name in gog_ids) or title.lower() in lower_names or p.name.lower() in lower_names:
            results.append(p)
    return results


def _parse_lutris_yaml_paths(yaml_file: Path) -> list[Path]:
    try:
        text = yaml_file.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return []
    found: list[Path] = []
    for line in text.splitlines():
        stripped = line.strip()
        for prefix in ("directory:", "exe:"):
            if stripped.lower().startswith(prefix):
                val = stripped[len(prefix) :].strip().strip("'\"")
                if val:
                    p = Path(val)
                    if prefix == "exe:":
                        found.append(p.parent)
                        if p.parent.parent != p.parent:
                            found.append(p.parent.parent)
                    else:
                        found.append(p)
    return found


def _default_removable_roots(platform_name: str) -> list[Path]:
    roots: list[Path] = []
    seen: set[str] = set()

    def _add(p: Path) -> None:
        key = str(p)
        if key in seen:
            return
        try:
            if p.is_dir() and not p.is_symlink():
                seen.add(key)
                roots.append(p)
        except OSError:
            return

    if platform_name == "macos":
        vols = Path("/Volumes")
        if vols.is_dir():
            try:
                for child in sorted(vols.iterdir()):
                    if child.is_symlink():
                        try:
                            if child.resolve() == Path("/"):
                                continue
                        except OSError:
                            continue
                    _add(child)
            except OSError:
                pass
        return roots

    if platform_name == "linux":
        _add(Path("/run/media/mmcblk0p1"))
        for base in (Path("/run/media"), Path("/media")):
            if not base.is_dir():
                continue
            try:
                for child in sorted(base.iterdir()):
                    if not child.is_dir() or child.is_symlink():
                        continue
                    _add(child)
                    try:
                        for sub in sorted(child.iterdir()):
                            _add(sub)
                    except OSError:
                        continue
            except OSError:
                continue
        mnt = Path("/mnt")
        if mnt.is_dir():
            try:
                for child in sorted(mnt.iterdir()):
                    _add(child)
            except OSError:
                pass
    return roots


def _expand_locator_tokens(
    raw_path: str,
    home: Path,
    env_vars: dict[str, str],
    fixed_drives: list[Path],
    removable_roots: list[Path],
    *,
    allow_removable: bool = True,
) -> list[str]:
    text = raw_path
    if text.startswith("~/") or text == "~":
        text = str(home) + text[1:]
    tokens = {
        "$GAMES": str(home / "Games"),
        "$LOCALAPPDATA": env_vars.get("LOCALAPPDATA") or str(home / "AppData" / "Local"),
        "$APPDATA": env_vars.get("APPDATA") or str(home / "AppData" / "Roaming"),
        "$PROGRAMFILES_X86": env_vars.get("ProgramFiles(x86)") or env_vars.get("PROGRAMFILES_X86") or str(home / "Program Files (x86)"),
        "$PROGRAMFILES": env_vars.get("ProgramFiles") or env_vars.get("PROGRAMFILES") or str(home / "Program Files"),
    }
    for tok, val in tokens.items():
        if tok in text:
            text = text.replace(tok, val)
    expanded = [text]
    if "$REMOVABLE" in text:
        if not allow_removable or not removable_roots:
            return []
        out: list[str] = []
        for item in expanded:
            for r in removable_roots:
                out.append(item.replace("$REMOVABLE", str(r).rstrip("/\\")))
        expanded = out
    if any("$DRIVE_C" in item for item in expanded):
        drives: list[str] = [str(d).rstrip("/\\") for d in fixed_drives]
        if allow_removable:
            drives.extend(str(r).rstrip("/\\") for r in removable_roots)
        if not drives:
            drives.append(env_vars.get("SYSTEMDRIVE", "C:").rstrip("/\\"))
        out = []
        for item in expanded:
            if "$DRIVE_C" in item:
                for d in drives:
                    out.append(item.replace("$DRIVE_C", d))
            else:
                out.append(item)
        expanded = out
    return expanded


def _expand_glob_pattern(pattern: str, skip_dirs: set[str], max_visited: int = _MAX_DISCOVERY_DIRS) -> list[Path]:
    norm = pattern.replace("\\", "/")
    if "*" not in norm and "?" not in norm:
        return [Path(norm)]
    is_abs = norm.startswith("/")
    drive_match = _DRIVE_LETTER_RE.match(norm)
    parts = [p for p in norm.split("/") if p]
    if not parts:
        return []
    if drive_match:
        cur_paths = [Path(parts[0] + "/")]
        parts = parts[1:]
    elif is_abs:
        cur_paths = [Path("/")]
    else:
        cur_paths = [Path(".")]
    visited = 0
    for idx, seg in enumerate(parts):
        has_wild = ("*" in seg) or ("?" in seg)
        next_paths: list[Path] = []
        seg_low = seg.lower()
        is_last = idx == len(parts) - 1
        for base in cur_paths:
            if visited >= max_visited:
                break
            if not has_wild:
                cand = base / seg
                if is_last or (cand.is_dir() and not cand.is_symlink()):
                    next_paths.append(cand)
                continue
            if not base.is_dir() or base.is_symlink():
                continue
            try:
                children = sorted(base.iterdir())
            except OSError:
                continue
            for child in children:
                visited += 1
                if visited > max_visited:
                    break
                if child.is_symlink() or not child.is_dir():
                    continue
                cname_low = child.name.lower()
                if cname_low in skip_dirs:
                    continue
                if fnmatch.fnmatchcase(cname_low, seg_low):
                    next_paths.append(child)
        cur_paths = next_paths
        if not cur_paths:
            break
    return cur_paths


def _walk_bounded_dirs(root: Path, max_depth: int, skip_dirs: set[str], max_visited: int = _MAX_DISCOVERY_DIRS) -> list[Path]:
    if max_depth <= 0 or not root.is_dir() or root.is_symlink():
        return [root]
    out: list[Path] = [root]
    queue: deque[tuple[Path, int]] = deque([(root, 0)])
    visited = 0
    while queue and visited < max_visited:
        cur, depth = queue.popleft()
        if depth >= max_depth:
            continue
        try:
            children = sorted(cur.iterdir())
        except OSError:
            continue
        for child in children:
            visited += 1
            if visited > max_visited:
                break
            try:
                if child.is_symlink() or not child.is_dir():
                    continue
            except OSError:
                continue
            if child.name.lower() in skip_dirs:
                continue
            out.append(child)
            if depth + 1 < max_depth:
                queue.append((child, depth + 1))
    return out


def _clean_registry_path(raw: str, *, strip_filename: bool = False) -> str:
    text = (raw or "").strip()
    if not text:
        return ""
    if text.startswith('"'):
        end = text.find('"', 1)
        if end > 1:
            text = text[1:end]
        else:
            text = text.strip('"')
    else:
        # Strip trailing icon index like ",0" or command flags after .exe
        exe_match = re.match(r"^(.+?\.exe)\b", text, re.IGNORECASE)
        if exe_match:
            text = exe_match.group(1)
        elif "," in text and re.search(r",\s*-?\d+$", text):
            text = text.rsplit(",", 1)[0]
    text = text.strip().strip('"')
    if not text:
        return ""
    if strip_filename or text.lower().endswith((".exe", ".dll", ".ico")):
        norm = text.replace("\\", "/")
        if "/" in norm:
            parent = norm.rsplit("/", 1)[0]
            return parent
    return text


def _lookup_reg_map(reg_map: dict[str, str], hive: str, key: str, value_name: str, view: str = "auto") -> str | None:
    norm_hive = hive.upper()
    norm_key = key.replace("/", "\\").strip("\\")
    norm_val = "" if value_name == "(Default)" else value_name
    candidates: list[str] = []
    if view in ("registry32", "registry64"):
        candidates.append(f"{norm_hive}\\{view}\\{norm_key}\\{norm_val}")
    candidates.append(f"{norm_hive}\\{norm_key}\\{norm_val}")
    if norm_val == "":
        candidates.append(f"{norm_hive}\\{norm_key}\\(Default)")
    lower_map = {k.replace("/", "\\").lower(): v for k, v in reg_map.items()}
    for cand in candidates:
        if cand.lower() in lower_map:
            val = lower_map[cand.lower()]
            if isinstance(val, str) and val.strip():
                return val
    return None


def _wow64_variants(key: str, view: str) -> list[str]:
    norm_key = key.replace("/", "\\").strip("\\")
    if view == "registry64":
        return [norm_key]
    if view == "registry32":
        if norm_key.lower().startswith("software\\") and "wow6432node\\" not in norm_key.lower():
            return ["SOFTWARE\\WOW6432Node\\" + norm_key[len("SOFTWARE\\"):]]
        return [norm_key]
    variants = [norm_key]
    if norm_key.lower().startswith("software\\") and "wow6432node\\" not in norm_key.lower():
        variants.append("SOFTWARE\\WOW6432Node\\" + norm_key[len("SOFTWARE\\"):])
    return variants


def _evaluate_registry_locators(
    reg_rules: list[dict[str, Any]],
    reg_map: dict[str, str] | None,
) -> list[str]:
    if not reg_rules or reg_map is None:
        return []
    results: list[str] = []
    for rr in reg_rules:
        if not isinstance(rr, dict):
            continue
        hive = str(rr.get("hive") or "HKLM").upper()
        raw_key = str(rr.get("key") or "").replace("/", "\\").strip("\\")
        if not raw_key:
            continue
        kind = str(rr.get("kind") or "path")
        view = str(rr.get("view") or "auto")
        strip_fn = bool(rr.get("stripFilename", False))
        val_name = rr.get("value")
        val_str = str(val_name) if isinstance(val_name, str) else None

        if kind == "uninstall":
            if raw_key.lower().startswith("software\\"):
                keys = _wow64_variants(raw_key, view)
            else:
                keys = _wow64_variants(f"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{raw_key}", view)
            names_to_try = [val_str] if val_str is not None else ["InstallLocation", "UninstallString", "DisplayIcon"]
            for k in keys:
                for vn in names_to_try:
                    raw = _lookup_reg_map(reg_map, hive, k, vn, view)
                    if raw:
                        cleaned = _clean_registry_path(raw, strip_filename=strip_fn or vn in ("UninstallString", "DisplayIcon"))
                        if cleaned:
                            results.append(cleaned)
        elif kind == "app_paths":
            if raw_key.lower().startswith("software\\"):
                keys = _wow64_variants(raw_key, view)
            else:
                keys = _wow64_variants(f"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\{raw_key}", view)
            names_to_try = [val_str] if val_str is not None else ["Path", ""]
            for k in keys:
                for vn in names_to_try:
                    raw = _lookup_reg_map(reg_map, hive, k, vn, view)
                    if raw:
                        cleaned = _clean_registry_path(raw, strip_filename=strip_fn or vn == "")
                        if cleaned:
                            results.append(cleaned)
        else:
            keys = _wow64_variants(raw_key, view)
            vn = "" if val_str is None else val_str
            for k in keys:
                raw = _lookup_reg_map(reg_map, hive, k, vn, view)
                if raw:
                    cleaned = _clean_registry_path(raw, strip_filename=strip_fn)
                    if cleaned:
                        results.append(cleaned)
    return results


def _wine_drive_c_roots(home: Path, platform_name: str) -> list[Path]:
    roots: list[Path] = [home / ".wine" / "drive_c"]
    bottles_parents = [
        home / ".local" / "share" / "bottles" / "bottles",
        home / ".var" / "app" / "com.usebottles.bottles" / "data" / "bottles" / "bottles",
        home / "Library" / "Application Support" / "CrossOver" / "Bottles",
        home / ".cxoffice",
        home / "Library" / "Containers" / "com.isaacmarovitz.Whisky" / "Bottles",
    ]
    if platform_name == "macos":
        bottles_parents.append(home / "Library" / "Application Support" / "Whisky" / "Bottles")
    for parent in bottles_parents:
        if not parent.is_dir():
            continue
        try:
            for child in sorted(parent.iterdir()):
                dc = child / "drive_c"
                if dc.is_dir():
                    roots.append(dc)
        except OSError:
            continue
    return roots


def _is_unsafe_rel(entry: str) -> bool:
    if not entry or "\x00" in entry:
        return True
    normalized = entry.replace("\\", "/")
    if normalized.startswith("/") or _DRIVE_LETTER_RE.match(normalized):
        return True
    parts = [p for p in normalized.split("/") if p]
    return any(p == ".." for p in parts)


def discover_game_installs(
    manifest: ResolvedManifest,
    env: SearchEnvironment | None = None,
    *,
    adapter_runner: GameAdapterRunner | None = None,
    data_dir: Path | None = None,
    game_dir: Path | None = None,
) -> list[GameInstallCandidate]:
    """Discover candidate game installations using declarative locators and store metadata."""
    cfg = env or SearchEnvironment(platform=manifest.platform)
    home = cfg.home_dir or Path.home()
    env_vars = dict(os.environ if cfg.env_vars is None else cfg.env_vars)
    inst = manifest.capabilities.get("installer") or {}
    dir_names = _dir_names_for_manifest(manifest)
    steam_app_id = str(inst.get("steamAppId") or "").strip()
    gog_ids = {str(x) for x in (inst.get("gogGameIds") or [])}
    scan_removable = inst.get("scanRemovableMedia", True) is not False

    removable_roots = list(cfg.removable_roots)
    if not removable_roots and scan_removable:
        removable_roots = _default_removable_roots(cfg.platform)

    raw_candidates: list[tuple[Path, str]] = []

    # 1. Explicit extra roots & declarative manifest locators (paths, globs, maxDepth, registry)
    for extra in cfg.extra_roots:
        raw_candidates.append((extra, "native"))
        for name in dir_names:
            raw_candidates.append((extra / name, "native"))

    for rule in inst.get("locators") or []:
        if not isinstance(rule, dict):
            continue
        platforms = rule.get("platforms")
        if isinstance(platforms, list) and cfg.platform not in platforms:
            continue
        source = str(rule.get("source") or "native")
        allow_rem = bool(rule.get("allowRemovable", scan_removable))
        skip_dirs = set(DEFAULT_SKIP_DIRS)
        for sd in rule.get("skipDirs") or []:
            if isinstance(sd, str) and sd.strip():
                skip_dirs.add(sd.strip().lower())
        raw_depth = rule.get("maxDepth")
        max_depth = int(raw_depth) if isinstance(raw_depth, int) and not isinstance(raw_depth, bool) and raw_depth > 0 else 0

        for raw_p in rule.get("paths") or []:
            if not isinstance(raw_p, str) or ".." in raw_p.replace("\\", "/").split("/"):
                continue
            for expanded in _expand_locator_tokens(
                raw_p,
                home,
                env_vars,
                cfg.fixed_drives,
                removable_roots,
                allow_removable=allow_rem,
            ):
                for matched in _expand_glob_pattern(expanded, skip_dirs):
                    if max_depth > 0:
                        for walked in _walk_bounded_dirs(matched, max_depth, skip_dirs):
                            raw_candidates.append((walked, source))
                    else:
                        raw_candidates.append((matched, source))

        reg_rules = rule.get("registry")
        if isinstance(reg_rules, list) and cfg.registry_values is not None:
            for rpath in _evaluate_registry_locators(reg_rules, cfg.registry_values):
                raw_candidates.append((Path(rpath), source))

    # 2. GOG registry paths (injected for cross-OS tests) and platform defaults
    for gp in cfg.gog_registry_paths:
        raw_candidates.append((gp, "gog"))

    if cfg.registry_values is not None:
        if steam_app_id:
            for rpath in _evaluate_registry_locators(
                [{"hive": "HKLM", "key": f"Steam App {steam_app_id}", "kind": "uninstall", "view": "auto"}],
                cfg.registry_values,
            ):
                raw_candidates.append((Path(rpath), "steam"))
        for gid in sorted(gog_ids):
            for rpath in _evaluate_registry_locators(
                [{"hive": "HKLM", "key": f"SOFTWARE\\GOG.com\\Games\\{gid}", "value": "path", "kind": "path", "view": "auto"}],
                cfg.registry_values,
            ):
                raw_candidates.append((Path(rpath), "gog"))

    for drive in cfg.fixed_drives:
        for name in dir_names:
            raw_candidates.append((drive / "GOG Games" / name, "gog"))
            raw_candidates.append((drive / "Program Files (x86)" / "GOG Galaxy" / "Games" / name, "gog"))
            raw_candidates.append((drive / "Program Files (x86)" / name, "native"))
            raw_candidates.append((drive / "Program Files" / name, "native"))
            raw_candidates.append((drive / "Games" / name, "native"))

    for app_dir in cfg.applications_dirs or ([Path("/Applications"), home / "Applications"] if cfg.platform == "macos" else []):
        for name in dir_names:
            raw_candidates.append((app_dir / name, "native"))
            raw_candidates.append((app_dir / f"{name}.app", "native"))

    for name in dir_names:
        raw_candidates.append((home / "Games" / name, "native"))
        raw_candidates.append((home / "Games" / "Heroic" / name, "heroic"))
        raw_candidates.append((home / "GOG Games" / name, "gog"))

    # 3. Removable media & Steam Deck SD card roots
    extra_steam_libs: list[Path] = []
    if scan_removable:
        for rem in removable_roots:
            for name in dir_names:
                raw_candidates.append((rem / name, "native"))
                raw_candidates.append((rem / "Games" / name, "native"))
                raw_candidates.append((rem / "GOG Games" / name, "gog"))
            if (rem / "SteamLibrary" / "steamapps").is_dir():
                extra_steam_libs.append(rem / "SteamLibrary")
            if (rem / "steamapps").is_dir():
                extra_steam_libs.append(rem)

    # 4. Steam libraryfolders.vdf + appmanifest_<appid>.acf
    steam_roots = list(cfg.steam_roots)
    if not cfg.steam_roots:
        if cfg.platform == "macos":
            steam_roots.append(home / "Library" / "Application Support" / "Steam")
        elif cfg.platform == "windows":
            steam_roots.extend(
                [
                    Path(env_vars.get("ProgramFiles(x86)") or str(home / "Program Files (x86)")) / "Steam",
                    Path(env_vars.get("ProgramFiles") or str(home / "Program Files")) / "Steam",
                ]
            )
        else:
            steam_roots.extend(
                [
                    home / ".local" / "share" / "Steam",
                    home / ".steam" / "steam",
                    home / ".var" / "app" / "com.valvesoftware.Steam" / ".local" / "share" / "Steam",
                ]
            )
    all_steam_libs: list[Path] = list(extra_steam_libs)
    for root in steam_roots:
        all_steam_libs.append(root)
        all_steam_libs.extend(_parse_steam_libraries(root / "steamapps" / "libraryfolders.vdf"))
    for lib in all_steam_libs:
        steamapps = lib / "steamapps"
        if steam_app_id:
            acf_dir = _parse_acf_installdir(steamapps / f"appmanifest_{steam_app_id}.acf")
            if acf_dir:
                raw_candidates.append((steamapps / "common" / acf_dir, "steam"))
        for name in dir_names:
            raw_candidates.append((steamapps / "common" / name, "steam"))

    # 5. Heroic installed.json
    heroic_configs = [
        home / ".config" / "heroic" / "gog_store" / "installed.json",
        home / ".var" / "app" / "com.heroicgameslauncher.hgl" / "config" / "heroic" / "gog_store" / "installed.json",
        home / "Library" / "Application Support" / "heroic" / "gog_store" / "installed.json",
    ]
    for hcfg in heroic_configs:
        if hcfg.is_file():
            for hp in _parse_heroic_installs(hcfg, gog_ids, dir_names):
                raw_candidates.append((hp, "heroic"))

    # 6. Lutris YAML entries
    lutris_dirs = [
        home / ".local" / "share" / "lutris" / "games",
        home / ".var" / "app" / "net.lutris.Lutris" / "data" / "lutris" / "games",
    ]
    for ldir in lutris_dirs:
        if ldir.is_dir():
            try:
                for yml in sorted(ldir.glob("*.yml")):
                    for lp in _parse_lutris_yaml_paths(yml):
                        raw_candidates.append((lp, "lutris"))
            except OSError:
                continue

    # 7. Wine, CrossOver, Whisky, and Bottles drive_c prefixes
    for drive_c in _wine_drive_c_roots(home, cfg.platform):
        low = str(drive_c).lower()
        src = "crossover" if ("crossover" in low or ".cxoffice" in low) else "whisky" if "whisky" in low else "bottles" if "bottles" in low else "wine"
        for name in dir_names:
            raw_candidates.append((drive_c / "GOG Games" / name, src))
            raw_candidates.append((drive_c / "Program Files" / name, src))
            raw_candidates.append((drive_c / "Program Files (x86)" / name, src))
            raw_candidates.append((drive_c / "Program Files (x86)" / "GOG Galaxy" / "Games" / name, src))
            raw_candidates.append((drive_c / "Games" / name, src))

    # 8. Optional Game Adapter detect_game hook
    if adapter_runner is not None and data_dir is not None:
        try:
            res = adapter_runner.invoke(
                "detect_game",
                game_dir=str(game_dir) if game_dir else None,
                data_dir=str(data_dir),
                settings={},
                payload={},
            )
            if res.ok and res.result:
                for item in res.result.get("candidates") or []:
                    if isinstance(item, dict) and isinstance(item.get("path"), str):
                        raw_candidates.append((Path(item["path"]), str(item.get("source") or "adapter")))
        except Exception:
            pass

    found: list[GameInstallCandidate] = []
    seen: set[str] = set()
    for cand_path, source in raw_candidates:
        ok, _ = has_file_markers(cand_path, manifest)
        if not ok:
            continue
        norm = normalize_game_path(cand_path)
        key = str(norm).lower() if cfg.platform == "windows" else str(norm)
        if key in seen:
            continue
        seen.add(key)
        found.append(GameInstallCandidate(path=norm, source=source, label=f"{manifest.product_name} ({source})"))
    return found


def resolve_chosen_game_dir(picked: Path | str, manifest: ResolvedManifest) -> Path | None:
    """Resolve a user-selected directory (or a parent/nested folder) to the game root."""
    base = normalize_game_path(picked)
    dir_names = _dir_names_for_manifest(manifest)
    inst = manifest.capabilities.get("installer") or {}
    steam_app_id = str(inst.get("steamAppId") or "").strip()
    probes: list[Path] = [base]
    if steam_app_id:
        for acf_path, common_root in (
            (base / "steamapps" / f"appmanifest_{steam_app_id}.acf", base / "steamapps" / "common"),
            (base / f"appmanifest_{steam_app_id}.acf", base / "common"),
        ):
            acf_dir = _parse_acf_installdir(acf_path)
            if acf_dir:
                probes.append(common_root / acf_dir)
    for name in dir_names:
        probes.extend(
            [
                base / name,
                base / f"{name}.app",
                base / "common" / name,
                base / "steamapps" / "common" / name,
            ]
        )
    if base.parent != base:
        probes.append(base.parent)
    for probe in probes:
        ok, _ = has_file_markers(probe, manifest)
        if ok:
            return normalize_game_path(probe)
    return None


def verify_game_edition(
    game_dir: Path | None,
    manifest: ResolvedManifest,
    *,
    adapter_runner: GameAdapterRunner | None = None,
    data_dir: Path | None = None,
    invoke_adapter: bool = False,
) -> EditionVerification:
    """Verify file markers and SHA-256 edition fingerprints for a game directory."""
    ui = manifest.ui_strings
    missing_title = ui["ui.home.status.missing_game"]
    if game_dir is None:
        return EditionVerification(False, "missing", None, missing_title, "")

    ok, missing = has_file_markers(game_dir, manifest)
    if not ok:
        return EditionVerification(False, "missing", None, missing_title, "", missing)

    if invoke_adapter and adapter_runner is not None and data_dir is not None:
        try:
            res = adapter_runner.invoke(
                "verify_edition",
                game_dir=str(game_dir),
                data_dir=str(data_dir),
                settings={},
                payload={},
            )
            if res.ok and res.result:
                st = str(res.result.get("status") or "unknown")
                ed_id = res.result.get("editionId")
                summary = str(res.result.get("summary") or "")
                ed_label = manifest.editions.get(str(ed_id), summary) if ed_id else summary
                if st == "supported":
                    return EditionVerification(True, "supported", str(ed_id) if ed_id else None, ui["ui.home.status.ready"], ed_label or "<GAME_DIR>")
                if st == "compatible":
                    return EditionVerification(True, "compatible", str(ed_id) if ed_id else None, ui["ui.home.status.compatible"], ed_label or "<GAME_DIR>")
                if st == "unsupported":
                    return EditionVerification(False, "unsupported", str(ed_id) if ed_id else None, ui["ui.home.status.unsupported"], ed_label or summary)
                return EditionVerification(True, "unknown", None, ui["ui.home.status.unknown_edition"], ed_label or "<GAME_DIR>")
        except Exception:
            pass

    inst = manifest.capabilities.get("installer") or {}
    editions = [e for e in (inst.get("editions") or []) if isinstance(e, dict)]
    hashed_editions = [e for e in editions if isinstance(e.get("sha256"), dict) and e["sha256"]]
    fallback_editions = [e for e in editions if not (isinstance(e.get("sha256"), dict) and e["sha256"])]

    root_resolved = game_dir.resolve()
    digest_cache: dict[str, str | None] = {}

    def _digest_for(rel_file: str) -> str | None:
        if rel_file in digest_cache:
            return digest_cache[rel_file]
        if _is_unsafe_rel(rel_file):
            digest_cache[rel_file] = None
            return None
        cand = (root_resolved / rel_file.replace("\\", "/")).resolve()
        if not cand.is_relative_to(root_resolved) or not cand.is_file():
            ci_cand = _resolve_case_insensitive(root_resolved, rel_file)
            if ci_cand is None:
                digest_cache[rel_file] = None
                return None
            cand = ci_cand.resolve()
            if not cand.is_relative_to(root_resolved) or not cand.is_file():
                digest_cache[rel_file] = None
                return None
        d = sha256_file(cand)
        digest_cache[rel_file] = d
        return d

    for ed in hashed_editions:
        sha_map: dict[str, str] = ed["sha256"]
        if all((_digest_for(rel) or "").lower() == expected.lower() for rel, expected in sha_map.items()):
            ed_id = str(ed.get("id") or "")
            label = manifest.editions.get(ed_id, ed_id)
            st = str(ed.get("status") or "supported")
            if st == "supported":
                return EditionVerification(True, "supported", ed_id, ui["ui.home.status.ready"], label or "<GAME_DIR>")
            if st == "compatible":
                return EditionVerification(True, "compatible", ed_id, ui["ui.home.status.compatible"], label or "<GAME_DIR>")
            return EditionVerification(False, "unsupported", ed_id, ui["ui.home.status.unsupported"], label or ed_id)

    if not hashed_editions:
        for ed in fallback_editions:
            ed_id = str(ed.get("id") or "")
            label = manifest.editions.get(ed_id, ed_id)
            st = str(ed.get("status") or "supported")
            if st == "supported":
                return EditionVerification(True, "supported", ed_id, ui["ui.home.status.ready"], label or "<GAME_DIR>")
            if st == "compatible":
                return EditionVerification(True, "compatible", ed_id, ui["ui.home.status.compatible"], label or "<GAME_DIR>")
            return EditionVerification(False, "unsupported", ed_id, ui["ui.home.status.unsupported"], label or ed_id)

    if hashed_editions:
        return EditionVerification(True, "unknown", None, ui["ui.home.status.unknown_edition"], "<GAME_DIR>")
    return EditionVerification(True, "supported", None, ui["ui.home.status.ready"], "<GAME_DIR>")


MAX_GOG_BIN_PARTS = 128


def inspect_gog_installer(path: Path | str, manifest: ResolvedManifest) -> GogInstallerInfo:
    """Locate a GOG offline setup_*.exe installer and verify all multi-part .bin files exist."""
    inst = manifest.capabilities.get("installer") or {}
    prefix = str(inst.get("gogInstallerPrefix") or "setup_").lower()
    declared_parts = int(inst.get("gogBinParts") or 0)
    target = Path(path).expanduser()
    exe: Path | None = None

    if target.is_file():
        low = target.name.lower()
        if low.startswith(prefix) and low.endswith(".exe"):
            exe = target
    elif target.is_dir():
        try:
            for entry in sorted(target.iterdir(), reverse=True):
                low = entry.name.lower()
                if entry.is_file() and low.startswith(prefix) and low.endswith(".exe"):
                    exe = entry
                    break
        except OSError:
            return GogInstallerInfo(None)

    if exe is None:
        return GogInstallerInfo(None)

    folder = exe.parent
    stem = exe.stem
    if declared_parts < 0 or declared_parts > MAX_GOG_BIN_PARTS:
        return GogInstallerInfo(installer_exe=exe, expected_parts=(), missing_parts=(f"{stem}-invalid-part-count.bin",))
    max_part = declared_parts
    try:
        for entry in folder.iterdir():
            if not entry.is_file():
                continue
            if entry.name.lower().startswith(f"{stem.lower()}-"):
                m = _BIN_PART_RE.search(entry.name)
                if m:
                    part_num = int(m.group(1))
                    if part_num <= 0 or part_num > MAX_GOG_BIN_PARTS:
                        return GogInstallerInfo(installer_exe=exe, expected_parts=(), missing_parts=(entry.name,))
                    max_part = max(max_part, part_num)
    except OSError:
        pass

    expected = tuple(f"{stem}-{idx}.bin" for idx in range(1, max_part + 1))
    missing = tuple(part for part in expected if not (folder / part).is_file())
    return GogInstallerInfo(installer_exe=exe, expected_parts=expected, missing_parts=missing)


def _installer_match_tokens(manifest: ResolvedManifest) -> list[str]:
    tokens: list[str] = []
    inst = manifest.capabilities.get("installer") or {}
    raw_items: list[str] = []
    pid = str(manifest.product.get("id") or "")
    if pid:
        raw_items.append(pid)
    if manifest.product_name:
        raw_items.append(manifest.product_name)
    for name in inst.get("installDirNames") or []:
        if isinstance(name, str):
            raw_items.append(name)
    for gid in inst.get("gogGameIds") or []:
        if isinstance(gid, str):
            raw_items.append(gid)
    for item in raw_items:
        norm = re.sub(r"[^a-z0-9]+", "", item.lower())
        if len(norm) >= 3 and norm not in tokens:
            tokens.append(norm)
    return tokens


def discover_gog_installers(
    manifest: ResolvedManifest,
    env: SearchEnvironment | None = None,
) -> list[GogInstallerInfo]:
    """Auto-discover matching GOG offline installers in Downloads, Desktop, and Documents."""
    cfg = env or SearchEnvironment(platform=manifest.platform)
    home = cfg.home_dir or Path.home()
    inst = manifest.capabilities.get("installer") or {}
    prefix = str(inst.get("gogInstallerPrefix") or "setup_").lower()
    specific_prefix = prefix != "setup_"
    tokens = _installer_match_tokens(manifest)

    scan_dirs: list[Path] = [home / "Downloads", home / "Desktop", home / "Documents"]
    downloads = home / "Downloads"
    if downloads.is_dir():
        try:
            for child in sorted(downloads.iterdir()):
                if child.is_dir() and not child.is_symlink() and child.name.lower() not in DEFAULT_SKIP_DIRS:
                    scan_dirs.append(child)
        except OSError:
            pass
    for extra in cfg.extra_roots:
        scan_dirs.append(extra)

    found: list[GogInstallerInfo] = []
    seen: set[str] = set()
    for d in scan_dirs:
        if not d.is_dir():
            continue
        try:
            entries = sorted(d.iterdir(), reverse=True)
        except OSError:
            continue
        for entry in entries:
            if not entry.is_file():
                continue
            low = entry.name.lower()
            if not low.startswith(prefix) or not low.endswith(".exe"):
                continue
            if not specific_prefix:
                stem_norm = re.sub(r"[^a-z0-9]+", "", entry.stem.lower())
                if tokens and not any(tok in stem_norm for tok in tokens):
                    continue
            key = str(entry.resolve()) if entry.exists() else str(entry)
            if cfg.platform == "windows":
                key = key.lower()
            if key in seen:
                continue
            info = inspect_gog_installer(entry, manifest)
            if info.found:
                seen.add(key)
                found.append(info)
    return found


def find_extractor_tool(
    name: str,
    *,
    app_dir: Path | None = None,
    platform_name: str = "linux",
    which_fn: Callable[[str], str | None] = shutil.which,
) -> str | None:
    """Resolve innoextract/unar/lsar preferring bundled tools over system PATH."""
    exe_name = f"{name}.exe" if platform_name == "windows" and not name.lower().endswith(".exe") else name
    search_dirs: list[Path] = []
    env_tools = os.environ.get("PSYLAUNCH_TOOLS_DIR", "").strip()
    if env_tools:
        search_dirs.append(Path(env_tools))
    if app_dir is not None:
        search_dirs.append(app_dir / "tools")
        search_dirs.append(app_dir / "Contents" / "Resources" / "tools")
        search_dirs.append(app_dir / "Contents" / "MacOS" / "tools")
    if platform_name == "linux":
        search_dirs.extend([Path("/app/lib/recomp-tools/usr/bin"), Path("/app/bin")])
    elif platform_name == "macos":
        search_dirs.extend([Path("/opt/homebrew/bin"), Path("/usr/local/bin")])

    for d in search_dirs:
        cand = d / exe_name
        try:
            if cand.is_file() and (platform_name == "windows" or os.access(cand, os.X_OK)):
                return str(cand)
        except OSError:
            continue
    return which_fn(exe_name) or (which_fn(name) if exe_name != name else None)


def _installer_total_bytes(info: GogInstallerInfo) -> int:
    total = 0
    if info.installer_exe is not None:
        folder = info.installer_exe.parent
        try:
            total += info.installer_exe.stat().st_size
        except OSError:
            pass
        for part in info.expected_parts:
            try:
                total += (folder / part).stat().st_size
            except OSError:
                pass
    return total


def _default_free_bytes(path: Path) -> int:
    probe = path
    while not probe.exists() and probe.parent != probe:
        probe = probe.parent
    return shutil.disk_usage(probe).free


def validate_archive_entry_path(dest_root: Path, entry_path: str) -> Path:
    """Ensure an archive member path stays strictly inside dest_root."""
    if _is_unsafe_rel(entry_path):
        raise ValueError(f"Unsafe archive entry path rejected: {entry_path!r}")
    root = dest_root.resolve()
    rel = Path(entry_path.replace("\\", "/"))
    candidate = (root / rel).resolve()
    if not candidate.is_relative_to(root):
        raise ValueError(f"Archive entry escapes destination: {entry_path!r}")
    return candidate


def validate_extracted_tree(staging_dir: Path) -> None:
    """Reject symlinks escaping staging_dir inside an extracted game tree."""
    root = staging_dir.resolve()
    for dirpath, dirnames, filenames in os.walk(root, followlinks=False):
        cur = Path(dirpath)
        for name in [*dirnames, *filenames]:
            p = cur / name
            if p.is_symlink():
                target = p.resolve()
                if not target.is_relative_to(root):
                    raise ValueError(f"Unsafe symlink escapes staging directory: {p.name}")


def default_gog_install_dir(manifest: ResolvedManifest, home_dir: Path | None = None, platform_name: str = "linux") -> Path:
    pid = str(manifest.product.get("id") or "game")
    if platform_name == "windows":
        base = Path(os.environ.get("LOCALAPPDATA") or (home_dir or Path.home()) / "AppData" / "Local")
        return base / "Psylaunch" / pid / "Game"
    return (home_dir or Path.home()) / "Games" / pid


def _default_run_cmd(cmd: list[str]) -> tuple[int, str, str]:
    proc = subprocess.run(cmd, capture_output=True, text=True, shell=False, check=False)
    return proc.returncode, proc.stdout or "", proc.stderr or ""


def _run_streaming_cmd(
    cmd: list[str],
    *,
    env: dict[str, str] | None,
    on_progress: Callable[[float, str], None] | None,
    cancel_event: threading.Event | None,
    ui_strings: dict[str, str],
) -> tuple[int, str]:
    if cancel_event is not None and cancel_event.is_set():
        raise InstallerCanceledError(ui_text(ui_strings, "ui.installer.canceled"))
    proc = subprocess.Popen(
        cmd,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
        shell=False,
        env=env,
        start_new_session=(os.name == "posix"),
    )
    stderr_chunks: list[str] = []

    def _drain_stderr() -> None:
        if proc.stderr is not None:
            stderr_chunks.append(proc.stderr.read())

    err_thread = threading.Thread(target=_drain_stderr, daemon=True)
    err_thread.start()
    stop_watch = threading.Event()
    canceled = False

    def _watch_cancel() -> None:
        nonlocal canceled
        while not stop_watch.is_set():
            if cancel_event is not None and cancel_event.is_set():
                canceled = True
                terminate_process_tree(proc)
                return
            stop_watch.wait(0.05)

    cancel_thread: threading.Thread | None = None
    if cancel_event is not None:
        cancel_thread = threading.Thread(target=_watch_cancel, daemon=True)
        cancel_thread.start()

    frac = 0.15
    try:
        if proc.stdout is not None:
            for line in proc.stdout:
                if cancel_event is not None and cancel_event.is_set():
                    canceled = True
                    terminate_process_tree(proc)
                    break
                text = line.strip()
                if on_progress is not None and text and (text.startswith('- "') or "Extracting" in text or text.endswith("OK.")):
                    frac = min(0.92, frac + 0.005)
                    pct = int(round(frac * 100))
                    on_progress(frac, ui_text(ui_strings, "ui.installer.extracting_progress", percent=pct))
        proc.wait()
    finally:
        stop_watch.set()
        if cancel_thread is not None:
            cancel_thread.join(timeout=1.0)
        err_thread.join(timeout=1.0)
    if canceled or (cancel_event is not None and cancel_event.is_set()):
        raise InstallerCanceledError(ui_text(ui_strings, "ui.installer.canceled"))
    return proc.returncode, "".join(stderr_chunks)


def extract_gog_installer(
    installer_path: Path | str,
    manifest: ResolvedManifest,
    *,
    dest_dir: Path | None = None,
    platform_name: str = "linux",
    which_fn: Callable[[str], str | None] = shutil.which,
    run_cmd: Callable[[list[str]], tuple[int, str, str]] | None = None,
    app_dir: Path | None = None,
    on_progress: Callable[[float, str], None] | None = None,
    cancel_event: threading.Event | None = None,
    free_bytes_fn: Callable[[Path], int] | None = None,
) -> Path:
    """Validate and safely unpack a GOG offline backup installer into a user-writable directory."""
    info = inspect_gog_installer(installer_path, manifest)
    if not info.found or info.installer_exe is None:
        raise ValueError("Selected file or folder does not contain a matching GOG installer (.exe).")
    if not info.complete:
        raise ValueError(f"Missing GOG installer parts: {', '.join(info.missing_parts)}")
    if cancel_event is not None and cancel_event.is_set():
        raise InstallerCanceledError(ui_text(manifest.ui_strings, "ui.installer.canceled"))

    target_dir = dest_dir if dest_dir is not None else default_gog_install_dir(manifest, platform_name=platform_name)
    target_dir.parent.mkdir(parents=True, exist_ok=True)

    inst = manifest.capabilities.get("installer") or {}
    declared_req = int(inst.get("requiredBytes") or 0)
    est_req = int(_installer_total_bytes(info) * 2.2)
    required_bytes = max(declared_req, est_req)
    if required_bytes > 0:
        avail_fn = free_bytes_fn or _default_free_bytes
        try:
            available = avail_fn(target_dir.parent)
        except OSError:
            available = -1
        if available is not None and 0 <= available < required_bytes:
            raise RuntimeError(
                ui_text(
                    manifest.ui_strings,
                    "ui.installer.low_disk_space",
                    required=_format_bytes(required_bytes),
                    available=_format_bytes(available),
                )
            )

    if on_progress is not None:
        on_progress(0.05, ui_text(manifest.ui_strings, "ui.installer.extracting"))

    staging = target_dir.parent / f".{target_dir.name}.extracting-{uuid.uuid4().hex[:8]}"
    staging.mkdir(parents=True, exist_ok=True)
    list_runner = run_cmd or _default_run_cmd
    try:
        def _run_extract(cmd: list[str], tool_path: str | None) -> tuple[int, str]:
            if run_cmd is not None:
                if cancel_event is not None and cancel_event.is_set():
                    raise InstallerCanceledError(ui_text(manifest.ui_strings, "ui.installer.canceled"))
                rc, _out, err = run_cmd(cmd)
                if cancel_event is not None and cancel_event.is_set():
                    raise InstallerCanceledError(ui_text(manifest.ui_strings, "ui.installer.canceled"))
                return rc, err
            child_env = dict(os.environ)
            if tool_path:
                tool_dir = str(Path(tool_path).parent)
                cur_path = child_env.get("PATH", "")
                child_env["PATH"] = f"{tool_dir}{os.pathsep}{cur_path}" if cur_path else tool_dir
            return _run_streaming_cmd(
                cmd,
                env=child_env,
                on_progress=on_progress,
                cancel_event=cancel_event,
                ui_strings=manifest.ui_strings,
            )

        if platform_name == "windows":
            cmd = [
                str(info.installer_exe),
                "/VERYSILENT",
                "/SILENT",
                "/NOGUI",
                "/SP-",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                f"/DIR={staging}",
            ]
            rc, err = _run_extract(cmd, None)
            if rc != 0:
                raise RuntimeError(f"GOG installer exited with code {rc}: {err.strip()}")
        else:
            inno = find_extractor_tool("innoextract", app_dir=app_dir, platform_name=platform_name, which_fn=which_fn)
            if inno:
                lrc, lout, lerr = list_runner([inno, "--list", str(info.installer_exe)])
                if lrc != 0:
                    raise RuntimeError(f"innoextract --list failed ({lrc}): {lerr.strip()}")
                for line in lout.splitlines():
                    m = re.match(r'^-\s+"([^"]+)"', line.strip())
                    if m:
                        validate_archive_entry_path(staging, m.group(1))
                if on_progress is not None:
                    on_progress(0.15, ui_text(manifest.ui_strings, "ui.installer.extracting_progress", percent=15))
                erc, eerr = _run_extract([inno, "--extract", "--output-dir", str(staging), str(info.installer_exe)], inno)
                if erc != 0:
                    raise RuntimeError(f"innoextract --extract failed ({erc}): {eerr.strip()}")
            else:
                unar = find_extractor_tool("unar", app_dir=app_dir, platform_name=platform_name, which_fn=which_fn)
                if not unar:
                    ui = manifest.ui_strings
                    raise RuntimeError(ui["ui.installer.missing_extractor"])
                lsar = find_extractor_tool("lsar", app_dir=app_dir, platform_name=platform_name, which_fn=which_fn)
                if not lsar:
                    raise RuntimeError("lsar is required to validate archive entries before running unar")
                lrc, lout, lerr = list_runner([lsar, "-j", str(info.installer_exe)])
                if lrc != 0:
                    raise RuntimeError(f"lsar -j failed ({lrc}): {lerr.strip()}")
                try:
                    listing = json.loads(lout)
                    contents = listing.get("lsarContents") if isinstance(listing, dict) else None
                    if not isinstance(contents, list):
                        raise ValueError("Missing lsarContents array")
                except (ValueError, json.JSONDecodeError) as exc:
                    raise RuntimeError(f"Invalid lsar JSON output: {exc}") from exc
                staging_root = staging.resolve()
                for entry in contents:
                    if not isinstance(entry, dict):
                        continue
                    fname = entry.get("XADFileName")
                    if isinstance(fname, str) and fname:
                        member_path = validate_archive_entry_path(staging_root, fname)
                        link_target = entry.get("XADLinkTarget")
                        if entry.get("XADIsLink") or isinstance(link_target, str):
                            if not isinstance(link_target, str) or not link_target:
                                raise ValueError(f"Invalid link entry in archive: {fname!r}")
                            if link_target.replace("\\", "/").startswith("/") or _DRIVE_LETTER_RE.match(link_target):
                                raise ValueError(f"Absolute link target rejected in archive: {link_target!r}")
                            resolved_link = (member_path.parent / link_target.replace("\\", "/")).resolve()
                            if not resolved_link.is_relative_to(staging_root):
                                raise ValueError(f"Link target escapes staging directory: {link_target!r}")
                if on_progress is not None:
                    on_progress(0.15, ui_text(manifest.ui_strings, "ui.installer.extracting_progress", percent=15))
                erc, eerr = _run_extract([unar, "-force-overwrite", "-no-directory", "-output-directory", str(staging), str(info.installer_exe)], unar)
                if erc != 0:
                    raise RuntimeError(f"unar failed ({erc}): {eerr.strip()}")

        if cancel_event is not None and cancel_event.is_set():
            raise InstallerCanceledError(ui_text(manifest.ui_strings, "ui.installer.canceled"))

        validate_extracted_tree(staging)
        candidate = staging
        ok_root, _ = has_file_markers(candidate, manifest)
        if not ok_root and (staging / "app").is_dir():
            ok_app, _ = has_file_markers(staging / "app", manifest)
            if ok_app:
                candidate = staging / "app"
        ok_final, missing = has_file_markers(candidate, manifest)
        if not ok_final:
            raise RuntimeError(f"Extracted archive is missing expected files: {', '.join(missing)}")

        backup: Path | None = None
        if target_dir.exists():
            backup = target_dir.parent / f".{target_dir.name}.bak-{uuid.uuid4().hex[:8]}"
            target_dir.rename(backup)
        try:
            candidate.rename(target_dir)
        except Exception:
            if backup is not None and backup.exists() and not target_dir.exists():
                backup.rename(target_dir)
            raise
        if backup is not None and backup.exists():
            shutil.rmtree(backup, ignore_errors=True)
        if on_progress is not None:
            on_progress(1.0, ui_text(manifest.ui_strings, "ui.installer.complete"))
        return target_dir
    finally:
        if staging.exists():
            shutil.rmtree(staging, ignore_errors=True)
