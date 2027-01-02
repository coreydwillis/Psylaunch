"""Config Drivers (launcher_json with migrations, comment-preserving ini, launch_plan) and RuntimeSession."""
from __future__ import annotations

import copy
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
import json
import math
import os
import re
import shutil
import tempfile
from pathlib import Path
from typing import Any

from .adapter import GameAdapterRunner, LaunchPlan
from .installer import has_file_markers
from .manifest import ChoiceOption, ControlSpec, ManifestError, ResolvedManifest, evaluate_predicate, resolve_safe_path, ui_text


def format_number(value: float) -> str:
    """Format a JSON/INI number identically across Python, Swift, and C#."""
    num = 0.0 if value == 0.0 else float(value)
    if math.isfinite(num) and num.is_integer() and abs(num) < 1e15:
        return str(int(num))
    return f"{num:.15g}"


def _is_safe_bundle_exe_name(name: str) -> bool:
    if not name or name in (".", ".."):
        return False
    if "/" in name or "\\" in name or ".." in name:
        return False
    return not any(ord(ch) < 0x20 or ord(ch) == 0x7F for ch in name)


def resolve_macos_bundle_executable(bundle_path: Path | str) -> Path | None:
    """Resolve Contents/MacOS/<CFBundleExecutable> inside a macOS .app bundle."""
    import plistlib

    p = Path(bundle_path)
    if p.suffix.lower() != ".app" or not p.is_dir():
        return None
    macos_dir = p / "Contents" / "MacOS"
    if not macos_dir.is_dir():
        return None
    plist_path = p / "Contents" / "Info.plist"
    if plist_path.is_file():
        try:
            with plist_path.open("rb") as fh:
                info = plistlib.load(fh)
        except Exception:
            return None
        if not isinstance(info, dict):
            return None
        exe_name = str(info.get("CFBundleExecutable") or "").strip()
        if exe_name:
            if not _is_safe_bundle_exe_name(exe_name):
                return None
            cand = macos_dir / exe_name
            return cand if cand.is_file() else None
    stem = p.stem
    if _is_safe_bundle_exe_name(stem):
        stem_cand = macos_dir / stem
        if stem_cand.is_file():
            return stem_cand
    try:
        files = [c for c in macos_dir.iterdir() if c.is_file()]
        if len(files) == 1:
            return files[0]
    except OSError:
        pass
    return None


def resolve_launch_executable(executable: str, cwd: str) -> str:
    """Resolve a relative or bare launch executable (or macOS .app bundle) against cwd and PATH."""
    if not executable:
        return ""
    p = Path(executable)
    if p.is_absolute() or os.sep in executable or (os.altsep and os.altsep in executable):
        resolved = p if p.is_absolute() else (Path(cwd) / p)
        bundle_exe = resolve_macos_bundle_executable(resolved)
        return str(bundle_exe if bundle_exe is not None else resolved)
    local = Path(cwd) / executable
    local_bundle = resolve_macos_bundle_executable(local)
    if local_bundle is not None:
        return str(local_bundle)
    if local.is_file() and os.access(local, os.X_OK):
        return str(local)
    return shutil.which(executable) or executable


def in_gamescope_session(environ: dict[str, str] | None = None, platform_name: str = "linux") -> bool:
    """True when already running inside a gamescope compositor session on Linux."""
    if platform_name != "linux":
        return False
    env = environ if environ is not None else os.environ
    gs_disp = str(env.get("GAMESCOPE_WAYLAND_DISPLAY") or "").strip()
    if not gs_disp:
        return False
    return bool(str(env.get("WAYLAND_DISPLAY") or "").strip() or str(env.get("DISPLAY") or "").strip())


def gamescope_available(which_fn: Any = None, platform_name: str = "linux") -> bool:
    """True when the gamescope executable is available on Linux."""
    if platform_name != "linux":
        return False
    finder = which_fn if which_fn is not None else shutil.which
    return finder("gamescope") is not None


def wrap_gamescope_command(
    executable: str,
    args: list[str],
    env: dict[str, str],
    gamescope_cfg: dict[str, Any] | None,
    *,
    environ: dict[str, str] | None = None,
    which_fn: Any = None,
    platform_name: str = "linux",
) -> tuple[str, list[str], dict[str, str]]:
    """Wrap (executable, args, env) with Linux gamescope when enabled and not already nested."""
    out_env = dict(env)
    if not isinstance(gamescope_cfg, dict) or gamescope_cfg.get("enabled") is not True:
        return executable, list(args), out_env

    inner_raw = gamescope_cfg.get("innerEnv")
    inner_env = {str(k): str(v) for k, v in inner_raw.items()} if isinstance(inner_raw, dict) else {}

    if in_gamescope_session(environ=environ, platform_name=platform_name):
        out_env.setdefault("SDL_VIDEODRIVER", "x11")
        out_env.update(inner_env)
        return executable, list(args), out_env

    finder = which_fn if which_fn is not None else shutil.which
    gs_bin = finder("gamescope") if platform_name == "linux" else None
    if not gs_bin:
        out_env.update(inner_env)
        return executable, list(args), out_env

    gs_args: list[str] = []
    width = gamescope_cfg.get("width")
    height = gamescope_cfg.get("height")
    if isinstance(width, int) and width >= 320:
        gs_args.extend(["-w", str(width)])
    if isinstance(height, int) and height >= 240:
        gs_args.extend(["-h", str(height)])
    out_w = gamescope_cfg.get("outputWidth")
    out_h = gamescope_cfg.get("outputHeight")
    if isinstance(out_w, int) and out_w >= 320:
        gs_args.extend(["-W", str(out_w)])
    if isinstance(out_h, int) and out_h >= 240:
        gs_args.extend(["-H", str(out_h)])
    if gamescope_cfg.get("forceGrabCursor") is True:
        gs_args.append("--force-grab-cursor")
    if gamescope_cfg.get("fullscreen") is True:
        gs_args.append("-f")
    extra_args = gamescope_cfg.get("extraArgs")
    if isinstance(extra_args, list):
        gs_args.extend(str(a) for a in extra_args)
    gs_args.append("--")
    if inner_env:
        gs_args.append("env")
        for k in sorted(inner_env.keys()):
            gs_args.append(f"{k}={inner_env[k]}")
    gs_args.append(executable)
    gs_args.extend(str(a) for a in args)
    out_env.setdefault("SDL_VIDEODRIVER", "x11")
    return str(gs_bin), gs_args, out_env


def _canonical_map_key(value: Any) -> str | None:
    if isinstance(value, bool):
        return "true" if value else "false"
    if value is None:
        return "null"
    if isinstance(value, str):
        return value
    if isinstance(value, (int, float)):
        return format_number(float(value))
    return None


def split_ini_value_and_comment(after_eq: str) -> tuple[str, str]:
    """Split an INI RHS into (trimmed value, trailing inline comment suffix including leading spaces)."""
    in_quotes = False
    for idx, ch in enumerate(after_eq):
        if ch == '"' and (idx == 0 or after_eq[idx - 1] != "\\"):
            in_quotes = not in_quotes
        elif not in_quotes and idx > 0 and ch in (";", "#") and after_eq[idx - 1] in (" ", "\t"):
            ws = idx - 1
            while ws > 0 and after_eq[ws - 1] in (" ", "\t"):
                ws -= 1
            return after_eq[:ws].strip(), after_eq[ws:]
    return after_eq.strip(), ""


def _parse_schema_version(data: dict[str, Any]) -> int:
    if "schemaVersion" not in data:
        return 1
    raw = data["schemaVersion"]
    if isinstance(raw, bool) or not isinstance(raw, int) or raw < 1:
        raise ManifestError(f"Settings store schemaVersion must be an integer >= 1, got {raw!r}")
    return raw


def _atomic_write_text(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=f".{path.name}.", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8", newline="") as handle:
            handle.write(text)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(tmp_name, path)
    except Exception:
        try:
            os.unlink(tmp_name)
        except OSError:
            pass
        raise


def apply_migrations(
    data: dict[str, Any],
    target_version: int,
    migrations: list[dict[str, Any]],
) -> dict[str, Any]:
    """Apply declarative migrations in order until schemaVersion reaches target_version."""
    out = copy.deepcopy(data)
    cur = _parse_schema_version(out)
    if cur > target_version:
        raise ManifestError(
            f"Settings store schemaVersion {cur} is newer than supported version {target_version}"
        )
    by_src: dict[int, dict[str, Any]] = {}
    for mig in migrations:
        if isinstance(mig, dict) and isinstance(mig.get("fromVersion"), int) and not isinstance(mig.get("fromVersion"), bool):
            by_src[mig["fromVersion"]] = mig
    seen: set[int] = set()
    while cur < target_version and cur in by_src and cur not in seen:
        seen.add(cur)
        mig = by_src[cur]
        for op in mig.get("operations") or []:
            kind = op.get("op")
            if kind == "renameKey":
                src_k, dst_k = op["from"], op["to"]
                if src_k in out:
                    out[dst_k] = out.pop(src_k)
            elif kind == "setDefault":
                out.setdefault(op["key"], copy.deepcopy(op["value"]))
            elif kind == "deleteKey":
                out.pop(op["key"], None)
            elif kind == "mapValues":
                key = op["key"]
                mapping = op.get("mapping") or {}
                if key in out:
                    lookup = _canonical_map_key(out[key])
                    if lookup is not None and lookup in mapping:
                        out[key] = copy.deepcopy(mapping[lookup])
        cur = int(mig["toVersion"])
    if cur != target_version:
        raise ManifestError(
            f"Incomplete migration from schemaVersion {cur} to {target_version}"
        )
    out["schemaVersion"] = target_version
    return out


class JsonStoreDriver:
    """Schema-versioned JSON settings store with atomic saves and ephemeral exclusion."""

    def __init__(
        self,
        path: Path,
        target_version: int = 1,
        migrations: list[dict[str, Any]] | None = None,
        *,
        recover_corrupt: bool = False,
    ) -> None:
        self.path = path
        self.target_version = target_version
        self.migrations = list(migrations or [])
        self.recover_corrupt = recover_corrupt
        self.recovered_from_corruption: bool = False
        self.corrupt_backup_path: Path | None = None
        self.data: dict[str, Any] = {"schemaVersion": target_version}
        self._ephemeral: dict[str, Any] = {}
        self.load()

    def _backup_and_recover(self) -> None:
        stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        backup = self.path.with_name(f"{self.path.name}.corrupt-{stamp}.bak")
        idx = 1
        while backup.exists():
            backup = self.path.with_name(f"{self.path.name}.corrupt-{stamp}-{idx}.bak")
            idx += 1
        try:
            self.path.rename(backup)
        except OSError:
            shutil.copy2(self.path, backup)
        self.data = {"schemaVersion": self.target_version}
        self.recovered_from_corruption = True
        self.corrupt_backup_path = backup
        self.save()

    def load(self) -> None:
        if not self.path.is_file():
            self.data = {"schemaVersion": self.target_version}
            return
        raw_bytes = self.path.read_bytes()
        try:
            raw = json.loads(raw_bytes.decode("utf-8"))
        except (UnicodeError, json.JSONDecodeError) as exc:
            if self.recover_corrupt:
                self._backup_and_recover()
                return
            raise ManifestError(f"{self.path}: failed to load settings store ({exc})") from exc
        if not isinstance(raw, dict):
            if self.recover_corrupt:
                self._backup_and_recover()
                return
            raise ManifestError(f"{self.path}: settings store root must be a JSON object")
        try:
            orig_version = _parse_schema_version(raw)
        except ManifestError:
            if self.recover_corrupt:
                self._backup_and_recover()
                return
            raise
        migrated = apply_migrations(raw, self.target_version, self.migrations)
        self.data = migrated
        if orig_version < self.target_version:
            self.save()

    def get(self, key: str, default: Any = None) -> Any:
        if key in self._ephemeral:
            return copy.deepcopy(self._ephemeral[key])
        if key in self.data:
            return copy.deepcopy(self.data[key])
        return copy.deepcopy(default)

    def set(self, key: str, value: Any, *, ephemeral: bool = False) -> None:
        if ephemeral:
            self._ephemeral[key] = copy.deepcopy(value)
            self.data.pop(key, None)
        else:
            self._ephemeral.pop(key, None)
            self.data[key] = copy.deepcopy(value)

    def save(self) -> None:
        payload = {"schemaVersion": self.target_version}
        for key, value in self.data.items():
            if key == "schemaVersion":
                continue
            payload[key] = value
        _atomic_write_text(self.path, json.dumps(payload, indent=2) + "\n")


class IniDriver:
    """Comment-, blank-line-, and line-ending-preserving INI file editor with mtime tracking."""

    def __init__(self, path: Path) -> None:
        self.path = path
        self.lines: list[str] = []
        self.newline = "\n"
        self.trailing_newline = True
        self._mtime_ns: int | None = None
        self.load()

    def load(self) -> None:
        if not self.path.is_file():
            self.lines = []
            self.newline = "\n"
            self.trailing_newline = True
            self._mtime_ns = None
            return
        self._mtime_ns = self.path.stat().st_mtime_ns
        raw = self.path.read_bytes().decode("utf-8-sig", errors="replace")
        self.newline = "\r\n" if "\r\n" in raw else "\n"
        normalized = raw.replace("\r\n", "\n")
        self.trailing_newline = normalized.endswith("\n")
        if self.trailing_newline:
            normalized = normalized[:-1]
        self.lines = normalized.split("\n") if normalized or raw else []

    def reload_if_modified(self) -> bool:
        if not self.path.is_file():
            if self._mtime_ns is not None:
                self.load()
                return True
            return False
        current = self.path.stat().st_mtime_ns
        if self._mtime_ns != current:
            self.load()
            return True
        return False

    def _find_line(self, section: str, key: str) -> tuple[int, int, bool]:
        in_section = not section
        section_found = not section
        section_end = len(self.lines)
        for idx, line in enumerate(self.lines):
            stripped = line.strip()
            if stripped.startswith("[") and stripped.endswith("]"):
                if in_section:
                    section_end = idx
                    return -1, section_end, True
                name = stripped[1:-1].strip()
                in_section = name.casefold() == section.casefold()
                if in_section:
                    section_found = True
                continue
            if not in_section or not stripped or stripped[0] in (";", "#"):
                continue
            eq = line.find("=")
            if eq <= 0:
                continue
            if line[:eq].strip().casefold() == key.casefold():
                return idx, section_end, True
        return -1, section_end, section_found

    def get_raw(self, section: str, key: str, default: str | None = None) -> str | None:
        idx, _, _ = self._find_line(section, key)
        if idx < 0:
            return default
        eq = self.lines[idx].find("=")
        if eq < 0:
            return default
        value, _ = split_ini_value_and_comment(self.lines[idx][eq + 1 :])
        return value

    def set_raw(self, section: str, key: str, value: str) -> None:
        idx, section_end, section_found = self._find_line(section, key)
        entry = f"{key}={value}"
        if idx >= 0:
            eq = self.lines[idx].find("=")
            comment = split_ini_value_and_comment(self.lines[idx][eq + 1 :])[1] if eq >= 0 else ""
            self.lines[idx] = f"{entry}{comment}"
            return
        if not section_found and section:
            if self.lines and self.lines[-1].strip():
                self.lines.append("")
            self.lines.append(f"[{section}]")
            self.lines.append(entry)
            return
        insert_at = section_end
        while insert_at > 0 and not self.lines[insert_at - 1].strip():
            insert_at -= 1
        self.lines.insert(insert_at, entry)

    def get_typed(
        self,
        section: str,
        key: str,
        fmt: str = "string",
        scale: float = 1.0,
        default: Any = None,
        *,
        invert: bool = False,
    ) -> Any:
        raw = self.get_raw(section, key)
        if raw is None:
            return default
        if fmt in ("bool_01", "bool_true_false"):
            low = raw.casefold()
            if low in ("1", "true", "yes"):
                return (not True) if invert else True
            if low in ("0", "false", "no"):
                return (not False) if invert else False
            return default
        if fmt == "int":
            try:
                return int(float(raw))
            except ValueError:
                return default
        if fmt == "float":
            try:
                return float(raw)
            except ValueError:
                return default
        if fmt in ("scaled_int", "scaled_float"):
            try:
                return float(raw) / scale
            except (ValueError, ZeroDivisionError):
                return default
        return raw

    def set_typed(
        self,
        section: str,
        key: str,
        value: Any,
        fmt: str = "string",
        scale: float = 1.0,
        *,
        invert: bool = False,
    ) -> None:
        self.set_raw(section, key, format_ini_value(value, fmt, scale, invert=invert))

    def render(self) -> str:
        text = self.newline.join(self.lines)
        if self.trailing_newline and (self.lines or text):
            text += self.newline
        return text

    def save(self) -> None:
        _atomic_write_text(self.path, self.render())
        if self.path.is_file():
            self._mtime_ns = self.path.stat().st_mtime_ns


def format_ini_value(value: Any, fmt: str = "string", scale: float = 1.0, *, invert: bool = False) -> str:
    """Format a typed setting value for INI persistence."""
    if fmt == "bool_01":
        b = bool(value)
        if invert:
            b = not b
        return "1" if b else "0"
    if fmt == "bool_true_false":
        b = bool(value)
        if invert:
            b = not b
        return "true" if b else "false"
    if fmt == "int":
        return str(int(value))
    if fmt == "float":
        return format_number(float(value))
    if fmt == "scaled_int":
        return str(round(float(value) * scale))
    if fmt == "scaled_float":
        return format_number(float(value) * scale)
    return "" if value is None else str(value)


def default_update_channel(product_version: str) -> str:
    lowered = str(product_version or "").strip().lower()
    if any(tag in lowered for tag in ("-alpha", "-beta", "-rc")):
        return "prerelease"
    return "stable"


class LauncherState:
    """Launcher-owned state stored in launcher-state.json, separate from consumer settingsSchema."""

    MAX_KNOWN_INSTALLS = 16

    def __init__(self, data_dir: Path, default_update_channel: str = "stable") -> None:
        self.path = data_dir.resolve() / "launcher-state.json"
        self.game_dir: str = ""
        self.appearance: str = "system"
        self.language: str = "auto"
        self.update_channel: str = default_update_channel if default_update_channel in ("stable", "prerelease") else "stable"
        self.check_updates_on_start: bool = True
        self.last_update_check_utc: str = ""
        self.dismissed_update_tag: str = ""
        self.update_etag: str = ""
        self.update_rate_limit_reset_utc: str = ""
        self.known_installs: list[dict[str, str]] = []
        self.preferred_runtime: str = ""
        self.legacy_config_imported: bool = False
        self.load()

    def load(self) -> None:
        if not self.path.is_file():
            return
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError):
            return
        if not isinstance(raw, dict):
            return
        gd = raw.get("gameDir")
        if isinstance(gd, str):
            self.game_dir = gd
        app = raw.get("appearance")
        if isinstance(app, str) and app in ("system", "light", "dark"):
            self.appearance = app
        lang = raw.get("language")
        if isinstance(lang, str) and lang.strip():
            self.language = lang.strip()
        ch = raw.get("updateChannel")
        if isinstance(ch, str) and ch in ("stable", "prerelease"):
            self.update_channel = ch
        cu = raw.get("checkUpdatesOnStart")
        if isinstance(cu, bool):
            self.check_updates_on_start = cu
        lu = raw.get("lastUpdateCheckUtc")
        if isinstance(lu, str):
            self.last_update_check_utc = lu
        du = raw.get("dismissedUpdateTag")
        if isinstance(du, str):
            self.dismissed_update_tag = du.strip()
        ue = raw.get("updateEtag")
        if isinstance(ue, str):
            self.update_etag = ue.strip()
        ur = raw.get("updateRateLimitResetUtc")
        if isinstance(ur, str):
            self.update_rate_limit_reset_utc = ur.strip()
        ki = raw.get("knownInstalls")
        if isinstance(ki, list):
            parsed: list[dict[str, str]] = []
            seen: set[str] = set()
            for item in ki:
                if not isinstance(item, dict):
                    continue
                ip = str(item.get("path") or "").strip()
                if not ip or ip in seen:
                    continue
                seen.add(ip)
                parsed.append({
                    "path": ip,
                    "source": str(item.get("source") or "native"),
                    "label": str(item.get("label") or ""),
                })
                if len(parsed) >= self.MAX_KNOWN_INSTALLS:
                    break
            self.known_installs = parsed
        pr = raw.get("preferredRuntime")
        if isinstance(pr, str):
            self.preferred_runtime = pr.strip()
        lci = raw.get("legacyConfigImported")
        if isinstance(lci, bool):
            self.legacy_config_imported = lci

    def save(self) -> None:
        self.path.parent.mkdir(parents=True, exist_ok=True)
        payload = {
            "schemaVersion": 1,
            "gameDir": self.game_dir,
            "appearance": self.appearance,
            "language": self.language,
            "updateChannel": self.update_channel,
            "checkUpdatesOnStart": self.check_updates_on_start,
            "lastUpdateCheckUtc": self.last_update_check_utc,
            "dismissedUpdateTag": self.dismissed_update_tag,
            "updateEtag": self.update_etag,
            "updateRateLimitResetUtc": self.update_rate_limit_reset_utc,
            "knownInstalls": list(self.known_installs),
            "preferredRuntime": self.preferred_runtime,
            "legacyConfigImported": self.legacy_config_imported,
        }
        tmp = self.path.with_name(self.path.name + ".tmp")
        tmp.write_text(json.dumps(payload, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        os.replace(tmp, self.path)

    def add_known_install(self, path: str, source: str = "native", label: str = "", *, save: bool = True) -> None:
        cleaned = str(path or "").strip()
        if not cleaned:
            return
        src_val = str(source or "native")
        lbl_val = str(label or "")
        for existing in self.known_installs:
            if existing.get("path") == cleaned:
                ex_src = str(existing.get("source") or "")
                ex_lbl = str(existing.get("label") or "")
                if src_val in ("", "native") and ex_src and ex_src != "native":
                    src_val = ex_src
                if not lbl_val and ex_lbl:
                    lbl_val = ex_lbl
                break
        self.known_installs = [x for x in self.known_installs if x.get("path") != cleaned]
        self.known_installs.insert(0, {"path": cleaned, "source": src_val, "label": lbl_val})
        if len(self.known_installs) > self.MAX_KNOWN_INSTALLS:
            self.known_installs = self.known_installs[: self.MAX_KNOWN_INSTALLS]
        if save:
            self.save()

    def remove_known_install(self, path: str, *, save: bool = True) -> None:
        cleaned = str(path or "").strip()
        before = len(self.known_installs)
        self.known_installs = [x for x in self.known_installs if x.get("path") != cleaned]
        if save and len(self.known_installs) != before:
            self.save()

    def set_preferred_runtime(self, runtime_id: str, *, save: bool = True) -> None:
        self.preferred_runtime = str(runtime_id or "").strip()
        if save:
            self.save()

    def set_legacy_config_imported(self, imported: bool, *, save: bool = True) -> None:
        self.legacy_config_imported = bool(imported)
        if save:
            self.save()

    def set_game_dir(self, game_dir: str, *, save: bool = True) -> None:
        self.game_dir = game_dir
        if game_dir and Path(game_dir).is_dir():
            self.add_known_install(game_dir, source="native", label="", save=False)
        if save:
            self.save()

    def set_appearance(self, appearance: str, *, save: bool = True) -> None:
        self.appearance = appearance if appearance in ("system", "light", "dark") else "system"
        if save:
            self.save()

    def set_language(self, language: str, *, save: bool = True) -> None:
        cleaned = (language or "").strip()
        self.language = cleaned if re.fullmatch(r"[A-Za-z0-9_-]{1,16}", cleaned) else "auto"
        if save:
            self.save()

    def set_update_channel(self, channel: str, *, save: bool = True) -> None:
        self.update_channel = channel if channel in ("stable", "prerelease") else "stable"
        if save:
            self.save()

    def set_check_updates_on_start(self, enabled: bool, *, save: bool = True) -> None:
        self.check_updates_on_start = bool(enabled)
        if save:
            self.save()

    def set_last_update_check_utc(self, iso_utc: str | None = None, *, save: bool = True) -> None:
        if iso_utc is None:
            iso_utc = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        self.last_update_check_utc = iso_utc
        if save:
            self.save()

    def set_dismissed_update_tag(self, tag: str, *, save: bool = True) -> None:
        self.dismissed_update_tag = str(tag or "").strip()[:64]
        if save:
            self.save()

    def set_update_etag(self, etag: str, *, save: bool = True) -> None:
        self.update_etag = str(etag or "").strip()[:256]
        if save:
            self.save()

    def set_update_rate_limit_reset_utc(self, iso_utc: str, *, save: bool = True) -> None:
        self.update_rate_limit_reset_utc = str(iso_utc or "").strip()[:64]
        if save:
            self.save()

    def is_update_rate_limited(self, now_utc: datetime | None = None) -> bool:
        if not self.update_rate_limit_reset_utc:
            return False
        try:
            raw = self.update_rate_limit_reset_utc.replace("Z", "+00:00")
            reset_dt = datetime.fromisoformat(raw)
            if reset_dt.tzinfo is None:
                reset_dt = reset_dt.replace(tzinfo=timezone.utc)
            now = now_utc or datetime.now(timezone.utc)
            return reset_dt > now
        except ValueError:
            return False

    def should_auto_check_updates(self, now_utc: datetime | None = None) -> bool:
        if not self.check_updates_on_start:
            return False
        if not self.last_update_check_utc:
            return True
        try:
            raw = self.last_update_check_utc.replace("Z", "+00:00")
            prev = datetime.fromisoformat(raw)
            if prev.tzinfo is None:
                prev = prev.replace(tzinfo=timezone.utc)
            now = now_utc or datetime.now(timezone.utc)
            return (now - prev) >= timedelta(hours=24)
        except ValueError:
            return True


@dataclass(frozen=True)
class MonitorInfo:
    width: int
    height: int
    scale_factor: float = 1.0
    is_primary: bool = False
    modes: tuple[tuple[int, int], ...] = ()


STANDARD_DISPLAY_MODES: tuple[tuple[int, int], ...] = (
    (1280, 720),
    (1280, 800),
    (1366, 768),
    (1600, 900),
    (1920, 1080),
    (1920, 1200),
    (2560, 1080),
    (2560, 1440),
    (2560, 1600),
    (3440, 1440),
    (3840, 2160),
)


def detect_steam_deck() -> bool:
    if os.environ.get("SteamDeck") == "1" or os.environ.get("STEAM_DECK") == "1":
        return True
    try:
        vendor = Path("/sys/class/dmi/id/board_vendor").read_text(encoding="utf-8", errors="ignore").strip().lower()
        board = Path("/sys/class/dmi/id/board_name").read_text(encoding="utf-8", errors="ignore").strip().lower()
        return vendor == "valve" and board in ("jupiter", "galileo")
    except OSError:
        return False


def detect_gamescope_size() -> tuple[int, int] | None:
    try:
        w = int(os.environ.get("GAMESCOPE_WIDTH") or "0")
        h = int(os.environ.get("GAMESCOPE_HEIGHT") or "0")
    except ValueError:
        return None
    if w >= 640 and h >= 480:
        return (w, h)
    return None


def detect_linux_monitors() -> list[MonitorInfo]:
    monitors: list[MonitorInfo] = []
    try:
        from gi.repository import Gdk

        disp = Gdk.Display.get_default()
        if disp is not None:
            primary = disp.get_primary_monitor() if hasattr(disp, "get_primary_monitor") else None
            mons = disp.get_monitors()
            for i in range(mons.get_n_items()):
                m = mons.get_item(i)
                if m is None:
                    continue
                geom = m.get_geometry()
                scale = float(m.get_scale_factor() or 1.0)
                is_prim = (m == primary) if primary is not None else (i == 0)
                monitors.append(
                    MonitorInfo(
                        width=int(geom.width),
                        height=int(geom.height),
                        scale_factor=scale,
                        is_primary=is_prim,
                    )
                )
    except Exception:
        pass
    return monitors


def build_display_mode_choices(
    monitors: list[MonitorInfo],
    *,
    saved_value: Any = None,
    ui_strings: dict[str, str] | None = None,
    environment: str = "native",
    gamescope_size: tuple[int, int] | None = None,
    is_steam_deck: bool = False,
    auto_label: str = "Automatic",
) -> tuple[ChoiceOption, ...]:
    selected = next((m for m in monitors if m.is_primary), monitors[0] if monitors else None)
    raw_modes: set[tuple[int, int]] = set()
    if selected is not None:
        if selected.modes:
            for w, h in selected.modes:
                if w >= 640 and h >= 480:
                    raw_modes.add((int(w), int(h)))
        elif selected.width > 0 and selected.height > 0:
            phys_w = int(round(selected.width * selected.scale_factor))
            phys_h = int(round(selected.height * selected.scale_factor))
            if phys_w >= 640 and phys_h >= 480:
                raw_modes.add((phys_w, phys_h))
                for mw, mh in STANDARD_DISPLAY_MODES:
                    if mw <= phys_w and mh <= phys_h:
                        raw_modes.add((mw, mh))
    if environment == "steam_deck" or is_steam_deck:
        raw_modes.add((1280, 800))
    if gamescope_size is not None and gamescope_size[0] >= 640 and gamescope_size[1] >= 480:
        raw_modes.add((int(gamescope_size[0]), int(gamescope_size[1])))

    sorted_modes = sorted(raw_modes, key=lambda m: (m[0] * m[1], m[0], m[1]), reverse=True)
    choices: list[ChoiceOption] = [ChoiceOption(value="auto", label=auto_label)]
    seen: set[str] = {"auto"}
    for w, h in sorted_modes:
        val = f"{w}x{h}"
        if val not in seen:
            seen.add(val)
            choices.append(ChoiceOption(value=val, label=f"{w} x {h}"))

    if isinstance(saved_value, str) and saved_value and saved_value not in seen and saved_value != "custom":
        pretty = saved_value.replace("x", " x ")
        if ui_strings and "ui.display.unavailable_suffix" in ui_strings:
            label = ui_text(ui_strings, "ui.display.unavailable_suffix", label=pretty)
        else:
            label = f"{pretty} (unavailable on this display)"
        choices.append(ChoiceOption(value=saved_value, label=label))
    return tuple(choices)


class RegistryConfigDriver:
    """Typed registry-setting store backed by a JSON file (non-Windows / hermetic tests)."""

    def __init__(self, path: Path) -> None:
        self.path = path
        self.values: dict[str, Any] = {}
        self.load()

    @staticmethod
    def canonical_key(hive: str, view: str, key: str, value_name: str) -> str:
        h = (hive or "HKCU").strip().upper()
        v = (view or "default").strip().lower()
        k = (key or "").replace("/", "\\").strip("\\")
        vn = (value_name or "").strip()
        return f"{h}\\{v}\\{k}\\{vn}"

    def load(self) -> None:
        if not self.path.is_file():
            self.values = {}
            return
        try:
            raw = json.loads(self.path.read_text(encoding="utf-8"))
        except (OSError, UnicodeError, json.JSONDecodeError):
            self.values = {}
            return
        self.values = {str(k): v for k, v in raw.items()} if isinstance(raw, dict) else {}

    def save(self) -> None:
        _atomic_write_text(self.path, json.dumps(self.values, indent=2, sort_keys=True) + "\n")

    def _find_key(self, canon: str) -> str | None:
        if canon in self.values:
            return canon
        low = canon.lower()
        for existing in self.values:
            if existing.lower() == low:
                return existing
        return None

    def get_typed(
        self,
        hive: str,
        view: str,
        key: str,
        value_name: str,
        value_type: str = "string",
        default: Any = None,
    ) -> Any:
        canon = self.canonical_key(hive, view, key, value_name)
        found = self._find_key(canon)
        if found is None:
            return copy.deepcopy(default)
        raw = self.values[found]
        if value_type == "bool_dword":
            if isinstance(raw, bool):
                return raw
            if isinstance(raw, (int, float)):
                return int(raw) != 0
            if isinstance(raw, str):
                return raw.strip().lower() in ("1", "true", "yes")
            return copy.deepcopy(default)
        if value_type == "dword":
            try:
                return int(raw)
            except (TypeError, ValueError):
                return copy.deepcopy(default)
        return "" if raw is None else str(raw)

    def set_typed(
        self,
        hive: str,
        view: str,
        key: str,
        value_name: str,
        value: Any,
        value_type: str = "string",
    ) -> None:
        if (hive or "HKCU").strip().upper() == "HKLM":
            raise PermissionError("Writing to HKLM registry keys is not supported without elevation")
        canon = self.canonical_key(hive, view, key, value_name)
        existing = self._find_key(canon)
        if existing is not None and existing != canon:
            self.values.pop(existing, None)
        if value_type == "bool_dword":
            self.values[canon] = 1 if bool(value) else 0
        elif value_type == "dword":
            self.values[canon] = int(value or 0)
        else:
            self.values[canon] = "" if value is None else str(value)


class RuntimeSession:
    """Coordinates manifest defaults, Config Drivers, predicates, and launch plan assembly."""

    def __init__(
        self,
        manifest: ResolvedManifest,
        data_dir: Path,
        game_dir: Path,
        adapter_runner: GameAdapterRunner | None = None,
        *,
        use_system_dynamic_choices: bool = False,
        user_dirs: dict[str, Path] | None = None,
        registry_store_path: Path | None = None,
    ) -> None:
        self.manifest = manifest
        self.data_dir = data_dir.resolve()
        self.game_dir = game_dir.resolve()
        self.adapter_runner = adapter_runner
        self.use_system_dynamic_choices = use_system_dynamic_choices
        self._user_dirs: dict[str, Path] = {k: Path(v).resolve() for k, v in (user_dirs or {}).items()}
        self._system_monitors: list[MonitorInfo] | None = None
        self._adapter_prompt_packs: list[ChoiceOption] | None = None
        self.launcher_state = LauncherState(
            self.data_dir,
            default_update_channel=default_update_channel(manifest.product_version),
        )
        schema = manifest.settings_schema
        store_rel = str(schema.get("storeFile") or "settings.json")
        store_path = resolve_safe_path(self.data_dir, store_rel, "settingsSchema.storeFile")
        self.json_store = JsonStoreDriver(
            store_path,
            target_version=int(schema.get("version") or 1),
            migrations=list(schema.get("migrations") or []),
            recover_corrupt=True,
        )
        reg_path = registry_store_path.resolve() if registry_store_path is not None else (self.data_dir / "registry-store.json")
        self.registry_store = RegistryConfigDriver(reg_path)
        self._ini_drivers: dict[Path, IniDriver] = {}
        self._memory: dict[str, Any] = {}
        self._detected_controller_connected = False
        self._detected_controller_style = "none"
        self._detected_controller_name = ""
        self.legacy_config_imported_this_session: bool = False
        self.legacy_import_message: str = ""
        self.reload_adapter_managed_settings()
        self.import_legacy_config_if_needed()

    def resolve_base_dir(self, base: str) -> Path:
        key = (base or "game_dir").strip()
        if key == "data_dir":
            return self.data_dir
        if key == "game_dir":
            return self.game_dir
        if key in self._user_dirs:
            return self._user_dirs[key]
        home = Path.home()
        if key == "documents":
            return home / "Documents"
        if key == "appdata_roaming" or key == "user_config":
            xdg = os.environ.get("XDG_CONFIG_HOME", "").strip()
            return Path(xdg) if xdg else (home / ".config")
        if key == "appdata_local" or key == "saved_games":
            xdg = os.environ.get("XDG_DATA_HOME", "").strip()
            return Path(xdg) if xdg else (home / ".local" / "share")
        raise ManifestError(f"Unknown config base directory: {base!r}")

    def list_snapshots(self) -> list[Any]:
        from .snapshots import list_snapshots
        return list_snapshots(self.data_dir)

    def create_snapshot(self, label: str = "") -> Any:
        from .snapshots import create_snapshot
        return create_snapshot(self.manifest, self.data_dir, self.resolve_base_dir, label=label)

    def restore_snapshot(self, snapshot_id: str) -> Any:
        from .snapshots import restore_snapshot
        info = restore_snapshot(self.data_dir, snapshot_id, self.resolve_base_dir)
        self.reload_all_stores()
        return info

    def delete_snapshot(self, snapshot_id: str) -> bool:
        from .snapshots import delete_snapshot
        return delete_snapshot(self.data_dir, snapshot_id)

    def import_legacy_config_if_needed(self) -> bool:
        if self.launcher_state.legacy_config_imported or self.adapter_runner is None:
            return False
        game_ready, _ = has_file_markers(self.game_dir, self.manifest)
        res = self.adapter_runner.invoke_optional(
            "import_legacy_config",
            game_dir=str(self.game_dir) if game_ready else None,
            data_dir=str(self.data_dir),
            settings=self.all_settings_snapshot(include_secrets=False),
            payload={"gameReady": game_ready},
        )
        if res is None or not res.ok or not isinstance(res.result, dict):
            return False
        if res.result.get("deferUntilGameDir") is True and not game_ready:
            return False
        imported_settings = res.result.get("settings")
        touched_json = False
        touched_reg = False
        had_setting_error = False
        touched_ini: set[Path] = set()
        if isinstance(imported_settings, dict):
            for key, val in imported_settings.items():
                ctrl = self.manifest.controls_by_id.get(str(key))
                if ctrl is not None:
                    if ctrl.type == "secret":
                        continue
                    bind = ctrl.bind
                    if bind is None:
                        if ctrl.id == "appearance":
                            self.launcher_state.set_appearance(str(val or "system"), save=False)
                        elif ctrl.id == "language":
                            self.launcher_state.set_language(str(val or "auto"), save=False)
                        elif ctrl.id == "update_channel":
                            self.launcher_state.set_update_channel(str(val or "stable"), save=False)
                        elif ctrl.id == "check_updates_on_start":
                            self.launcher_state.set_check_updates_on_start(bool(val), save=False)
                        else:
                            self._memory[ctrl.id] = copy.deepcopy(val)
                        continue
                    drv = bind.get("driver")
                    if drv == "launcher_json" and not bind.get("ephemeral"):
                        self.json_store.set(str(bind["key"]), val, ephemeral=False)
                        touched_json = True
                    elif drv == "adapter" and str(bind.get("storage") or "memory") == "launcher_json":
                        self.json_store.set(str(bind.get("settingKey") or ctrl.id), val, ephemeral=False)
                        touched_json = True
                    elif drv == "launch_plan" and not bind.get("ephemeral"):
                        self.json_store.set(f"launch_plan.{ctrl.id}", val, ephemeral=False)
                        touched_json = True
                    elif drv == "ini":
                        try:
                            ini = self._ini_for(str(bind["file"]), base=str(bind.get("base") or "game_dir"))
                            ini.set_typed(
                                str(bind["section"]),
                                str(bind["key"]),
                                val,
                                fmt=str(bind.get("format") or "string"),
                                scale=float(bind.get("scale") or 1.0),
                                invert=bool(bind.get("invert", False)),
                            )
                            touched_ini.add(ini.path)
                        except (OSError, ValueError, ManifestError):
                            had_setting_error = True
                    elif drv == "registry":
                        try:
                            self.registry_store.set_typed(
                                str(bind.get("hive") or "HKCU"),
                                str(bind.get("view") or "default"),
                                str(bind["key"]),
                                str(bind["value"]),
                                val,
                                value_type=str(bind.get("valueType") or "string"),
                            )
                            touched_reg = True
                        except (PermissionError, ValueError, ManifestError):
                            had_setting_error = True
                    else:
                        self._memory[ctrl.id] = copy.deepcopy(val)
                elif isinstance(key, str) and re.match(r"^[a-z][a-zA-Z0-9_.]*$", key):
                    self.json_store.set(key, val, ephemeral=False)
                    touched_json = True
        if touched_json:
            try:
                self.json_store.save()
            except (OSError, ManifestError):
                had_setting_error = True
        if touched_reg:
            try:
                self.registry_store.save()
            except (OSError, ManifestError):
                had_setting_error = True
        for path in touched_ini:
            try:
                self._ini_drivers[path].save()
            except (OSError, ManifestError):
                had_setting_error = True
        raw_gd = res.result.get("gameDir")
        if isinstance(raw_gd, str) and raw_gd.strip() and not self.launcher_state.game_dir:
            gd_path = Path(raw_gd.strip())
            if gd_path.is_dir():
                self.game_dir = gd_path.resolve()
                self._ini_drivers.clear()
                self.launcher_state.set_game_dir(str(self.game_dir), save=False)
        if had_setting_error:
            return False
        try:
            self.launcher_state.set_legacy_config_imported(True, save=True)
        except OSError:
            return False
        self.legacy_config_imported_this_session = True
        msg = res.result.get("message")
        self.legacy_import_message = str(msg) if isinstance(msg, str) and msg.strip() else ""
        return True

    def set_detected_controller(self, connected: bool, style: str = "none", device_name: str = "") -> bool:
        norm_style = (style or "none").strip().lower() if connected else "none"
        norm_name = (device_name or "").strip() if connected else ""
        changed = (
            self._detected_controller_connected != bool(connected)
            or self._detected_controller_style != norm_style
            or self._detected_controller_name != norm_name
        )
        self._detected_controller_connected = bool(connected)
        self._detected_controller_style = norm_style
        self._detected_controller_name = norm_name
        return changed

    def build_controller_context(self) -> dict[str, Any]:
        return {
            "connected": bool(self._detected_controller_connected),
            "family": self._detected_controller_style,
            "deviceName": self._detected_controller_name,
            "activePromptStyle": self.active_prompt_style(),
        }

    def controller_status_text(self) -> str:
        ui = self.manifest.ui_strings
        if not self._detected_controller_connected:
            return ui_text(ui, "ui.controller.detected_none")
        style = self._detected_controller_style
        if self._detected_controller_name:
            base = self._detected_controller_name
        elif style == "nintendo":
            base = ui_text(ui, "ui.controller.detected_nintendo")
        elif style == "playstation":
            base = ui_text(ui, "ui.controller.detected_playstation")
        else:
            base = ui_text(ui, "ui.controller.detected_xbox")
        supported = self.manifest.supported_controller_types
        if style in ("xbox", "playstation", "nintendo") and style not in supported:
            return ui_text(ui, "ui.controller.detected_unsupported_suffix", status=base)
        return base

    def resolve_diagram_supported_types(self, ctrl: ControlSpec) -> tuple[str, ...]:
        if ctrl.supported_types:
            return ctrl.supported_types
        if self.manifest.supported_controller_types:
            return self.manifest.supported_controller_types
        return ("xbox", "playstation")

    def resolve_diagram_layout(self, ctrl: ControlSpec, detected_style: str | None = None) -> str:
        supported = self.resolve_diagram_supported_types(ctrl)
        if ctrl.binding_control_id:
            raw_val = self.get_value(ctrl.binding_control_id)
            sv = str(raw_val or "").strip().lower()
            if sv in supported:
                return sv
        det = (self._detected_controller_style if detected_style is None else detected_style).strip().lower()
        if det in supported:
            return det
        def_layout = self.manifest.controller_default_layout
        if def_layout in supported:
            return def_layout
        return supported[0] if supported else "xbox"

    def active_prompt_style(self, prompt_control_id: str | None = None) -> str:
        ctrl: ControlSpec | None = None
        if prompt_control_id:
            ctrl = self.manifest.controls_by_id.get(prompt_control_id)
        if ctrl is None:
            ctrl = self.manifest.controls_by_id.get("prompt_icons")
        if ctrl is not None:
            sv = str(self.get_value(ctrl.id) or "").strip().lower()
            if sv in ("xbox", "playstation", "nintendo"):
                return sv
        if self._detected_controller_style in ("xbox", "playstation", "nintendo"):
            return self._detected_controller_style
        if self.manifest.controller_default_layout in ("xbox", "playstation", "nintendo"):
            return self.manifest.controller_default_layout
        return self.manifest.supported_controller_types[0] if self.manifest.supported_controller_types else "xbox"

    def _resolve_control_display_label(self, control_id: str) -> str:
        ctrl = self.manifest.controls_by_id.get(control_id)
        if ctrl is None:
            return ""
        val = self.get_value(control_id)
        if val is None:
            return ""
        for opt in self.resolve_choices(ctrl):
            ov = opt.value
            if isinstance(ov, bool) or isinstance(val, bool):
                if type(ov) is type(val) and ov == val:
                    return opt.label
            elif isinstance(ov, (int, float)) and isinstance(val, (int, float)):
                if float(ov) == float(val):
                    return opt.label
            elif str(ov) == str(val):
                return opt.label
        if isinstance(val, bool):
            return "true" if val else "false"
        return str(val)

    def resolve_diagram_callouts(self, ctrl: ControlSpec) -> dict[str, str]:
        from .input_names import normalize_bindings_map

        out = dict(ctrl.callouts)
        by_btn: dict[str, list[str]] = {}
        if ctrl.rebind_control_id:
            rb_ctrl = self.manifest.controls_by_id.get(ctrl.rebind_control_id)
            if rb_ctrl is not None and rb_ctrl.type == "rebind_table":
                bindings = normalize_bindings_map(self.get_value(rb_ctrl.id), rb_ctrl.actions)
                for act in rb_ctrl.actions:
                    pad_input = (bindings.get(act.id) or {}).get("gamepad", "")
                    if pad_input:
                        by_btn.setdefault(pad_input, []).append(act.label)

        def _joined(btn: str) -> str:
            return " / ".join(by_btn.get(btn, ()))

        direct_slots = (
            ("L2", "GamepadL2"),
            ("L1", "GamepadL1"),
            ("View", "GamepadSelect"),
            ("R2", "GamepadR2"),
            ("R1", "GamepadR1"),
            ("Menu", "GamepadStart"),
        )
        stick_slots = (("LeftStick", "GamepadL3"), ("RightStick", "GamepadR3"))
        face_btns = ("GamepadNorth", "GamepadWest", "GamepadSouth", "GamepadEast")
        dpad_btns = ("GamepadDpadUp", "GamepadDpadDown", "GamepadDpadLeft", "GamepadDpadRight")

        if by_btn:
            for slot_key, btn in direct_slots:
                val = _joined(btn)
                if val:
                    out[slot_key] = val

            for slot_key, btn in stick_slots:
                val = _joined(btn)
                if val:
                    existing = out.get(slot_key, "").strip()
                    if existing and val not in existing:
                        out[slot_key] = f"{existing} · {val}"
                    elif not existing:
                        out[slot_key] = val

            face_parts = [_joined(b) for b in face_btns]
            face_parts = [p for p in face_parts if p]
            if face_parts:
                out["Face"] = " · ".join(face_parts)

            dpad_parts = [_joined(b) for b in dpad_btns]
            dpad_parts = [p for p in dpad_parts if p]
            if dpad_parts:
                out["Dpad"] = " / ".join(dpad_parts)

        if ctrl.slot_controls:
            slot_by_btn: dict[str, str] = {}
            for btn, ref_id in ctrl.slot_controls.items():
                label = self._resolve_control_display_label(ref_id)
                if label:
                    slot_by_btn[btn] = label

            for slot_key, btn in direct_slots:
                val = slot_by_btn.get(btn, "")
                if val:
                    out[slot_key] = val

            for slot_key, btn in stick_slots:
                val = slot_by_btn.get(btn, "")
                if val:
                    existing = out.get(slot_key, "").strip()
                    if existing and val not in existing:
                        out[slot_key] = f"{existing} · {val}"
                    elif not existing:
                        out[slot_key] = val

            if any(b in slot_by_btn for b in face_btns):
                face_parts = [slot_by_btn.get(b) or _joined(b) for b in face_btns]
                face_parts = [p for p in face_parts if p]
                if face_parts:
                    out["Face"] = " · ".join(face_parts)

            if any(b in slot_by_btn for b in dpad_btns):
                dpad_parts = [slot_by_btn.get(b) or _joined(b) for b in dpad_btns]
                dpad_parts = [p for p in dpad_parts if p]
                if dpad_parts:
                    out["Dpad"] = " / ".join(dpad_parts)

        return out

    def resolve_diagram_extra_hints(self, ctrl: ControlSpec, layout: str) -> list[str]:
        norm_layout = (layout or "").strip().lower()
        hints: list[str] = []
        for spec in ctrl.extra_hints:
            if spec.layouts and norm_layout not in spec.layouts:
                continue
            if spec.visible_when is not None and not self.is_visible(spec.visible_when):
                continue
            text = spec.template
            for var_name, ref_id in spec.vars.items():
                text = text.replace("{" + var_name + "}", self._resolve_control_display_label(ref_id))
            if text.strip():
                hints.append(text)
        return hints

    def enable_system_dynamic_choices(self, monitors: list[MonitorInfo] | None = None) -> None:
        self.use_system_dynamic_choices = True
        self._system_monitors = monitors

    def resolve_choices(self, ctrl: ControlSpec) -> tuple[ChoiceOption, ...]:
        if ctrl.dynamic_source == "display_modes" and self.use_system_dynamic_choices:
            monitors = self._system_monitors if self._system_monitors is not None else detect_linux_monitors()
            auto_label = ctrl.choices[0].label if ctrl.choices and ctrl.choices[0].value == "auto" else "Automatic"
            custom_opt = next((c for c in ctrl.choices if c.value == "custom"), None)
            saved_val = self.get_value(ctrl.id)
            built = list(
                build_display_mode_choices(
                    monitors,
                    saved_value=None if (custom_opt is not None and saved_val == "custom") else saved_val,
                    ui_strings=self.manifest.ui_strings,
                    environment=self.manifest.environment,
                    gamescope_size=detect_gamescope_size(),
                    is_steam_deck=detect_steam_deck(),
                    auto_label=auto_label,
                )
            )
            if custom_opt is not None and not any(c.value == "custom" for c in built):
                built.append(custom_opt)
            return tuple(built)
        if ctrl.dynamic_source == "launcher_languages":
            out = list(ctrl.choices)
            seen = {str(c.value) for c in out}
            for opt in self.manifest.available_locales:
                val = str(opt.value or "")
                if val and val not in seen:
                    seen.add(val)
                    out.append(opt)
            return tuple(out)
        if ctrl.dynamic_source == "controller_prompts":
            out = list(ctrl.choices)
            seen = {c.value for c in out}
            for opt in self.manifest.controller_prompts:
                val = str(opt.value or "")
                if val and val not in seen:
                    seen.add(val)
                    out.append(opt)
            controller_cap = self.manifest.capabilities.get("controller")
            if not self.manifest.controller_prompts and isinstance(controller_cap, dict) and (
                bool(controller_cap.get("enabled")) or controller_cap.get("supportedTypes")
            ):
                label_keys = {
                    "xbox": "ui.controller.layout_xbox",
                    "playstation": "ui.controller.layout_playstation",
                    "nintendo": "ui.controller.layout_nintendo",
                }
                for ct in self.manifest.supported_controller_types:
                    if ct not in seen and ct in label_keys:
                        seen.add(ct)
                        out.append(ChoiceOption(value=ct, label=ui_text(self.manifest.ui_strings, label_keys[ct])))
            if self.adapter_runner is not None and self.manifest.capabilities.get("controllerPromptsFromAdapter"):
                if self._adapter_prompt_packs is None:
                    self._adapter_prompt_packs = []
                    try:
                        res = self.adapter_runner.invoke(
                            "list_prompt_packs",
                            game_dir=str(self.game_dir),
                            data_dir=str(self.data_dir),
                            settings=self.all_settings_snapshot(include_secrets=False),
                            payload={"controller": self.build_controller_context()},
                        )
                        if res.ok and res.result:
                            for p in res.result.get("packs") or []:
                                if isinstance(p, dict) and p.get("value"):
                                    self._adapter_prompt_packs.append(
                                        ChoiceOption(value=str(p["value"]), label=str(p.get("label") or p["value"]))
                                    )
                    except Exception:
                        pass
                for opt in self._adapter_prompt_packs:
                    if opt.value not in seen:
                        seen.add(opt.value)
                        out.append(opt)
            return tuple(out)
        return ctrl.choices

    def reload_adapter_managed_settings(self) -> bool:
        if self.adapter_runner is None:
            return False
        managed: dict[str, ControlSpec] = {}
        for ctrl in self.manifest.controls_by_id.values():
            bind = ctrl.bind
            if bind and bind.get("driver") == "adapter" and str(bind.get("storage") or "memory") == "adapter_managed" and ctrl.type != "secret":
                setting_key = str(bind.get("settingKey") or ctrl.id)
                managed[setting_key] = ctrl
        if not managed:
            return False
        changed = False
        try:
            res = self.adapter_runner.invoke(
                "read_settings",
                game_dir=str(self.game_dir),
                data_dir=str(self.data_dir),
                settings={},
                payload={"settingKeys": sorted(managed.keys())},
            )
        except Exception:
            return False
        if res.ok and isinstance(res.result, dict):
            values = res.result.get("settings")
            if isinstance(values, dict):
                for key, ctrl in managed.items():
                    if key in values:
                        new_val = copy.deepcopy(values[key])
                        if self._memory.get(ctrl.id) != new_val or ctrl.id not in self._memory:
                            self._memory[ctrl.id] = new_val
                            changed = True
        return changed

    def reload_all_stores(self) -> None:
        self.json_store.load()
        self.registry_store.load()
        for drv in self._ini_drivers.values():
            drv.load()
        self.reload_adapter_managed_settings()

    def set_game_dir(self, game_dir: Path, *, persist: bool = True) -> None:
        self.game_dir = game_dir.resolve()
        self._ini_drivers.clear()
        if persist:
            self.launcher_state.set_game_dir(str(self.game_dir))
        self.reload_adapter_managed_settings()
        self.import_legacy_config_if_needed()

    def _ini_for(self, rel_file: str, base: str = "game_dir") -> IniDriver:
        root = self.resolve_base_dir(base)
        path = resolve_safe_path(root, rel_file, "bind.file")
        if path not in self._ini_drivers:
            self._ini_drivers[path] = IniDriver(path)
        return self._ini_drivers[path]

    def _external_reload_disabled_paths(self) -> set[Path]:
        disabled: set[Path] = set()
        for ctrl in self.manifest.controls_by_id.values():
            bind = ctrl.bind
            if not bind or bind.get("driver") != "ini":
                continue
            flag = bind.get("reloadOnExternalEdit")
            if isinstance(flag, bool) and not flag:
                try:
                    root = self.resolve_base_dir(str(bind.get("base") or "game_dir"))
                    disabled.add(resolve_safe_path(root, str(bind["file"]), "bind.file"))
                except (KeyError, ManifestError):
                    continue
        return disabled

    def reload_external_edits(self) -> bool:
        disabled = self._external_reload_disabled_paths()
        changed = False
        for path, driver in self._ini_drivers.items():
            if path in disabled:
                continue
            if driver.reload_if_modified():
                changed = True
        return changed

    def get_value(self, control_id: str) -> Any:
        ctrl = self.manifest.controls_by_id.get(control_id)
        if ctrl is None:
            return None
        bind = ctrl.bind
        if bind is None:
            if control_id == "appearance":
                return self.launcher_state.appearance
            if control_id == "language":
                return self.launcher_state.language
            if control_id == "update_channel":
                return self.launcher_state.update_channel
            if control_id == "check_updates_on_start":
                return self.launcher_state.check_updates_on_start
            if ctrl.type == "info_row" and control_id == "controller_status":
                return self.controller_status_text()
            return copy.deepcopy(self._memory.get(control_id, ctrl.default))
        driver = bind.get("driver")
        if driver == "adapter":
            storage = str(bind.get("storage") or "memory")
            setting_key = str(bind.get("settingKey") or control_id)
            if ctrl.type != "secret" and storage == "launcher_json":
                return self.json_store.get(setting_key, ctrl.default)
            return copy.deepcopy(self._memory.get(control_id, ctrl.default))
        if ctrl.type == "secret":
            return copy.deepcopy(self._memory.get(control_id, ctrl.default))
        if driver == "launcher_json":
            return self.json_store.get(str(bind["key"]), ctrl.default)
        if driver == "launch_plan":
            if not bind.get("ephemeral"):
                return self.json_store.get(f"launch_plan.{control_id}", ctrl.default)
            return copy.deepcopy(self._memory.get(control_id, ctrl.default))
        if driver == "ini":
            ini = self._ini_for(str(bind["file"]), base=str(bind.get("base") or "game_dir"))
            return ini.get_typed(
                str(bind["section"]),
                str(bind["key"]),
                fmt=str(bind.get("format") or "string"),
                scale=float(bind.get("scale") or 1.0),
                default=ctrl.default,
                invert=bool(bind.get("invert", False)),
            )
        if driver == "registry":
            return self.registry_store.get_typed(
                str(bind.get("hive") or "HKCU"),
                str(bind.get("view") or "default"),
                str(bind["key"]),
                str(bind["value"]),
                value_type=str(bind.get("valueType") or "string"),
                default=ctrl.default,
            )
        return copy.deepcopy(self._memory.get(control_id, ctrl.default))

    def set_value(
        self,
        control_id: str,
        value: Any,
        *,
        save: bool = True,
        adapter_runner: GameAdapterRunner | None = None,
    ) -> None:
        ctrl = self.manifest.controls_by_id.get(control_id)
        if ctrl is None:
            raise KeyError(f"Unknown control id: {control_id}")
        bind = ctrl.bind
        if bind is None:
            if ctrl.type == "secret":
                self._memory[control_id] = copy.deepcopy(value)
                return
            if control_id == "appearance":
                self.launcher_state.set_appearance(str(value or "system"), save=save)
                return
            if control_id == "language":
                self.launcher_state.set_language(str(value or "auto"), save=save)
                return
            if control_id == "update_channel":
                self.launcher_state.set_update_channel(str(value or "stable"), save=save)
                return
            if control_id == "check_updates_on_start":
                self.launcher_state.set_check_updates_on_start(bool(value), save=save)
                return
            self._memory[control_id] = copy.deepcopy(value)
            return
        driver = bind.get("driver")
        if driver == "adapter":
            storage = str(bind.get("storage") or "memory")
            setting_key = str(bind.get("settingKey") or control_id)
            use_json = ctrl.type != "secret" and storage == "launcher_json"
            if use_json:
                had_prev = setting_key in self.json_store.data
                prev_val = copy.deepcopy(self.json_store.data.get(setting_key))
                self.json_store.set(setting_key, value, ephemeral=False)
                if save:
                    self.json_store.save()
            else:
                had_prev = control_id in self._memory
                prev_val = copy.deepcopy(self._memory.get(control_id))
                self._memory[control_id] = copy.deepcopy(value)
            runner = adapter_runner if adapter_runner is not None else self.adapter_runner
            if runner is not None:
                def _rollback() -> None:
                    if use_json:
                        if had_prev:
                            self.json_store.set(setting_key, prev_val, ephemeral=False)
                        else:
                            self.json_store.data.pop(setting_key, None)
                        if save:
                            self.json_store.save()
                    else:
                        if had_prev:
                            self._memory[control_id] = prev_val
                        else:
                            self._memory.pop(control_id, None)

                try:
                    res = runner.invoke(
                        "on_setting_changed",
                        game_dir=str(self.game_dir),
                        data_dir=str(self.data_dir),
                        settings=self.all_settings_snapshot(include_secrets=False),
                        payload={
                            "settingKey": setting_key,
                            "value": value,
                            "controller": self.build_controller_context(),
                        },
                        secrets=self.collect_secret_values(),
                    )
                except Exception:
                    _rollback()
                    raise
                if not res.ok:
                    _rollback()
                    raise RuntimeError(res.error_message or "on_setting_changed failed")
                if isinstance(res.result, dict) and res.result.get("refreshSettings"):
                    self.reload_all_stores()
            return
        if ctrl.type == "secret":
            self._memory[control_id] = copy.deepcopy(value)
            return
        if driver == "launcher_json":
            self.json_store.set(str(bind["key"]), value, ephemeral=bool(bind.get("ephemeral")))
            if save and not bind.get("ephemeral"):
                self.json_store.save()
        elif driver == "launch_plan":
            eph = bool(bind.get("ephemeral"))
            if eph:
                self._memory[control_id] = copy.deepcopy(value)
            else:
                self.json_store.set(f"launch_plan.{control_id}", value, ephemeral=False)
                if save:
                    self.json_store.save()
        elif driver == "ini":
            ini = self._ini_for(str(bind["file"]), base=str(bind.get("base") or "game_dir"))
            ini.set_typed(
                str(bind["section"]),
                str(bind["key"]),
                value,
                fmt=str(bind.get("format") or "string"),
                scale=float(bind.get("scale") or 1.0),
                invert=bool(bind.get("invert", False)),
            )
            if save:
                ini.save()
        elif driver == "registry":
            self.registry_store.set_typed(
                str(bind.get("hive") or "HKCU"),
                str(bind.get("view") or "default"),
                str(bind["key"]),
                str(bind["value"]),
                value,
                value_type=str(bind.get("valueType") or "string"),
            )
            if save:
                self.registry_store.save()
        else:
            self._memory[control_id] = copy.deepcopy(value)

    def is_visible(self, pred: dict[str, Any] | None) -> bool:
        return evaluate_predicate(pred, self.get_value, self.manifest.capability_enabled)

    def is_control_enabled(self, ctrl: ControlSpec) -> bool:
        return evaluate_predicate(ctrl.enabled_when, self.get_value, self.manifest.capability_enabled)

    def _simple_mode_cap(self) -> dict[str, Any]:
        entry = self.manifest.capabilities.get("simpleMode")
        return entry if isinstance(entry, dict) else {}

    def simple_mode_supported(self) -> bool:
        return bool(self._simple_mode_cap().get("enabled"))

    def get_simple_mode(self) -> bool:
        if not self.simple_mode_supported():
            return False
        default_val = bool(self._simple_mode_cap().get("default"))
        val = self.json_store.get("ui.simpleMode", default_val)
        return bool(val) if isinstance(val, bool) else default_val

    def set_simple_mode(self, enabled: bool, save: bool = True) -> None:
        self.json_store.set("ui.simpleMode", bool(enabled))
        if save:
            self.json_store.save()

    def is_tab_hidden_by_simple_mode(self, tab_id: str) -> bool:
        if not self.get_simple_mode():
            return False
        hidden = self._simple_mode_cap().get("hiddenTabs") or []
        return tab_id in hidden

    def is_control_hidden_by_simple_mode(self, control_id: str) -> bool:
        if not self.get_simple_mode():
            return False
        hidden = self._simple_mode_cap().get("hiddenControls") or []
        return control_id in hidden

    def get_psynet_server_override(self) -> str:
        val = self.json_store.get("psynet.listingServer", "")
        return val.strip() if isinstance(val, str) else ""

    def set_psynet_server_override(self, raw: str | None, *, save: bool = True) -> bool:
        from .psynet_client import format_host_port, parse_host_port

        text = (raw or "").strip()
        if not text:
            self.json_store.set("psynet.listingServer", "")
            if save:
                self.json_store.save()
            return True
        parsed = parse_host_port(text)
        if parsed is None:
            return False
        self.json_store.set("psynet.listingServer", format_host_port(parsed[0], parsed[1]))
        if save:
            self.json_store.save()
        return True

    @staticmethod
    def effective_hosting_rule_default(rule: Any, mode_id: str) -> Any:
        md = getattr(rule, "mode_defaults", None)
        if isinstance(md, dict) and md:
            if mode_id in md:
                return md[mode_id]
            if "*" in md:
                return md["*"]
        return rule.default

    def get_hosting_mode(self) -> str:
        hosting = self.manifest.hosting
        default_mode = hosting.modes[0].id if hosting and hosting.modes else ""
        val = self.json_store.get("hosting.mode", default_mode)
        if hosting and hosting.modes:
            ids = {m.id for m in hosting.modes}
            if isinstance(val, str) and val in ids:
                return val
        return default_mode

    def set_hosting_mode(self, mode_id: str, *, save: bool = True) -> None:
        from .manifest import _json_equals

        old_mode = self.get_hosting_mode()
        new_mode = str(mode_id)
        hosting = self.manifest.hosting
        if hosting is not None and old_mode != new_mode:
            for rule in hosting.rules:
                if not getattr(rule, "mode_defaults", None):
                    continue
                old_def = self.effective_hosting_rule_default(rule, old_mode)
                new_def = self.effective_hosting_rule_default(rule, new_mode)
                rk = f"hosting.rule.{rule.key}"
                if rk not in self.json_store.data or _json_equals(self.json_store.data[rk], old_def):
                    self.json_store.set(rk, new_def, ephemeral=False)
        self.json_store.set("hosting.mode", new_mode, ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_world(self) -> str:
        hosting = self.manifest.hosting
        default_world = hosting.worlds[0].id if hosting and hosting.worlds else ""
        val = self.json_store.get("hosting.world", default_world)
        if hosting and hosting.worlds:
            ids = {w.id for w in hosting.worlds}
            if isinstance(val, str) and val in ids:
                return val
        return default_world

    def set_hosting_world(self, world_id: str, *, save: bool = True) -> None:
        self.json_store.set("hosting.world", str(world_id), ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_rule(self, rule_key: str) -> Any:
        hosting = self.manifest.hosting
        default_val: Any = None
        if hosting:
            active_mode = self.get_hosting_mode()
            for r in hosting.rules:
                if r.key == rule_key:
                    default_val = self.effective_hosting_rule_default(r, active_mode)
                    break
        return self.json_store.get(f"hosting.rule.{rule_key}", default_val)

    def set_hosting_rule(self, rule_key: str, value: Any, *, save: bool = True) -> None:
        self.json_store.set(f"hosting.rule.{rule_key}", value, ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_room_name(self) -> str:
        val = self.json_store.get("hosting.room_name", "")
        return val if isinstance(val, str) else ""

    def set_hosting_room_name(self, value: str, *, save: bool = True) -> None:
        self.json_store.set("hosting.room_name", str(value)[:64], ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_visibility(self) -> str:
        val = self.json_store.get("hosting.visibility", "anyone")
        return val if val in ("anyone", "friends", "local") else "anyone"

    def set_hosting_visibility(self, value: str, *, save: bool = True) -> None:
        v = str(value) if str(value) in ("anyone", "friends", "local") else "anyone"
        self.json_store.set("hosting.visibility", v, ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_port(self) -> int:
        hosting = self.manifest.hosting
        def_port = hosting.session_fields.default_port if hosting else 27777
        val = self.json_store.get("hosting.port", def_port)
        if isinstance(val, int) and not isinstance(val, bool) and 1 <= val <= 65535:
            return val
        return def_port

    def set_hosting_port(self, value: int | float, *, save: bool = True) -> None:
        p = max(1, min(65535, int(value)))
        self.json_store.set("hosting.port", p, ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_save_slot(self) -> str:
        val = self.json_store.get("hosting.save_slot", "")
        return val if isinstance(val, str) else ""

    def set_hosting_save_slot(self, value: str, *, save: bool = True) -> None:
        self.json_store.set("hosting.save_slot", str(value)[:32], ephemeral=False)
        if save:
            self.json_store.save()

    def get_hosting_room_code(self) -> str:
        val = self._memory.get("hosting_room_code", "")
        return val if isinstance(val, str) else ""

    def set_hosting_room_code(self, value: str) -> None:
        self._memory["hosting_room_code"] = str(value)[:32]

    def get_hosting_password(self) -> str:
        val = self._memory.get("hosting_password", "")
        return val if isinstance(val, str) else ""

    def set_hosting_password(self, value: str) -> None:
        self._memory["hosting_password"] = str(value)[:64]

    def restore_hosting_defaults(self, *, save: bool = True) -> bool:
        hosting = self.manifest.hosting
        if hosting is None:
            return False
        def_mode = hosting.modes[0].id if hosting.modes else ""
        if hosting.modes:
            self.json_store.set("hosting.mode", def_mode, ephemeral=False)
        if hosting.worlds:
            self.json_store.set("hosting.world", hosting.worlds[0].id, ephemeral=False)
        self.json_store.set("hosting.room_name", "", ephemeral=False)
        self.json_store.set("hosting.visibility", "anyone", ephemeral=False)
        self.json_store.set("hosting.port", hosting.session_fields.default_port, ephemeral=False)
        self.json_store.set("hosting.save_slot", "", ephemeral=False)
        self._memory.pop("hosting_room_code", None)
        self._memory.pop("hosting_password", None)
        for rule in hosting.rules:
            self.json_store.set(f"hosting.rule.{rule.key}", self.effective_hosting_rule_default(rule, def_mode), ephemeral=False)
        if save:
            self.json_store.save()
        return True

    def restore_tab_defaults(self, tab_id: str, *, save: bool = True) -> bool:
        tab = self.manifest.tab_by_id(tab_id)
        if tab is None or not tab.restore_defaults:
            return False
        if tab.kind in ("hosting", "multiplayer"):
            return self.restore_hosting_defaults(save=save)
        touched_json = False
        touched_reg = False
        touched_ini: set[Path] = set()
        for sec in tab.sections:
            for ctrl in sec.controls:
                if ctrl.default is None and ctrl.type not in ("text", "secret", "ordered_list", "rebind_table", "controller_diagram"):
                    continue
                if ctrl.type in ("action_row", "info_row", "subtitle_preview", "radial_wheel_preview"):
                    continue
                def_val = ctrl.default
                if ctrl.type == "rebind_table" and ctrl.actions:
                    from .input_names import default_bindings_map
                    def_val = default_bindings_map(ctrl.actions)
                bind = ctrl.bind
                if bind is None:
                    if ctrl.id == "appearance":
                        self.launcher_state.set_appearance(str(def_val or "system"), save=save)
                    elif ctrl.id == "language":
                        self.launcher_state.set_language(str(def_val or "auto"), save=save)
                    elif ctrl.id == "update_channel":
                        fallback_channel = default_update_channel(self.manifest.product_version)
                        target_channel = str(def_val) if def_val in ("stable", "prerelease") else fallback_channel
                        if def_val == "stable" and fallback_channel == "prerelease":
                            target_channel = fallback_channel
                        self.launcher_state.set_update_channel(target_channel, save=save)
                    elif ctrl.id == "check_updates_on_start":
                        self.launcher_state.set_check_updates_on_start(bool(True if def_val is None else def_val), save=save)
                    else:
                        self._memory[ctrl.id] = copy.deepcopy(def_val)
                elif ctrl.type == "secret":
                    self._memory[ctrl.id] = copy.deepcopy(def_val)
                elif bind.get("driver") == "adapter":
                    storage = str(bind.get("storage") or "memory")
                    setting_key = str(bind.get("settingKey") or ctrl.id)
                    prev = self.get_value(ctrl.id)
                    if storage == "launcher_json":
                        self.json_store.set(setting_key, def_val, ephemeral=False)
                        touched_json = True
                    else:
                        self._memory[ctrl.id] = copy.deepcopy(def_val)
                    if self.adapter_runner is not None:
                        res = self.adapter_runner.invoke(
                            "on_setting_changed",
                            game_dir=str(self.game_dir),
                            data_dir=str(self.data_dir),
                            settings=self.all_settings_snapshot(include_secrets=False),
                            payload={
                                "settingKey": setting_key,
                                "value": def_val,
                                "controller": self.build_controller_context(),
                            },
                            secrets=self.collect_secret_values(),
                        )
                        if not res.ok:
                            if storage == "launcher_json":
                                self.json_store.set(setting_key, prev, ephemeral=False)
                            else:
                                self._memory[ctrl.id] = prev
                            raise RuntimeError(res.error_message or f"on_setting_changed failed for {ctrl.id}")
                elif bind.get("driver") == "launcher_json":
                    self.json_store.set(str(bind["key"]), def_val, ephemeral=bool(bind.get("ephemeral")))
                    if not bind.get("ephemeral"):
                        touched_json = True
                elif bind.get("driver") == "launch_plan":
                    if bind.get("ephemeral"):
                        self._memory[ctrl.id] = copy.deepcopy(def_val)
                    else:
                        self.json_store.set(f"launch_plan.{ctrl.id}", def_val, ephemeral=False)
                        touched_json = True
                elif bind.get("driver") == "ini":
                    ini = self._ini_for(str(bind["file"]), base=str(bind.get("base") or "game_dir"))
                    ini.set_typed(
                        str(bind["section"]),
                        str(bind["key"]),
                        def_val,
                        fmt=str(bind.get("format") or "string"),
                        scale=float(bind.get("scale") or 1.0),
                        invert=bool(bind.get("invert", False)),
                    )
                    touched_ini.add(ini.path)
                elif bind.get("driver") == "registry":
                    self.registry_store.set_typed(
                        str(bind.get("hive") or "HKCU"),
                        str(bind.get("view") or "default"),
                        str(bind["key"]),
                        str(bind["value"]),
                        def_val,
                        value_type=str(bind.get("valueType") or "string"),
                    )
                    touched_reg = True
                else:
                    self._memory[ctrl.id] = copy.deepcopy(def_val)
        if save:
            if touched_json:
                self.json_store.save()
            if touched_reg:
                self.registry_store.save()
            for path in touched_ini:
                self._ini_drivers[path].save()
        return True

    def all_settings_snapshot(self, *, include_secrets: bool = False) -> dict[str, Any]:
        snap: dict[str, Any] = {}
        for cid, ctrl in self.manifest.controls_by_id.items():
            if ctrl.type == "secret" and not include_secrets:
                continue
            if ctrl.type in ("action_row", "info_row", "subtitle_preview", "radial_wheel_preview"):
                continue
            snap[cid] = self.get_value(cid)
        return snap

    def collect_secret_map(self) -> dict[str, str]:
        secrets: dict[str, str] = {}
        for cid, ctrl in self.manifest.controls_by_id.items():
            if ctrl.type == "secret":
                val = self.get_value(cid)
                if isinstance(val, str) and val:
                    secrets[cid] = val
        for hk in ("hosting_room_code", "hosting_password"):
            hv = self._memory.get(hk)
            if isinstance(hv, str) and hv:
                secrets[hk] = hv
        return secrets

    def collect_secret_values(self) -> list[str]:
        return list(self.collect_secret_map().values())

    def build_hosting_context(self) -> dict[str, Any] | None:
        hosting = self.manifest.hosting
        if hosting is None:
            return None
        mode = self.get_hosting_mode()
        world = self.get_hosting_world()
        rules: dict[str, Any] = {}
        for rule in hosting.rules:
            if rule.modes and mode not in rule.modes:
                continue
            rules[rule.key] = self.get_hosting_rule(rule.key)
        return {
            "mode": mode,
            "world": world,
            "roomName": self.get_hosting_room_name(),
            "visibility": self.get_hosting_visibility(),
            "port": self.get_hosting_port(),
            "saveSlot": self.get_hosting_save_slot(),
            "rules": rules,
        }

    def build_launch_session_payload(
        self,
        launch_mode: str = "default",
        *,
        invite: dict[str, Any] | None = None,
        endpoint: Any = None,
        now_utc: datetime | None = None,
    ) -> dict[str, Any] | None:
        mp = self.manifest.capabilities.get("multiplayer") or {}
        if mp.get("enabled") is not True:
            return None
        if launch_mode == "multiplayer_host":
            role = "host"
        elif launch_mode == "multiplayer_join" or invite is not None:
            role = "join"
        elif launch_mode == "multiplayer_menu":
            role = "menu"
        else:
            return None
        game_id = str(mp.get("psynetGameId") or "").strip()
        if not game_id:
            return None
        pv = max(1, int(mp.get("protocolVersion") or 1))
        now = now_utc or datetime.now(timezone.utc)
        payload: dict[str, Any] = {
            "schemaVersion": 1,
            "gameId": game_id,
            "protocolVersion": pv,
            "role": role,
            "createdAtUtc": now.strftime("%Y-%m-%dT%H:%M:%SZ"),
            "createdAtUnix": int(now.timestamp()),
            "ttlSeconds": PsyNetFiles.SESSION_TTL_SECONDS,
        }
        if role != "menu":
            if endpoint is None:
                from .psynet_client import PSYNET_DEFAULT_PORT, discover_psynet_server

                endpoint = discover_psynet_server(
                    self.manifest.capabilities,
                    data_dir=self.data_dir,
                    server_override=self.get_psynet_server_override(),
                )
                default_port = PSYNET_DEFAULT_PORT
            else:
                default_port = 27779
            host = ""
            port = 0
            if role == "join" and isinstance(invite, dict):
                h = str(invite.get("host") or "").strip()
                p = invite.get("port")
                if h and isinstance(p, int) and not isinstance(p, bool) and 1 <= p <= 65535:
                    host, port = h, p
            if not host or port <= 0:
                if endpoint is not None:
                    host, port = endpoint.host, endpoint.port
                elif role == "host":
                    hp = int(self.get_hosting_port() or 0)
                    host = "127.0.0.1"
                    port = hp if 1 <= hp <= 65535 else default_port
            if not host or not (1 <= port <= 65535):
                return None
            room: dict[str, Any] = {}
            code = (
                str(invite.get("code") or "").strip()
                if (role == "join" and isinstance(invite, dict))
                else self.get_hosting_room_code().strip()
            )
            if code and len(code) <= 32:
                room["code"] = code
            if role == "host":
                rname = self.get_hosting_room_name().strip()
                if rname:
                    room["name"] = rname[:64]
                room["public"] = self.get_hosting_visibility() == "anyone"
                room["hasPassword"] = bool(self.get_hosting_password())
            else:
                if self.get_hosting_password():
                    room["hasPassword"] = True
                if isinstance(invite, dict):
                    fp = str(invite.get("fingerprint") or "").strip()
                    if fp:
                        room["fingerprint"] = fp
            payload["server"] = {"host": host, "port": port}
            payload["room"] = room
        if role == "host":
            hctx = self.build_hosting_context()
            if hctx is not None:
                safe_rules = {
                    str(k): v for k, v in (hctx.get("rules") or {}).items()
                    if not PsyNetFiles._has_sensitive_key({str(k): v})
                }
                hdoc: dict[str, Any] = {
                    "mode": str(hctx.get("mode") or ""),
                    "world": str(hctx.get("world") or ""),
                    "rules": safe_rules,
                }
                vis = str(hctx.get("visibility") or "")
                if vis in ("anyone", "friends", "local"):
                    hdoc["visibility"] = vis
                hport = hctx.get("port")
                if isinstance(hport, int) and not isinstance(hport, bool) and 1 <= hport <= 65535:
                    hdoc["port"] = hport
                slot = str(hctx.get("saveSlot") or "").strip()
                if slot:
                    hdoc["saveSlot"] = slot[:64]
                if hdoc["mode"]:
                    payload["hosting"] = hdoc
        return payload

    def assemble_launch_plan(
        self,
        adapter_runner: GameAdapterRunner | None = None,
        *,
        launch_mode: str = "default",
        invite: dict[str, Any] | None = None,
    ) -> LaunchPlan:
        args: list[str] = []
        env: dict[str, str] = {}
        secret_env: dict[str, str] = {}
        unset_env: list[str] = []
        gamescope_cfg: dict[str, Any] | None = None
        executable = ""
        cwd = str(self.game_dir)
        warnings: list[str] = []

        if adapter_runner is not None:
            secret_map = self.collect_secret_map()
            payload: dict[str, Any] = {
                "launchMode": launch_mode or "default",
                "controller": self.build_controller_context(),
            }
            if self.launcher_state.preferred_runtime:
                payload["runtime"] = self.launcher_state.preferred_runtime
            hosting_ctx = self.build_hosting_context()
            if hosting_ctx is not None:
                payload["hosting"] = hosting_ctx
            if invite is not None:
                payload["invite"] = invite
            if secret_map:
                payload["secrets"] = secret_map
            result = adapter_runner.invoke(
                "build_launch_plan",
                game_dir=str(self.game_dir),
                data_dir=str(self.data_dir),
                settings=self.all_settings_snapshot(include_secrets=False),
                payload=payload,
                secrets=list(secret_map.values()),
            )
            if not result.ok or result.result is None:
                raise RuntimeError(result.error_message or "build_launch_plan failed")
            executable = str(result.result.get("executable") or "")
            raw_args = [str(a) for a in result.result.get("args") or []]
            cwd = str(result.result.get("cwd") or cwd)
            raw_env = {str(k): str(v) for k, v in (result.result.get("env") or {}).items()}
            raw_secret_env = result.result.get("secretEnv")
            if isinstance(raw_secret_env, dict):
                secret_env = {str(k): str(v) for k, v in raw_secret_env.items()}
            raw_unset = result.result.get("unsetEnv")
            if isinstance(raw_unset, list):
                for item in raw_unset:
                    name = str(item or "").strip()
                    if name and name not in unset_env:
                        unset_env.append(name)
            raw_gs = result.result.get("gamescope")
            if isinstance(raw_gs, dict):
                gamescope_cfg = dict(raw_gs)

            def _secret_leaked(sec_val: str, cand: str) -> bool:
                if len(sec_val) >= 4:
                    return sec_val in cand
                return cand == sec_val or cand.endswith("=" + sec_val)

            gs_extra = [str(a) for a in (gamescope_cfg.get("extraArgs") or [])] if isinstance(gamescope_cfg, dict) and isinstance(gamescope_cfg.get("extraArgs"), list) else []
            gs_inner = [str(v) for v in (gamescope_cfg.get("innerEnv") or {}).values()] if isinstance(gamescope_cfg, dict) and isinstance(gamescope_cfg.get("innerEnv"), dict) else []
            for sec_val in secret_map.values():
                if not sec_val:
                    continue
                if (
                    any(_secret_leaked(sec_val, a) for a in raw_args)
                    or any(_secret_leaked(sec_val, v) for v in raw_env.values())
                    or any(_secret_leaked(sec_val, u) for u in unset_env)
                    or any(_secret_leaked(sec_val, a) for a in gs_extra)
                    or any(_secret_leaked(sec_val, v) for v in gs_inner)
                ):
                    raise RuntimeError("Adapter launch plan leaked a secret value into args or env")
            args.extend(raw_args)
            env.update(raw_env)
            warnings.extend(str(w) for w in result.result.get("preflightWarnings") or [])

        def _split_arg_template(text: str) -> list[str]:
            tokens: list[str] = []
            cur: list[str] = []
            quote: str | None = None
            has_tok = False
            i = 0
            while i < len(text):
                ch = text[i]
                if quote is not None:
                    if ch == quote:
                        quote = None
                    elif ch == "\\" and quote == '"' and i + 1 < len(text):
                        i += 1
                        cur.append(text[i])
                    else:
                        cur.append(ch)
                elif ch in ('"', "'"):
                    quote = ch
                    has_tok = True
                elif ch.isspace():
                    if has_tok or cur:
                        tokens.append("".join(cur))
                        cur = []
                        has_tok = False
                elif ch == "\\" and i + 1 < len(text):
                    i += 1
                    cur.append(text[i])
                    has_tok = True
                else:
                    cur.append(ch)
                    has_tok = True
                i += 1
            if quote is not None:
                return [t for t in text.split() if t]
            if has_tok or cur:
                tokens.append("".join(cur))
            return [t for t in tokens if t]

        for tab in self.manifest.tabs:
            for sec in tab.sections:
                for ctrl in sec.controls:
                    bind = ctrl.bind
                    if not bind or bind.get("driver") != "launch_plan" or ctrl.type == "secret":
                        continue
                    value = self.get_value(ctrl.id)
                    if "envVar" in bind:
                        env_name = str(bind["envVar"])
                        if isinstance(value, bool):
                            env[env_name] = "1" if value else "0"
                        elif value is not None:
                            env[env_name] = str(value)
                    if "arg" in bind:
                        flag = str(bind["arg"])
                        if isinstance(value, bool):
                            if value and flag not in args:
                                args.append(flag)
                        elif value not in (None, "") and flag not in args:
                            args.append(flag)
                    if "argTemplate" in bind and value not in (None, ""):
                        rendered = str(bind["argTemplate"]).replace("{value}", str(value))
                        for tok in _split_arg_template(rendered):
                            args.append(tok)

        ctrl_cap = self.manifest.capabilities.get("controller") if isinstance(self.manifest.capabilities, dict) else None
        if isinstance(ctrl_cap, dict) and ctrl_cap.get("injectSdlGamecontrollerConfig") is True:
            from .controller_nav import build_sdl_gamecontroller_config, merge_sdl_gamecontroller_config

            swap_setting = str(ctrl_cap.get("sdlSwapAbxySetting") or "").strip()
            swap_abxy = bool(self.get_value(swap_setting)) if swap_setting else False
            existing_sdl = env.get("SDL_GAMECONTROLLERCONFIG") or os.environ.get("SDL_GAMECONTROLLERCONFIG")
            env["SDL_GAMECONTROLLERCONFIG"] = merge_sdl_gamecontroller_config(
                existing_sdl,
                build_sdl_gamecontroller_config(swap_abxy=swap_abxy),
            )

        return LaunchPlan(
            executable=executable,
            args=args,
            cwd=cwd,
            env=env,
            preflight_warnings=warnings,
            secret_env=secret_env,
            unset_env=unset_env,
            gamescope=gamescope_cfg,
        )


class PsyNetFiles:
    SESSION_FILENAME = "psynet-session.json"
    STATUS_FILENAME = "psynet-status.json"
    MAX_BYTES = 65536
    SESSION_TTL_SECONDS = 300
    STATUS_TTL_SECONDS = 60
    VALID_ROLES = ("host", "join", "menu")
    VALID_STATES = ("idle", "connecting", "in_room", "hosting", "connected", "error", "failed", "disconnected")
    VALID_VISIBILITIES = ("anyone", "friends", "local")
    STATUS_KEY_ALIASES = {
        "game_id": "gameId",
        "room_code": "roomCode",
        "max_players": "maxPlayers",
        "error_code": "errorCode",
        "updated_at_unix": "updatedAtUnix",
    }

    @staticmethod
    def _has_sensitive_key(obj: Any) -> bool:
        if isinstance(obj, dict):
            for k, v in obj.items():
                kl = str(k).lower()
                if kl != "haspassword" and any(tok in kl for tok in ("password", "passcode", "secret", "token")):
                    return True
                if PsyNetFiles._has_sensitive_key(v):
                    return True
        elif isinstance(obj, list):
            for item in obj:
                if PsyNetFiles._has_sensitive_key(item):
                    return True
        return False

    @staticmethod
    def _parse_utc(raw: Any) -> datetime | None:
        if not isinstance(raw, str) or not raw.strip():
            return None
        try:
            dt = datetime.fromisoformat(raw.strip().replace("Z", "+00:00"))
            if dt.tzinfo is None:
                return None
            return dt.astimezone(timezone.utc)
        except ValueError:
            return None

    @staticmethod
    def _is_int(val: Any) -> bool:
        return isinstance(val, int) and not isinstance(val, bool)

    ALLOWED_SESSION_KEYS = frozenset({
        "schemaVersion",
        "gameId",
        "protocolVersion",
        "role",
        "server",
        "room",
        "hosting",
        "createdAtUtc",
        "createdAtUnix",
        "ttlSeconds",
    })
    ALLOWED_HOSTING_KEYS = frozenset({"mode", "world", "rules", "visibility", "port", "saveSlot"})
    ALLOWED_STATUS_KEYS = frozenset({
        "schemaVersion",
        "gameId",
        "state",
        "roomCode",
        "players",
        "maxPlayers",
        "errorCode",
        "updatedAtUtc",
        "updatedAtUnix",
    })
    ALLOWED_STATUS_RAW_KEYS = ALLOWED_STATUS_KEYS | frozenset(STATUS_KEY_ALIASES.keys())

    @staticmethod
    def _is_valid_game_id(game_id: Any, max_len: int = 16) -> bool:
        if not isinstance(game_id, str) or not (1 <= len(game_id) <= max_len):
            return False
        return all(("a" <= ch <= "z") or ("0" <= ch <= "9") or ch in ("_", "-") for ch in game_id)

    @classmethod
    def validate_session(
        cls,
        doc: Any,
        *,
        max_age_seconds: int = SESSION_TTL_SECONDS,
        now_utc: datetime | None = None,
        require_created_utc: bool = False,
    ) -> dict[str, Any] | None:
        if not isinstance(doc, dict) or cls._has_sensitive_key(doc):
            return None
        if not set(doc.keys()).issubset(cls.ALLOWED_SESSION_KEYS):
            return None
        sv = doc.get("schemaVersion")
        if not cls._is_int(sv) or sv != 1:
            return None
        if not cls._is_valid_game_id(doc.get("gameId"), max_len=16):
            return None
        pv = doc.get("protocolVersion")
        if not cls._is_int(pv) or pv < 1:
            return None
        role = doc.get("role")
        if role not in cls.VALID_ROLES:
            return None
        if role in ("host", "join") or "server" in doc:
            server = doc.get("server")
            if not isinstance(server, dict):
                return None
            host = server.get("host")
            port = server.get("port")
            if not isinstance(host, str) or not host.strip() or not cls._is_int(port) or not (1 <= port <= 65535):
                return None
        if role in ("host", "join") or "room" in doc:
            room = doc.get("room")
            if not isinstance(room, dict) or not set(room.keys()).issubset({"code", "name", "public", "hasPassword", "fingerprint"}):
                return None
            if "code" in room and (not isinstance(room["code"], str) or not (1 <= len(room["code"]) <= 32)):
                return None
            if "name" in room and (not isinstance(room["name"], str) or not (1 <= len(room["name"]) <= 64)):
                return None
            if "public" in room and not isinstance(room["public"], bool):
                return None
            if "hasPassword" in room and not isinstance(room["hasPassword"], bool):
                return None
            if "fingerprint" in room:
                fp = room["fingerprint"]
                if not isinstance(fp, str) or not (1 <= len(fp) <= 128) or not all(
                    ("A" <= ch <= "Z") or ("a" <= ch <= "z") or ("0" <= ch <= "9") or ch in (":", "_", "-") for ch in fp
                ):
                    return None
        if "hosting" in doc:
            hosting = doc.get("hosting")
            if not isinstance(hosting, dict) or not set(hosting.keys()).issubset(cls.ALLOWED_HOSTING_KEYS):
                return None
            if not isinstance(hosting.get("mode"), str) or not hosting["mode"]:
                return None
            if not isinstance(hosting.get("world"), str):
                return None
            if not isinstance(hosting.get("rules"), dict):
                return None
            if "visibility" in hosting and hosting["visibility"] not in cls.VALID_VISIBILITIES:
                return None
            if "port" in hosting and (not cls._is_int(hosting["port"]) or not (1 <= hosting["port"] <= 65535)):
                return None
            if "saveSlot" in hosting and (not isinstance(hosting["saveSlot"], str) or len(hosting["saveSlot"]) > 64):
                return None
        created_unix = None
        if "createdAtUnix" in doc:
            cu = doc.get("createdAtUnix")
            if not cls._is_int(cu) or cu < 0:
                return None
            created_unix = cu
        ttl_override = None
        if "ttlSeconds" in doc:
            tv = doc.get("ttlSeconds")
            if not cls._is_int(tv) or not (1 <= tv <= 86400):
                return None
            ttl_override = tv
        created = cls._parse_utc(doc.get("createdAtUtc"))
        if require_created_utc and created is None:
            return None
        if created is None and created_unix is not None:
            try:
                created = datetime.fromtimestamp(created_unix, tz=timezone.utc)
            except (OSError, OverflowError, ValueError):
                return None
        if created is None:
            return None
        if max_age_seconds > 0:
            effective_ttl = min(max_age_seconds, ttl_override) if ttl_override is not None else max_age_seconds
            now = now_utc or datetime.now(timezone.utc)
            if (now - created).total_seconds() > effective_ttl:
                return None
        return doc

    @classmethod
    def validate_status(
        cls,
        doc: Any,
        *,
        max_age_seconds: int = STATUS_TTL_SECONDS,
        now_utc: datetime | None = None,
    ) -> dict[str, Any] | None:
        if not isinstance(doc, dict) or cls._has_sensitive_key(doc):
            return None
        if not set(doc.keys()).issubset(cls.ALLOWED_STATUS_RAW_KEYS):
            return None
        norm: dict[str, Any] = {}
        for k, v in doc.items():
            canon = cls.STATUS_KEY_ALIASES.get(k, k)
            if canon not in norm or k == canon:
                norm[canon] = v
        sv = norm.get("schemaVersion")
        if not cls._is_int(sv) or sv != 1:
            return None
        if "gameId" in norm and not cls._is_valid_game_id(norm.get("gameId"), max_len=32):
            return None
        if norm.get("state") not in cls.VALID_STATES:
            return None
        players = norm.get("players")
        max_players = norm.get("maxPlayers")
        if not cls._is_int(players) or players < 0:
            return None
        if not cls._is_int(max_players) or max_players < 0:
            return None
        updated_unix = None
        if "updatedAtUnix" in norm:
            uu = norm.get("updatedAtUnix")
            if not cls._is_int(uu) or uu < 0:
                return None
            updated_unix = uu
        updated = cls._parse_utc(norm.get("updatedAtUtc"))
        if updated is None and updated_unix is not None:
            try:
                updated = datetime.fromtimestamp(updated_unix, tz=timezone.utc)
            except (OSError, OverflowError, ValueError):
                return None
        if updated is None:
            return None
        if max_age_seconds > 0:
            now = now_utc or datetime.now(timezone.utc)
            if (now - updated).total_seconds() > max_age_seconds:
                return None
        return norm

    @classmethod
    def write_session(cls, data_dir: str | Path, session: dict[str, Any], *, now_utc: datetime | None = None) -> Path:
        if cls.validate_session(session, max_age_seconds=0, now_utc=now_utc, require_created_utc=True) is None:
            raise ValueError("Invalid psynet-session.json payload")
        encoded = json.dumps(session, indent=2, ensure_ascii=False) + "\n"
        if len(encoded.encode("utf-8")) > cls.MAX_BYTES:
            raise ValueError("psynet-session.json exceeds 65536 byte limit")
        target = Path(data_dir) / cls.SESSION_FILENAME
        target.parent.mkdir(parents=True, exist_ok=True)
        fd, tmp_name = tempfile.mkstemp(prefix=".psynet-session-", suffix=".tmp", dir=str(target.parent))
        try:
            os.chmod(tmp_name, 0o600)
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                fh.write(encoded)
            os.replace(tmp_name, target)
            os.chmod(target, 0o600)
        except Exception:
            try:
                os.unlink(tmp_name)
            except OSError:
                pass
            raise
        return target

    @classmethod
    def _read_bounded_json(cls, path: Path) -> Any:
        if not path.is_file() or path.is_symlink():
            return None
        try:
            if path.stat().st_size > cls.MAX_BYTES:
                return None
            raw = path.read_bytes()
            if len(raw) > cls.MAX_BYTES:
                return None
            return json.loads(raw.decode("utf-8"))
        except (OSError, UnicodeDecodeError, json.JSONDecodeError):
            return None

    @classmethod
    def read_session(
        cls,
        data_dir: str | Path,
        *,
        max_age_seconds: int = SESSION_TTL_SECONDS,
        now_utc: datetime | None = None,
    ) -> dict[str, Any] | None:
        doc = cls._read_bounded_json(Path(data_dir) / cls.SESSION_FILENAME)
        return cls.validate_session(doc, max_age_seconds=max_age_seconds, now_utc=now_utc)

    @classmethod
    def delete_session(cls, data_dir: str | Path) -> bool:
        target = Path(data_dir) / cls.SESSION_FILENAME
        try:
            target.unlink()
            return True
        except FileNotFoundError:
            return False

    @classmethod
    def read_status(
        cls,
        data_dir: str | Path,
        *,
        max_age_seconds: int = STATUS_TTL_SECONDS,
        now_utc: datetime | None = None,
    ) -> dict[str, Any] | None:
        doc = cls._read_bounded_json(Path(data_dir) / cls.STATUS_FILENAME)
        return cls.validate_status(doc, max_age_seconds=max_age_seconds, now_utc=now_utc)


def format_psynet_status(status: dict[str, Any] | None, ui_strings: dict[str, str]) -> str:
    if not isinstance(status, dict):
        return ""
    state = str(status.get("state") or "")
    players = str(status.get("players") if status.get("players") is not None else 0)
    max_players = str(status.get("maxPlayers") if status.get("maxPlayers") is not None else 0)
    room = str(status.get("roomCode") or "")
    if state == "connecting":
        return ui_text(ui_strings, "ui.psynet.status.connecting")
    if state == "hosting":
        return ui_text(ui_strings, "ui.psynet.status.hosting", room=room, players=players, max=max_players)
    if state == "in_room":
        return ui_text(ui_strings, "ui.psynet.status.in_room", room=room, players=players, max=max_players)
    if state == "connected":
        return ui_text(ui_strings, "ui.psynet.status.connected", players=players, max=max_players)
    if state in ("error", "failed"):
        code = str(status.get("errorCode") or state)
        return ui_text(ui_strings, "ui.psynet.status.error", code=code)
    return ""


def write_psynet_session(data_dir: str | Path, session: dict[str, Any], *, now_utc: datetime | None = None) -> Path:
    return PsyNetFiles.write_session(data_dir, session, now_utc=now_utc)


def read_psynet_session(
    data_dir: str | Path,
    *,
    max_age_seconds: int = PsyNetFiles.SESSION_TTL_SECONDS,
    now_utc: datetime | None = None,
) -> dict[str, Any] | None:
    return PsyNetFiles.read_session(data_dir, max_age_seconds=max_age_seconds, now_utc=now_utc)


def delete_psynet_session(data_dir: str | Path) -> bool:
    return PsyNetFiles.delete_session(data_dir)


def read_psynet_status(
    data_dir: str | Path,
    *,
    max_age_seconds: int = PsyNetFiles.STATUS_TTL_SECONDS,
    now_utc: datetime | None = None,
) -> dict[str, Any] | None:
    return PsyNetFiles.read_status(data_dir, max_age_seconds=max_age_seconds, now_utc=now_utc)


_RUNNING_SCAN_CACHE: dict[str, tuple[float, bool]] = {}


def acquire_running_game_lock(data_dir: Path | str) -> Any | None:
    """Acquire non-blocking exclusive flock held by spawned game child via pass_fds."""
    if os.name != "posix":
        return None
    import fcntl

    lock_path = Path(data_dir) / "running-game.lock"
    try:
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        fh = lock_path.open("a+", encoding="utf-8")
        try:
            fcntl.flock(fh.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            return fh
        except OSError:
            fh.close()
            return None
    except OSError:
        return None


def acquire_play_instance_lock(data_dir: Path | str) -> Any | None:
    """Acquire non-blocking exclusive lock for a --play session, or None if already active."""
    if os.name != "posix":
        return None
    import fcntl

    lock_path = Path(data_dir) / "play-instance.lock"
    try:
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        fh = lock_path.open("a+", encoding="utf-8")
        try:
            fcntl.flock(fh.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            return fh
        except OSError:
            fh.close()
            return None
    except OSError:
        return None


def _is_running_lock_held(data_dir: Path) -> bool:
    if os.name != "posix":
        return False
    import errno
    import fcntl

    lock_path = data_dir / "running-game.lock"
    if not lock_path.exists():
        return False
    try:
        with lock_path.open("r", encoding="utf-8") as fh:
            try:
                fcntl.flock(fh.fileno(), fcntl.LOCK_SH | fcntl.LOCK_NB)
                fcntl.flock(fh.fileno(), fcntl.LOCK_UN)
                return False
            except BlockingIOError:
                return True
            except OSError as exc:
                return exc.errno in (errno.EAGAIN, errno.EACCES)
    except OSError:
        return False


def is_game_running_externally(
    data_dir: Path | str,
    game_dir: Path | str | None,
    manifest: Any = None,
    adapter_runner: GameAdapterRunner | None = None,
    *,
    is_demo: bool = False,
    min_scan_interval_sec: float = 2.5,
) -> bool:
    """Detect whether the game is running across launcher sessions (flock + throttled /proc + adapter hook)."""
    import time

    if is_demo:
        return False

    dd = Path(data_dir)
    if _is_running_lock_held(dd):
        return True

    key = f"{dd}|{game_dir or ''}|{1 if is_demo else 0}"
    now = time.monotonic()
    cached = _RUNNING_SCAN_CACHE.get(key)
    if cached is not None and (now - cached[0]) < min_scan_interval_sec:
        return cached[1]

    found = False
    if not is_demo and game_dir:
        try:
            root = Path(game_dir).resolve()
            proc_root = Path("/proc")
            if root.is_dir() and proc_root.is_dir():
                for entry in proc_root.iterdir():
                    if not entry.name.isdigit():
                        continue
                    try:
                        target = (entry / "exe").resolve()
                        if target == root or root in target.parents:
                            found = True
                            break
                    except OSError:
                        continue
        except OSError:
            pass

    if not found and adapter_runner is not None:
        res = adapter_runner.invoke_optional(
            "check_game_running",
            game_dir=str(game_dir) if game_dir else None,
            data_dir=str(dd),
            timeout_ms=3000,
        )
        if res is not None and res.ok and isinstance(res.result, dict) and res.result.get("running") is True:
            found = True

    _RUNNING_SCAN_CACHE[key] = (now, found)
    return found

