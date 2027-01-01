"""Multi-store game discovery, SHA-256 edition verification, and GOG offline installer extraction."""
from __future__ import annotations

import hashlib
import json
import os
import re
import shutil
import subprocess
import uuid
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable

from .adapter import GameAdapterRunner
from .manifest import ResolvedManifest

_PORTAL_DOC_RE = re.compile(r"^/run/user/\d+/doc(?:/|$)")
_VDF_PATH_RE = re.compile(r'"path"\s+"([^"]+)"', re.IGNORECASE)
_ACF_INSTALLDIR_RE = re.compile(r'"installdir"\s+"([^"]+)"', re.IGNORECASE)
_BIN_PART_RE = re.compile(r"-(\d+)\.bin$", re.IGNORECASE)
_DRIVE_LETTER_RE = re.compile(r"^[A-Za-z]:")


def is_portal_path(path: Path | str) -> bool:
    """Return True when path is backed by an XDG Document Portal mount."""
    text = str(path).replace("\\", "/")
    if _PORTAL_DOC_RE.match(text):
        return True
    runtime = os.environ.get("XDG_RUNTIME_DIR", "").rstrip("/")
    if runtime and (text == f"{runtime}/doc" or text.startswith(f"{runtime}/doc/")):
        return True
    return False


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
    applications_dirs: list[Path] = field(default_factory=list)
    extra_roots: list[Path] = field(default_factory=list)
    env_vars: dict[str, str] | None = None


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


def _expand_locator_tokens(raw_path: str, home: Path, env_vars: dict[str, str]) -> list[str]:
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
    if "$DRIVE_C" in text:
        return [text.replace("$DRIVE_C", env_vars.get("SYSTEMDRIVE", "C:") + "/")]
    return [text]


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

    raw_candidates: list[tuple[Path, str]] = []

    # 1. Explicit extra roots & declarative manifest locators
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
        for raw_p in rule.get("paths") or []:
            if not isinstance(raw_p, str) or _is_unsafe_rel(raw_p) and ".." in raw_p.replace("\\", "/").split("/"):
                continue
            for expanded in _expand_locator_tokens(raw_p, home, env_vars):
                raw_candidates.append((Path(expanded), source))

    # 2. GOG registry paths (injected for cross-OS tests) and platform defaults
    for gp in cfg.gog_registry_paths:
        raw_candidates.append((gp, "gog"))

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

    # 3. Steam libraryfolders.vdf + appmanifest_<appid>.acf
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
    all_steam_libs: list[Path] = []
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

    # 4. Heroic installed.json
    heroic_configs = [
        home / ".config" / "heroic" / "gog_store" / "installed.json",
        home / ".var" / "app" / "com.heroicgameslauncher.hgl" / "config" / "heroic" / "gog_store" / "installed.json",
        home / "Library" / "Application Support" / "heroic" / "gog_store" / "installed.json",
    ]
    for hcfg in heroic_configs:
        if hcfg.is_file():
            for hp in _parse_heroic_installs(hcfg, gog_ids, dir_names):
                raw_candidates.append((hp, "heroic"))

    # 5. Lutris YAML entries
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

    # 6. Wine, CrossOver, Whisky, and Bottles drive_c prefixes
    for drive_c in _wine_drive_c_roots(home, cfg.platform):
        low = str(drive_c).lower()
        src = "crossover" if ("crossover" in low or ".cxoffice" in low) else "whisky" if "whisky" in low else "bottles" if "bottles" in low else "wine"
        for name in dir_names:
            raw_candidates.append((drive_c / "GOG Games" / name, src))
            raw_candidates.append((drive_c / "Program Files" / name, src))
            raw_candidates.append((drive_c / "Program Files (x86)" / name, src))
            raw_candidates.append((drive_c / "Program Files (x86)" / "GOG Galaxy" / "Games" / name, src))
            raw_candidates.append((drive_c / "Games" / name, src))

    # 7. Optional Game Adapter detect_game hook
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


def extract_gog_installer(
    installer_path: Path | str,
    manifest: ResolvedManifest,
    *,
    dest_dir: Path | None = None,
    platform_name: str = "linux",
    which_fn: Callable[[str], str | None] = shutil.which,
    run_cmd: Callable[[list[str]], tuple[int, str, str]] = _default_run_cmd,
) -> Path:
    """Validate and safely unpack a GOG offline backup installer into a user-writable directory."""
    info = inspect_gog_installer(installer_path, manifest)
    if not info.found or info.installer_exe is None:
        raise ValueError("Selected file or folder does not contain a matching GOG installer (.exe).")
    if not info.complete:
        raise ValueError(f"Missing GOG installer parts: {', '.join(info.missing_parts)}")

    target_dir = dest_dir if dest_dir is not None else default_gog_install_dir(manifest, platform_name=platform_name)
    target_dir.parent.mkdir(parents=True, exist_ok=True)
    staging = target_dir.parent / f".{target_dir.name}.extracting-{uuid.uuid4().hex[:8]}"
    staging.mkdir(parents=True, exist_ok=True)
    try:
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
            rc, _out, err = run_cmd(cmd)
            if rc != 0:
                raise RuntimeError(f"GOG installer exited with code {rc}: {err.strip()}")
        else:
            inno = which_fn("innoextract")
            if inno:
                lrc, lout, lerr = run_cmd([inno, "--list", str(info.installer_exe)])
                if lrc != 0:
                    raise RuntimeError(f"innoextract --list failed ({lrc}): {lerr.strip()}")
                for line in lout.splitlines():
                    m = re.match(r'^-\s+"([^"]+)"', line.strip())
                    if m:
                        validate_archive_entry_path(staging, m.group(1))
                erc, _eout, eerr = run_cmd([inno, "--extract", "--output-dir", str(staging), str(info.installer_exe)])
                if erc != 0:
                    raise RuntimeError(f"innoextract --extract failed ({erc}): {eerr.strip()}")
            else:
                unar = which_fn("unar")
                if not unar:
                    ui = manifest.ui_strings
                    raise RuntimeError(ui["ui.installer.missing_extractor"])
                lsar = which_fn("lsar")
                if not lsar:
                    raise RuntimeError("lsar is required to validate archive entries before running unar")
                lrc, lout, lerr = run_cmd([lsar, "-j", str(info.installer_exe)])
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
                erc, _eout, eerr = run_cmd([unar, "-force-overwrite", "-no-directory", "-output-directory", str(staging), str(info.installer_exe)])
                if erc != 0:
                    raise RuntimeError(f"unar failed ({erc}): {eerr.strip()}")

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
        return target_dir
    finally:
        if staging.exists():
            shutil.rmtree(staging, ignore_errors=True)
