#!/usr/bin/env python3
"""Gate 1 offline validator for Psylaunch manifests, std.* overrides, and platform-diff docs."""
from __future__ import annotations

import argparse
import json
import os
import re
import sys
from pathlib import Path
from typing import Any

ALL_PLATFORMS = ("windows", "macos", "linux")
ALL_ENVS = ("native", "flatpak", "steam_deck")
CONTROL_TYPES = (
    "toggle",
    "choice",
    "segmented",
    "slider",
    "text",
    "secret",
    "color",
    "path_picker",
    "action_row",
    "rebind_table",
    "ordered_list",
    "controller_diagram",
    "number",
    "info_row",
    "subtitle_preview",
    "radial_wheel_preview",
)
VALID_CAPABILITIES = (
    "multiplayer",
    "mods",
    "updater",
    "installer",
    "recomp",
    "problemReport",
    "simpleMode",
    "snapshots",
    "controller",
    "controller_xbox",
    "controller_playstation",
    "controller_nintendo",
)
VALID_CONTROLLER_TYPES = ("xbox", "playstation", "nintendo")
DEFAULT_CONTROLLER_TYPES = ("xbox", "playstation")
VALID_DIAGRAM_SLOT_KEYS = frozenset({
    "GamepadL2", "GamepadL1", "GamepadSelect",
    "GamepadR2", "GamepadR1", "GamepadStart",
    "GamepadL3", "GamepadR3",
    "GamepadNorth", "GamepadWest", "GamepadSouth", "GamepadEast",
    "GamepadDpadUp", "GamepadDpadDown", "GamepadDpadLeft", "GamepadDpadRight",
})
VALID_CONTROLLER_BACKENDS = (
    "xinput",
    "directinput",
    "hid_sony",
    "hid_nintendo",
    "sdl_gamepad",
    "gamecontroller",
    "native_recomp",
    "adapter_managed",
    "none",
)
INLINE_COPY_KEYS = frozenset(
    {"name", "label", "help", "title", "subtitle", "text", "placeholder", "buttonLabel", "badge"}
)
STRING_KEY_RE = re.compile(r"^[a-z][a-z0-9_.]*$")
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
COMMIT_RE = re.compile(r"^[0-9a-f]{40}$")
SEMVER_RE = re.compile(r"^\d+\.\d+\.\d+(?:-(?:alpha|beta|rc)\.\d+)?$")
REPO_RE = re.compile(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")
COLOR_RE = re.compile(r"^#[0-9A-Fa-f]{6}$")
RELATIVE_PATH_RE = re.compile(r"^(?!/)(?![A-Za-z]:)(?!.*\\)(?!.*(?:^|/)\.\.(?:/|$))[A-Za-z0-9._/-]+$")
DEFAULT_STD_PATH = Path(__file__).resolve().parent.parent / "core" / "std_controls.json"
DEFAULT_SCHEMAS_DIR = Path(__file__).resolve().parent.parent / "schemas"


def _load_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def _load_json_safe(path: Path, label: str, errors: list[str]) -> tuple[bool, Any]:
    try:
        return True, _load_json(path)
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        errors.append(f"{label}: failed to load JSON ({exc})")
        return False, None


def _safe_relative_path(game_dir: Path, rel: Any, field: str, errors: list[str]) -> Path | None:
    if not isinstance(rel, str) or not rel or not RELATIVE_PATH_RE.match(rel):
        errors.append(f"{field}: path {rel!r} must be a safe relative path without traversal")
        return None
    candidate = (game_dir / rel).resolve()
    if not candidate.is_relative_to(game_dir.resolve()):
        errors.append(f"{field}: path {rel!r} escapes the manifest directory")
        return None
    return candidate


def _string_text(entry: Any) -> str | None:
    if isinstance(entry, str) and entry:
        return entry
    if isinstance(entry, dict) and isinstance(entry.get("text"), str) and entry["text"]:
        return entry["text"]
    return None


def _run_jsonschema_if_available(data: Any, schema_path: Path, label: str, errors: list[str]) -> None:
    try:
        from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
    except ImportError:
        return
    if not schema_path.is_file():
        return
    schema = _load_json(schema_path)
    validator = Draft202012Validator(schema)
    for err in sorted(validator.iter_errors(data), key=lambda e: list(e.absolute_path)):
        loc = ".".join(str(p) for p in err.absolute_path) or "<root>"
        errors.append(f"{label} [schema] {loc}: {err.message}")


def _check_inline_copy(node: Any, path: str, errors: list[str]) -> None:
    if isinstance(node, dict):
        for k, v in node.items():
            if k in INLINE_COPY_KEYS:
                errors.append(f"{path}: inline copy field {k!r} is forbidden; use a *Key reference into strings.json")
            _check_inline_copy(v, f"{path}.{k}", errors)
    elif isinstance(node, list):
        for idx, item in enumerate(node):
            _check_inline_copy(item, f"{path}[{idx}]", errors)


def _check_platform_filter(
    item: dict[str, Any],
    loc: str,
    title: str,
    scope: str,
    errors: list[str],
    diffs: list[dict[str, str]],
) -> None:
    platforms = item.get("platforms")
    if platforms is None:
        return
    if not isinstance(platforms, list) or not platforms:
        errors.append(f"{loc}: platforms must be a non-empty list")
        return
    unique = []
    for p in platforms:
        if p not in ALL_PLATFORMS:
            errors.append(f"{loc}: unknown platform {p!r}")
        elif p not in unique:
            unique.append(p)
    if len(unique) != len(platforms):
        errors.append(f"{loc}: platforms contains duplicate entries")
    if set(unique) != set(ALL_PLATFORMS):
        reason = item.get("platformReason")
        if not isinstance(reason, str) or not reason.strip():
            errors.append(f"{loc}: platforms {unique} excludes an OS and requires a non-empty platformReason")
        else:
            diffs.append(
                {
                    "scope": scope,
                    "item": title,
                    "windows": "Yes" if "windows" in unique else "No",
                    "macos": "Yes" if "macos" in unique else "No",
                    "linux": "Yes" if "linux" in unique else "No",
                    "reason": reason.strip(),
                }
            )


def _check_envs(item: dict[str, Any], loc: str, errors: list[str]) -> None:
    envs = item.get("environments")
    if envs is None:
        return
    if not isinstance(envs, list) or not envs:
        errors.append(f"{loc}: environments must be a non-empty list")
        return
    for env in envs:
        if env not in ALL_ENVS:
            errors.append(f"{loc}: unknown environment {env!r}")


def _resolve_string(
    key: str,
    loc: str,
    strings: dict[str, Any],
    std_strings: dict[str, Any],
    allow_std_fallback: bool,
    errors: list[str],
) -> str:
    if not isinstance(key, str) or not STRING_KEY_RE.match(key):
        errors.append(f"{loc}: invalid string key {key!r}")
        return str(key)
    if key in strings:
        txt = _string_text(strings[key])
        if txt is not None:
            return txt
        errors.append(f"{loc}: string key {key!r} has empty or invalid text")
        return key
    if allow_std_fallback and key in std_strings:
        txt = _string_text(std_strings[key])
        if txt is not None:
            return txt
    errors.append(f"{loc}: missing string key {key!r} in strings.json")
    return key


def _check_predicate(
    pred: Any,
    loc: str,
    control_ids: set[str],
    errors: list[str],
) -> None:
    if not isinstance(pred, dict):
        errors.append(f"{loc}: predicate must be an object")
        return
    if "setting" in pred:
        target = pred["setting"]
        if target not in control_ids:
            errors.append(f"{loc}: visibleWhen/enabledWhen references unknown setting {target!r}")
        if not any(k in pred for k in ("equals", "notEquals", "in")):
            errors.append(f"{loc}: setting predicate must include equals, notEquals, or in")
    elif "capability" in pred:
        cap = pred["capability"]
        if cap not in VALID_CAPABILITIES:
            errors.append(f"{loc}: predicate references unknown capability {cap!r}")
        if not isinstance(pred.get("equals"), bool):
            errors.append(f"{loc}: capability predicate requires boolean equals")
    elif "all" in pred:
        items = pred["all"]
        if not isinstance(items, list) or not items:
            errors.append(f"{loc}: all predicate must be a non-empty list")
        else:
            for idx, sub in enumerate(items):
                _check_predicate(sub, f"{loc}.all[{idx}]", control_ids, errors)
    elif "any" in pred:
        items = pred["any"]
        if not isinstance(items, list) or not items:
            errors.append(f"{loc}: any predicate must be a non-empty list")
        else:
            for idx, sub in enumerate(items):
                _check_predicate(sub, f"{loc}.any[{idx}]", control_ids, errors)
    else:
        errors.append(f"{loc}: unrecognized predicate keys {sorted(pred.keys())}")


def _check_migrations(settings_schema: dict[str, Any], errors: list[str]) -> None:
    version = settings_schema.get("version")
    if not isinstance(version, int) or version < 1:
        errors.append("settingsSchema.version: must be an integer >= 1")
        return
    migrations = settings_schema.get("migrations") or []
    if not isinstance(migrations, list):
        errors.append("settingsSchema.migrations: must be a list")
        return
    edges: dict[int, list[int]] = {}
    for idx, mig in enumerate(migrations):
        loc = f"settingsSchema.migrations[{idx}]"
        if not isinstance(mig, dict):
            errors.append(f"{loc}: must be an object")
            continue
        src = mig.get("fromVersion")
        dst = mig.get("toVersion")
        ops = mig.get("operations")
        if not isinstance(src, int) or not isinstance(dst, int):
            errors.append(f"{loc}: fromVersion and toVersion must be integers")
            continue
        if src < 1 or dst <= src or dst > version:
            errors.append(f"{loc}: invalid migration step {src} -> {dst} (schema version {version})")
            continue
        if not isinstance(ops, list) or not ops:
            errors.append(f"{loc}: operations must be a non-empty list")
        edges.setdefault(src, []).append(dst)

    # Detect cycles defensively (also caught by dst <= src above) and duplicate source edges
    for src, targets in edges.items():
        if len(targets) > 1:
            errors.append(f"settingsSchema.migrations: ambiguous multiple migrations starting at version {src}")

    # Verify reachability from every declared migration source and from version 1 when version > 1
    if version > 1 and 1 not in edges:
        errors.append(
            f"settingsSchema.migrations: missing upgrade path starting at version 1 (schema version {version})"
        )
    for src in edges:
        seen: set[int] = set()
        cur = src
        while cur in edges and cur not in seen:
            seen.add(cur)
            cur = edges[cur][0]
        if cur != version:
            errors.append(f"settingsSchema.migrations: migration chain from v{src} ends at v{cur}, expected v{version}")


def _check_bounds_and_choices(
    ctrl: dict[str, Any],
    loc: str,
    ctype: str,
    errors: list[str],
    strings: dict[str, Any],
    std_strings: dict[str, Any],
    allow_std_fallback: bool,
    diffs: list[dict[str, str]],
    display_title: str,
) -> None:
    if ctype in ("slider", "number"):
        lo = ctrl.get("min")
        hi = ctrl.get("max")
        step = ctrl.get("step")
        default = ctrl.get("default")
        if ctype == "slider" and (not isinstance(lo, (int, float)) or not isinstance(hi, (int, float))):
            errors.append(f"{loc}: slider requires numeric min and max")
        elif isinstance(lo, (int, float)) and isinstance(hi, (int, float)) and lo > hi:
            errors.append(f"{loc}: {ctype} min ({lo}) exceeds max ({hi})")
        if step is not None and (not isinstance(step, (int, float)) or step <= 0):
            errors.append(f"{loc}: {ctype} step must be > 0")
        if default is not None and isinstance(lo, (int, float)) and isinstance(hi, (int, float)):
            if not isinstance(default, (int, float)) or isinstance(default, bool) or not (lo <= default <= hi):
                errors.append(f"{loc}: {ctype} default ({default!r}) outside [{lo}, {hi}]")

    if "default" in ctrl:
        default = ctrl["default"]
        if ctype == "toggle" and not isinstance(default, bool):
            errors.append(f"{loc}: toggle default must be a boolean (got {default!r})")
        elif ctype in ("slider", "number") and (not isinstance(default, (int, float)) or isinstance(default, bool)):
            errors.append(f"{loc}: {ctype} default must be a number (got {default!r})")
        elif ctype in ("text", "secret", "path_picker", "info_row") and not isinstance(default, str):
            errors.append(f"{loc}: {ctype} default must be a string (got {default!r})")
        elif ctype == "color" and (not isinstance(default, str) or not COLOR_RE.match(default)):
            errors.append(f"{loc}: color default must be a #RRGGBB hex string (got {default!r})")
        elif ctype == "ordered_list" and not isinstance(default, list):
            errors.append(f"{loc}: ordered_list default must be a list (got {default!r})")
        elif ctype in ("choice", "segmented") and not isinstance(default, (bool, int, float, str)):
            errors.append(f"{loc}: {ctype} default must be a scalar value (got {default!r})")

    choices = ctrl.get("choices")
    if choices is not None:
        if not isinstance(choices, list) or not choices:
            errors.append(f"{loc}: choices must be a non-empty list")
        else:
            if ctype == "segmented" and not (2 <= len(choices) <= 4):
                errors.append(f"{loc}: segmented control must have 2 to 4 choices (found {len(choices)})")
            values = []
            for cidx, opt in enumerate(choices):
                oloc = f"{loc}.choices[{cidx}]"
                if not isinstance(opt, dict):
                    errors.append(f"{oloc}: choice must be an object")
                    continue
                val = opt.get("value")
                values.append(val)
                label = _resolve_string(opt.get("labelKey", ""), f"{oloc}.labelKey", strings, std_strings, allow_std_fallback, errors)
                _check_platform_filter(opt, oloc, f"{display_title}: {label}", "Choice", errors, diffs)
                _check_envs(opt, oloc, errors)
            if "default" in ctrl and not ctrl.get("dynamicSource") and ctrl["default"] not in values:
                errors.append(f"{loc}: default ({ctrl['default']!r}) is not in choices {values!r}")
    elif ctype == "segmented":
        errors.append(f"{loc}: segmented control requires 2 to 4 choices")
    elif ctype == "choice" and not ctrl.get("dynamicSource"):
        errors.append(f"{loc}: choice control requires non-empty choices or a dynamicSource")


def _check_lockfile(lock_path: Path, schemas_dir: Path, errors: list[str]) -> None:
    ok, lock = _load_json_safe(lock_path, lock_path.name, errors)
    if not ok:
        return
    _run_jsonschema_if_available(lock, schemas_dir / "psylaunch-lock.schema.json", lock_path.name, errors)
    if not isinstance(lock, dict):
        errors.append(f"{lock_path.name}: root must be an object")
        return
    if lock.get("schemaVersion") != 1:
        errors.append(f"{lock_path.name}: schemaVersion must be 1")
    if not isinstance(lock.get("repo"), str) or not REPO_RE.match(lock["repo"]):
        errors.append(f"{lock_path.name}: invalid repo identifier")
    if not isinstance(lock.get("version"), str) or not SEMVER_RE.match(lock["version"]):
        errors.append(f"{lock_path.name}: invalid semver version")
    if not isinstance(lock.get("commit"), str) or not COMMIT_RE.match(lock["commit"]):
        errors.append(f"{lock_path.name}: commit must be a 40-char lowercase hex SHA")
    if not isinstance(lock.get("sha256"), str) or not SHA256_RE.match(lock["sha256"]):
        errors.append(f"{lock_path.name}: sha256 must be a 64-char lowercase hex digest")


def _check_hosting(
    hosting_path: Path,
    schemas_dir: Path,
    strings: dict[str, Any],
    std_strings: dict[str, Any],
    errors: list[str],
    diffs: list[dict[str, str]],
) -> None:
    ok, hosting = _load_json_safe(hosting_path, hosting_path.name, errors)
    if not ok:
        return
    _run_jsonschema_if_available(hosting, schemas_dir / "hosting-options.schema.json", hosting_path.name, errors)
    _check_inline_copy(hosting, hosting_path.name, errors)
    if not isinstance(hosting, dict):
        errors.append(f"{hosting_path.name}: root must be an object")
        return
    if hosting.get("schemaVersion") != 1:
        errors.append(f"{hosting_path.name}: schemaVersion must be 1")

    mode_ids: set[str] = set()
    for idx, mode in enumerate(hosting.get("modes") or []):
        mloc = f"{hosting_path.name}.modes[{idx}]"
        if not isinstance(mode, dict):
            errors.append(f"{mloc}: must be an object")
            continue
        mid = mode.get("id")
        if not isinstance(mid, str) or not mid:
            errors.append(f"{mloc}: missing mode id")
        elif mid in mode_ids:
            errors.append(f"{mloc}: duplicate mode id {mid!r}")
        else:
            mode_ids.add(mid)
        _resolve_string(mode.get("nameKey", ""), f"{mloc}.nameKey", strings, std_strings, False, errors)
        if "helpKey" in mode:
            _resolve_string(mode["helpKey"], f"{mloc}.helpKey", strings, std_strings, False, errors)

    for idx, grp in enumerate(hosting.get("groups") or []):
        gloc = f"{hosting_path.name}.groups[{idx}]"
        if isinstance(grp, dict):
            _resolve_string(grp.get("titleKey", ""), f"{gloc}.titleKey", strings, std_strings, False, errors)

    for idx, world in enumerate(hosting.get("worlds") or []):
        wloc = f"{hosting_path.name}.worlds[{idx}]"
        if isinstance(world, dict):
            _resolve_string(world.get("nameKey", ""), f"{wloc}.nameKey", strings, std_strings, False, errors)
            if "groupKey" in world:
                _resolve_string(world["groupKey"], f"{wloc}.groupKey", strings, std_strings, False, errors)

    rule_keys: set[str] = set()
    for idx, rule in enumerate(hosting.get("rules") or []):
        rloc = f"{hosting_path.name}.rules[{idx}]"
        if not isinstance(rule, dict):
            errors.append(f"{rloc}: must be an object")
            continue
        rk = rule.get("key")
        if isinstance(rk, str) and rk:
            rule_keys.add(rk)
        label = _resolve_string(rule.get("labelKey", ""), f"{rloc}.labelKey", strings, std_strings, False, errors)
        if "helpKey" in rule:
            _resolve_string(rule["helpKey"], f"{rloc}.helpKey", strings, std_strings, False, errors)
        if "groupKey" in rule:
            _resolve_string(rule["groupKey"], f"{rloc}.groupKey", strings, std_strings, False, errors)
        for m in rule.get("modes") or []:
            if m not in mode_ids:
                errors.append(f"{rloc}: references unknown mode {m!r}")
        _check_platform_filter(rule, rloc, f"Hosting: {label}", "Hosting Rule", errors, diffs)
        _check_envs(rule, rloc, errors)
        rtype = rule.get("type")
        lo = rule.get("min")
        hi = rule.get("max")
        if rtype == "number":
            default = rule.get("default")
            if isinstance(lo, (int, float)) and not isinstance(lo, bool) and isinstance(hi, (int, float)) and not isinstance(hi, bool):
                if lo > hi:
                    errors.append(f"{rloc}: min ({lo}) exceeds max ({hi})")
                if isinstance(default, (int, float)) and not isinstance(default, bool) and not (lo <= default <= hi):
                    errors.append(f"{rloc}: default ({default!r}) outside [{lo}, {hi}]")
        choice_values = []
        for cidx, opt in enumerate(rule.get("choices") or []):
            oloc = f"{rloc}.choices[{cidx}]"
            if isinstance(opt, dict):
                choice_values.append(opt.get("value"))
                olabel = _resolve_string(opt.get("labelKey", ""), f"{oloc}.labelKey", strings, std_strings, False, errors)
                _check_platform_filter(opt, oloc, f"Hosting: {label}: {olabel}", "Hosting Choice", errors, diffs)
                _check_envs(opt, oloc, errors)
        if choice_values and "default" in rule and rule["default"] not in choice_values:
            errors.append(f"{rloc}: default ({rule['default']!r}) is not in choices {choice_values!r}")
        if isinstance(rule.get("modeDefaults"), dict):
            has_lo = isinstance(lo, (int, float)) and not isinstance(lo, bool)
            has_hi = isinstance(hi, (int, float)) and not isinstance(hi, bool)
            for mk, mv in rule["modeDefaults"].items():
                if mk != "*" and mk not in mode_ids:
                    errors.append(f"{rloc}.modeDefaults: references unknown mode {mk!r}")
                mloc = f"{rloc}.modeDefaults[{mk!r}]"
                if rtype == "toggle" and not isinstance(mv, bool):
                    errors.append(f"{mloc}: toggle default must be a boolean, got {mv!r}")
                elif rtype == "number":
                    if not isinstance(mv, (int, float)) or isinstance(mv, bool):
                        errors.append(f"{mloc}: number default must be numeric, got {mv!r}")
                    elif has_lo and has_hi and not (lo <= mv <= hi):
                        errors.append(f"{mloc}: default ({mv!r}) outside [{lo}, {hi}]")
                    elif has_lo and mv < lo:
                        errors.append(f"{mloc}: default ({mv!r}) below min {lo}")
                    elif has_hi and mv > hi:
                        errors.append(f"{mloc}: default ({mv!r}) above max {hi}")
                elif rtype == "text" and not isinstance(mv, str):
                    errors.append(f"{mloc}: text default must be a string, got {mv!r}")
                if choice_values:
                    matched = any(type(mv) is type(cv) and mv == cv if isinstance(mv, bool) or isinstance(cv, bool) else mv == cv for cv in choice_values)
                    if not matched:
                        errors.append(f"{mloc}: default ({mv!r}) is not in choices {choice_values!r}")

    for idx, mode in enumerate(hosting.get("modes") or []):
        if isinstance(mode, dict) and isinstance(mode.get("worldVisibleWhen"), dict):
            wr = mode["worldVisibleWhen"].get("rule")
            if not isinstance(wr, str) or wr not in rule_keys:
                errors.append(f"{hosting_path.name}.modes[{idx}].worldVisibleWhen.rule: references unknown rule {wr!r}")


def render_platform_docs(product_name: str, diffs: list[dict[str, str]]) -> str:
    """Render deterministic Markdown documenting every platform-filtered item."""
    lines = [
        f"# Platform Differences: {product_name}",
        "",
        "Generated automatically by `tools/lint_manifest.py` from `platformReason` annotations. Do not edit by hand.",
        "",
    ]
    if not diffs:
        lines.append("All tabs, controls, choices, and hosting rules are identical across Windows, macOS, and Linux.")
        lines.append("")
        return "\n".join(lines)

    lines.extend(
        [
            "| Scope | Item | Windows | macOS | Linux | Reason |",
            "| :--- | :--- | :---: | :---: | :---: | :--- |",
        ]
    )
    for row in sorted(diffs, key=lambda r: (r["scope"], r["item"])):
        reason = row["reason"].replace("|", "\\|")
        item = row["item"].replace("|", "\\|")
        lines.append(f"| {row['scope']} | {item} | {row['windows']} | {row['macos']} | {row['linux']} | {reason} |")
    lines.append("")
    return "\n".join(lines)


def lint_game_dir(
    game_dir: Path,
    std_catalog_path: Path = DEFAULT_STD_PATH,
    schemas_dir: Path = DEFAULT_SCHEMAS_DIR,
) -> tuple[list[str], list[dict[str, str]], str]:
    """Validate a game directory manifest set and return (errors, platform_diffs, product_name)."""
    errors: list[str] = []
    diffs: list[dict[str, str]] = []

    launcher_path = game_dir / "launcher.json"
    if not launcher_path.is_file():
        return [f"Missing {launcher_path}"], diffs, game_dir.name

    std_catalog = _load_json(std_catalog_path)
    std_controls: dict[str, Any] = std_catalog.get("controls", {})
    std_strings: dict[str, Any] = std_catalog.get("defaultStrings", {})
    overridable = set(std_catalog.get("overridableFields", []))

    ok, launcher = _load_json_safe(launcher_path, "launcher.json", errors)
    if not ok:
        return errors, diffs, game_dir.name
    _run_jsonschema_if_available(launcher, schemas_dir / "launcher.schema.json", "launcher.json", errors)
    _check_inline_copy(launcher, "launcher.json", errors)

    if not isinstance(launcher, dict):
        return errors + ["launcher.json: root must be an object"], diffs, game_dir.name

    strings_file = launcher.get("stringsFile") or "strings.json"
    strings_path = _safe_relative_path(game_dir, strings_file, "stringsFile", errors)
    if strings_path is None:
        return errors, diffs, game_dir.name
    if not strings_path.is_file():
        return errors + [f"Missing strings file {strings_path}"], diffs, game_dir.name

    ok, strings_doc = _load_json_safe(strings_path, strings_file, errors)
    if not ok:
        return errors, diffs, game_dir.name
    _run_jsonschema_if_available(strings_doc, schemas_dir / "strings.schema.json", strings_file, errors)
    strings: dict[str, Any] = strings_doc.get("strings", {}) if isinstance(strings_doc, dict) else {}

    def _entry_text(raw_val: Any) -> str | None:
        if isinstance(raw_val, str):
            return raw_val
        if isinstance(raw_val, dict) and isinstance(raw_val.get("text"), str):
            return raw_val["text"]
        return None

    def _placeholders(txt: str) -> set[str]:
        return set(re.findall(r"\{([A-Za-z0-9_]+)\}", txt))

    raw_locales = launcher.get("stringsLocales")
    if isinstance(raw_locales, dict):
        for loc_tag, loc_rel in raw_locales.items():
            if not isinstance(loc_tag, str) or not isinstance(loc_rel, str):
                continue
            loc_path = _safe_relative_path(game_dir, loc_rel, f"stringsLocales.{loc_tag}", errors)
            if loc_path is None:
                continue
            if not loc_path.is_file():
                errors.append(f"Missing locale strings file {loc_path}")
                continue
            loc_ok, loc_doc = _load_json_safe(loc_path, loc_rel, errors)
            if not loc_ok or not isinstance(loc_doc, dict):
                continue
            _run_jsonschema_if_available(loc_doc, schemas_dir / "strings.schema.json", loc_rel, errors)
            if loc_doc.get("locale") != loc_tag:
                errors.append(f"{loc_rel}: locale {loc_doc.get('locale')!r} does not match stringsLocales key {loc_tag!r}")
            loc_strings = loc_doc.get("strings") or {}
            if not isinstance(loc_strings, dict):
                continue
            for lk, lv in loc_strings.items():
                if lk not in strings:
                    errors.append(f"{loc_rel}: unknown string key {lk!r} not in {strings_file}")
                    continue
                base_txt = _entry_text(strings.get(lk))
                loc_txt = _entry_text(lv)
                if base_txt is not None and loc_txt is not None:
                    if _placeholders(base_txt) != _placeholders(loc_txt):
                        errors.append(
                            f"{loc_rel}: placeholder mismatch for {lk!r}: expected {sorted(_placeholders(base_txt))}, got {sorted(_placeholders(loc_txt))}"
                        )
            translated_count = sum(1 for k in strings if k in loc_strings)
            missing_count = len(strings) - translated_count
            if missing_count > 0:
                sys.stderr.write(
                    f"WARN {loc_rel}: {translated_count}/{len(strings)} keys translated ({missing_count} missing)\n"
                )

    product = launcher.get("product") or {}
    product_name = game_dir.name
    if isinstance(product, dict):
        if "nameKey" in product:
            product_name = _resolve_string(product["nameKey"], "product.nameKey", strings, std_strings, False, errors)
        for opt_key in ("eyebrowKey", "subtitleKey"):
            if opt_key in product:
                _resolve_string(product[opt_key], f"product.{opt_key}", strings, std_strings, False, errors)
        if "icon" in product:
            _safe_relative_path(game_dir, product["icon"], "product.icon", errors)
        if "theme" in product and isinstance(product["theme"], dict):
            try:
                from tools.check_theme_tokens import validate_product_theme
            except ImportError:
                from check_theme_tokens import validate_product_theme
            errors.extend(validate_product_theme(product["theme"]))

    capabilities = launcher.get("capabilities") or {}
    if isinstance(capabilities, dict):
        installer = capabilities.get("installer") or {}
        if isinstance(installer, dict):
            for idx, edition in enumerate(installer.get("editions") or []):
                if isinstance(edition, dict):
                    _resolve_string(
                        edition.get("labelKey", ""),
                        f"capabilities.installer.editions[{idx}].labelKey",
                        strings,
                        std_strings,
                        False,
                        errors,
                    )
            for idx, dirname in enumerate(installer.get("installDirNames") or []):
                if not isinstance(dirname, str) or not dirname or dirname.startswith(("/", "\\")) or "\x00" in dirname or re.match(r"^[A-Za-z]:", dirname) or re.search(r"(?:^|[\\/])\.\.(?:[\\/]|$)", dirname):
                    errors.append(f"capabilities.installer.installDirNames[{idx}]: unsafe directory name {dirname!r}")
            valid_sources = ("native", "steam", "gog", "crossover", "whisky", "heroic", "lutris", "bottles", "wine")
            for idx, loc_rule in enumerate(installer.get("locators") or []):
                rloc = f"capabilities.installer.locators[{idx}]"
                if not isinstance(loc_rule, dict):
                    errors.append(f"{rloc}: locator rule must be an object")
                    continue
                if loc_rule.get("source") not in valid_sources:
                    errors.append(f"{rloc}.source: unknown locator source {loc_rule.get('source')!r}")
                platforms = loc_rule.get("platforms")
                if platforms is not None:
                    if not isinstance(platforms, list) or not platforms:
                        errors.append(f"{rloc}.platforms: must be a non-empty list")
                    else:
                        for p in platforms:
                            if p not in ALL_PLATFORMS:
                                errors.append(f"{rloc}.platforms: unknown platform {p!r}")
                max_depth = loc_rule.get("maxDepth")
                if max_depth is not None and (isinstance(max_depth, bool) or not isinstance(max_depth, int) or not (0 <= max_depth <= 8)):
                    errors.append(f"{rloc}.maxDepth: must be an integer between 0 and 8 (got {max_depth!r})")
                skip_dirs = loc_rule.get("skipDirs")
                if skip_dirs is not None:
                    if not isinstance(skip_dirs, list):
                        errors.append(f"{rloc}.skipDirs: must be a list")
                    else:
                        for sidx, sd in enumerate(skip_dirs):
                            if not isinstance(sd, str) or not sd or "/" in sd or "\\" in sd or "\x00" in sd:
                                errors.append(f"{rloc}.skipDirs[{sidx}]: invalid directory name {sd!r}")
                if "allowRemovable" in loc_rule and not isinstance(loc_rule["allowRemovable"], bool):
                    errors.append(f"{rloc}.allowRemovable: must be a boolean")
                paths = loc_rule.get("paths")
                reg_rules = loc_rule.get("registry")
                has_paths = isinstance(paths, list) and len(paths) > 0
                has_reg = isinstance(reg_rules, list) and len(reg_rules) > 0
                if not has_paths and not has_reg:
                    errors.append(f"{rloc}: locator rule requires non-empty paths and/or registry")
                if paths is not None:
                    if not isinstance(paths, list) or not paths:
                        errors.append(f"{rloc}.paths: must be a non-empty list")
                    else:
                        for pidx, lpath in enumerate(paths):
                            if not isinstance(lpath, str) or not lpath.strip() or "\x00" in lpath or re.search(r"(?:^|[\\/])\.\.(?:[\\/]|$)", lpath):
                                errors.append(f"{rloc}.paths[{pidx}]: unsafe or empty locator path {lpath!r}")
                if reg_rules is not None:
                    if not isinstance(reg_rules, list) or not reg_rules:
                        errors.append(f"{rloc}.registry: must be a non-empty list")
                    else:
                        for gidx, rr in enumerate(reg_rules):
                            gloc = f"{rloc}.registry[{gidx}]"
                            if not isinstance(rr, dict):
                                errors.append(f"{gloc}: registry locator must be an object")
                                continue
                            if rr.get("hive", "HKLM") not in ("HKLM", "HKCU"):
                                errors.append(f"{gloc}.hive: must be 'HKLM' or 'HKCU'")
                            if not isinstance(rr.get("key"), str) or not rr["key"].strip():
                                errors.append(f"{gloc}.key: must be a non-empty string")
                            if "value" in rr and not isinstance(rr["value"], str):
                                errors.append(f"{gloc}.value: must be a string")
                            if rr.get("view", "auto") not in ("auto", "registry32", "registry64"):
                                errors.append(f"{gloc}.view: must be 'auto', 'registry32', or 'registry64'")
                            if rr.get("kind", "path") not in ("path", "uninstall", "app_paths"):
                                errors.append(f"{gloc}.kind: must be 'path', 'uninstall', or 'app_paths'")
                            if "stripFilename" in rr and not isinstance(rr["stripFilename"], bool):
                                errors.append(f"{gloc}.stripFilename: must be a boolean")
            if "scanRemovableMedia" in installer and not isinstance(installer["scanRemovableMedia"], bool):
                errors.append("capabilities.installer.scanRemovableMedia: must be a boolean")
            req_bytes = installer.get("requiredBytes")
            if req_bytes is not None and (isinstance(req_bytes, bool) or not isinstance(req_bytes, int) or req_bytes < 0):
                errors.append(f"capabilities.installer.requiredBytes: must be a non-negative integer (got {req_bytes!r})")
            rt_ids: set[str] = set()
            for ridx, rt in enumerate(installer.get("runtimes") or []):
                rt_loc = f"capabilities.installer.runtimes[{ridx}]"
                if not isinstance(rt, dict):
                    errors.append(f"{rt_loc}: runtime must be an object")
                    continue
                rt_id = rt.get("id")
                if not isinstance(rt_id, str) or not rt_id:
                    errors.append(f"{rt_loc}.id: missing runtime id")
                elif rt_id in rt_ids:
                    errors.append(f"{rt_loc}.id: duplicate runtime id {rt_id!r}")
                else:
                    rt_ids.add(rt_id)
                rt_label = _resolve_string(rt.get("labelKey", ""), f"{rt_loc}.labelKey", strings, std_strings, False, errors)
                _check_platform_filter(rt, rt_loc, f"Runtime: {rt_label}", "Runtime", errors, diffs)
        mods_cap = capabilities.get("mods") or {}
        if isinstance(mods_cap, dict):
            mods_dir = mods_cap.get("modsDir")
            if mods_dir is not None and (not isinstance(mods_dir, str) or not RELATIVE_PATH_RE.match(mods_dir)):
                errors.append(f"capabilities.mods.modsDir: path {mods_dir!r} must be a safe relative path without traversal")
            for bkey in ("allowZipImport", "suspendInMultiplayer"):
                if bkey in mods_cap and not isinstance(mods_cap[bkey], bool):
                    errors.append(f"capabilities.mods.{bkey}: must be a boolean")
            max_zip = mods_cap.get("maxZipBytes")
            if max_zip is not None and (isinstance(max_zip, bool) or not isinstance(max_zip, int) or not (1048576 <= max_zip <= 2147483648)):
                errors.append(f"capabilities.mods.maxZipBytes: must be an integer between 1048576 and 2147483648 (got {max_zip!r})")
        snapshots_cap = capabilities.get("snapshots") or {}
        if isinstance(snapshots_cap, dict):
            valid_bases = ("game_dir", "data_dir", "documents", "appdata_roaming", "appdata_local", "user_config", "saved_games")
            max_snaps = snapshots_cap.get("maxSnapshots")
            if max_snaps is not None and (isinstance(max_snaps, bool) or not isinstance(max_snaps, int) or not (1 <= max_snaps <= 100)):
                errors.append(f"capabilities.snapshots.maxSnapshots: must be an integer between 1 and 100 (got {max_snaps!r})")
            if "includeLauncherSettings" in snapshots_cap and not isinstance(snapshots_cap["includeLauncherSettings"], bool):
                errors.append("capabilities.snapshots.includeLauncherSettings: must be a boolean")
            target_ids: set[str] = set()
            for tidx, tgt in enumerate(snapshots_cap.get("targets") or []):
                tloc = f"capabilities.snapshots.targets[{tidx}]"
                if not isinstance(tgt, dict):
                    errors.append(f"{tloc}: target must be an object")
                    continue
                tid = tgt.get("id")
                if not isinstance(tid, str) or not tid:
                    errors.append(f"{tloc}.id: missing target id")
                elif tid in target_ids:
                    errors.append(f"{tloc}.id: duplicate target id {tid!r}")
                else:
                    target_ids.add(tid)
                if "labelKey" in tgt:
                    _resolve_string(tgt["labelKey"], f"{tloc}.labelKey", strings, std_strings, False, errors)
                if tgt.get("base") not in valid_bases:
                    errors.append(f"{tloc}.base: invalid base {tgt.get('base')!r}")
                tpath = tgt.get("path")
                if not isinstance(tpath, str) or not tpath or tpath.startswith(("/", "\\")) or "\x00" in tpath or re.match(r"^[A-Za-z]:", tpath) or re.search(r"(?:^|[\\/])\.\.(?:[\\/]|$)", tpath):
                    errors.append(f"{tloc}.path: unsafe or empty target path {tpath!r}")
                if "optional" in tgt and not isinstance(tgt["optional"], bool):
                    errors.append(f"{tloc}.optional: must be a boolean")
        problem_report = capabilities.get("problemReport") or {}
        if isinstance(problem_report, dict):
            for idx, log_rel in enumerate(problem_report.get("logFiles") or []):
                if not isinstance(log_rel, str) or not log_rel or not RELATIVE_PATH_RE.match(log_rel):
                    errors.append(f"capabilities.problemReport.logFiles[{idx}]: path {log_rel!r} must be a safe relative path without traversal")
            max_lines = problem_report.get("maxLogLines")
            if max_lines is not None and (isinstance(max_lines, bool) or not isinstance(max_lines, int) or not (20 <= max_lines <= 10000)):
                errors.append(f"capabilities.problemReport.maxLogLines: must be an integer between 20 and 10000 (got {max_lines!r})")

        mp_cap = capabilities.get("multiplayer") or {}
        if isinstance(mp_cap, dict):
            for bkey in ("preJoinProbe", "checkHostPort"):
                if bkey in mp_cap and not isinstance(mp_cap[bkey], bool):
                    errors.append(f"capabilities.multiplayer.{bkey}: must be a boolean")
            lan_cfg = mp_cap.get("lanDiscovery")
            if lan_cfg is not None:
                if not isinstance(lan_cfg, dict):
                    errors.append("capabilities.multiplayer.lanDiscovery: must be an object")
                else:
                    lport = lan_cfg.get("port")
                    if isinstance(lport, bool) or not isinstance(lport, int) or not (1 <= lport <= 65535):
                        errors.append(f"capabilities.multiplayer.lanDiscovery.port: must be an integer between 1 and 65535 (got {lport!r})")
                    lprefix = lan_cfg.get("prefix")
                    if not isinstance(lprefix, str) or not re.match(r"^[A-Z0-9_-]{2,32}$", lprefix):
                        errors.append(f"capabilities.multiplayer.lanDiscovery.prefix: invalid beacon prefix {lprefix!r}")
                    lfmt = lan_cfg.get("format")
                    if lfmt is not None and lfmt not in ("version_last", "version_first"):
                        errors.append(f"capabilities.multiplayer.lanDiscovery.format: must be 'version_last' or 'version_first' (got {lfmt!r})")
                    lttl = lan_cfg.get("ttlSeconds")
                    if lttl is not None and (isinstance(lttl, bool) or not isinstance(lttl, (int, float)) or not (1 <= lttl <= 60)):
                        errors.append(f"capabilities.multiplayer.lanDiscovery.ttlSeconds: must be between 1 and 60 (got {lttl!r})")
            hprobe = mp_cap.get("hostProbe")
            if hprobe is not None:
                if not isinstance(hprobe, dict):
                    errors.append("capabilities.multiplayer.hostProbe: must be an object")
                else:
                    req_hex = hprobe.get("requestHex")
                    if not isinstance(req_hex, str) or not re.match(r"^(?:[0-9a-fA-F]{2}){1,128}$", req_hex):
                        errors.append(f"capabilities.multiplayer.hostProbe.requestHex: must be 2..256 hex characters (got {req_hex!r})")
                    resp_hex = hprobe.get("responsePrefixHex")
                    if resp_hex is not None and (not isinstance(resp_hex, str) or not re.match(r"^(?:[0-9a-fA-F]{2}){1,32}$", resp_hex)):
                        errors.append(f"capabilities.multiplayer.hostProbe.responsePrefixHex: must be 2..64 hex characters (got {resp_hex!r})")
                    tout = hprobe.get("timeoutMs")
                    if tout is not None and (isinstance(tout, bool) or not isinstance(tout, int) or not (100 <= tout <= 10000)):
                        errors.append(f"capabilities.multiplayer.hostProbe.timeoutMs: must be an integer between 100 and 10000 (got {tout!r})")

    declared_controller_types: list[str] | None = None
    controller_cap = capabilities.get("controller") if isinstance(capabilities, dict) else None
    deferred_sdl_swap_ref: str | None = None
    if isinstance(controller_cap, dict):
        raw_st = controller_cap.get("supportedTypes")
        if raw_st is None:
            declared_controller_types = list(DEFAULT_CONTROLLER_TYPES)
        elif not isinstance(raw_st, list) or not raw_st:
            errors.append("capabilities.controller.supportedTypes: must be a non-empty list")
        else:
            seen_st: set[str] = set()
            valid_st: list[str] = []
            for idx, ct in enumerate(raw_st):
                if ct not in VALID_CONTROLLER_TYPES:
                    errors.append(f"capabilities.controller.supportedTypes[{idx}]: unknown controller type {ct!r}")
                elif ct in seen_st:
                    errors.append(f"capabilities.controller.supportedTypes[{idx}]: duplicate controller type {ct!r}")
                else:
                    seen_st.add(ct)
                    valid_st.append(ct)
            declared_controller_types = valid_st
        def_layout = controller_cap.get("defaultLayout")
        if def_layout is not None:
            if def_layout != "auto" and def_layout not in VALID_CONTROLLER_TYPES:
                errors.append(f"capabilities.controller.defaultLayout: unknown layout {def_layout!r}")
            elif def_layout != "auto" and declared_controller_types is not None and def_layout not in declared_controller_types:
                errors.append(f"capabilities.controller.defaultLayout: {def_layout!r} is not in supportedTypes {declared_controller_types!r}")
        nc_style = controller_cap.get("nintendoConfirmStyle")
        if nc_style is not None and nc_style not in ("east", "south"):
            errors.append(f"capabilities.controller.nintendoConfirmStyle: must be 'east' or 'south', got {nc_style!r}")
        if "injectSdlGamecontrollerConfig" in controller_cap and not isinstance(controller_cap["injectSdlGamecontrollerConfig"], bool):
            errors.append("capabilities.controller.injectSdlGamecontrollerConfig: must be a boolean")
        swap_ref = controller_cap.get("sdlSwapAbxySetting")
        if swap_ref is not None:
            if not isinstance(swap_ref, str) or not swap_ref:
                errors.append("capabilities.controller.sdlSwapAbxySetting: must be a non-empty control id")
            else:
                deferred_sdl_swap_ref = swap_ref
        recomp_map = controller_cap.get("recomp")
        if isinstance(recomp_map, dict):
            for ctype_key, backend in recomp_map.items():
                if ctype_key not in VALID_CONTROLLER_TYPES:
                    errors.append(f"capabilities.controller.recomp: unknown controller type {ctype_key!r}")
                elif declared_controller_types is not None and ctype_key not in declared_controller_types:
                    errors.append(f"capabilities.controller.recomp.{ctype_key}: not in supportedTypes {declared_controller_types!r}")
                if backend not in VALID_CONTROLLER_BACKENDS:
                    errors.append(f"capabilities.controller.recomp.{ctype_key}: unknown backend {backend!r}")

    if "settingsSchema" in launcher and isinstance(launcher["settingsSchema"], dict):
        _check_migrations(launcher["settingsSchema"], errors)

    # First pass: collect tab and control IDs and validate individual definitions
    tabs = launcher.get("tabs") or []
    tab_ids: set[str] = set()
    section_ids: set[str] = set()
    control_ids: set[str] = set()
    control_types: dict[str, str] = {}
    deferred_predicates: list[tuple[Any, str]] = []
    deferred_control_refs: list[tuple[str, str]] = []
    if deferred_sdl_swap_ref is not None:
        deferred_control_refs.append((deferred_sdl_swap_ref, "capabilities.controller.sdlSwapAbxySetting"))
    deferred_rebind_refs: list[tuple[str, str]] = []
    deferred_slot_refs: list[tuple[str, str]] = []
    product_links: dict[str, Any] = product.get("links") if isinstance(product, dict) and isinstance(product.get("links"), dict) else {}

    for tidx, tab in enumerate(tabs):
        tloc = f"tabs[{tidx}]"
        if not isinstance(tab, dict):
            errors.append(f"{tloc}: tab must be an object")
            continue
        tid = tab.get("id")
        if not isinstance(tid, str) or not tid:
            errors.append(f"{tloc}: missing tab id")
        elif tid in tab_ids:
            errors.append(f"{tloc}: duplicate tab id {tid!r}")
        else:
            tab_ids.add(tid)
        if tab.get("kind") == "multiplayer":
            mp_check = capabilities.get("multiplayer") if isinstance(capabilities, dict) else None
            if not (isinstance(mp_check, dict) and mp_check.get("enabled") is True):
                errors.append(f"{tloc}: tab kind 'multiplayer' requires capabilities.multiplayer.enabled to be true")
        tab_title = _resolve_string(tab.get("titleKey", ""), f"{tloc}.titleKey", strings, std_strings, False, errors)
        _check_platform_filter(tab, tloc, tab_title, "Tab", errors, diffs)
        _check_envs(tab, tloc, errors)
        if "visibleWhen" in tab:
            deferred_predicates.append((tab["visibleWhen"], f"{tloc}.visibleWhen"))

        for sidx, section in enumerate(tab.get("sections") or []):
            sloc = f"{tloc}.sections[{sidx}]"
            if not isinstance(section, dict):
                errors.append(f"{sloc}: section must be an object")
                continue
            sid = section.get("id")
            if not isinstance(sid, str) or not sid:
                errors.append(f"{sloc}: missing section id")
            elif sid in section_ids:
                errors.append(f"{sloc}: duplicate section id {sid!r}")
            else:
                section_ids.add(sid)
            sec_title = _resolve_string(section.get("titleKey", ""), f"{sloc}.titleKey", strings, std_strings, False, errors)
            if "subtitleKey" in section:
                _resolve_string(section["subtitleKey"], f"{sloc}.subtitleKey", strings, std_strings, False, errors)
            _check_platform_filter(section, sloc, f"{tab_title} / {sec_title}", "Section", errors, diffs)
            _check_envs(section, sloc, errors)
            if "visibleWhen" in section:
                deferred_predicates.append((section["visibleWhen"], f"{sloc}.visibleWhen"))
            if "collapsible" in section and not isinstance(section["collapsible"], bool):
                errors.append(f"{sloc}.collapsible: must be a boolean")
            if "defaultCollapsed" in section:
                if not isinstance(section["defaultCollapsed"], bool):
                    errors.append(f"{sloc}.defaultCollapsed: must be a boolean")
                elif section["defaultCollapsed"] and not section.get("collapsible"):
                    errors.append(f"{sloc}.defaultCollapsed: requires collapsible=true")

            for cidx, ctrl in enumerate(section.get("controls") or []):
                cloc = f"{sloc}.controls[{cidx}]"
                if not isinstance(ctrl, dict):
                    errors.append(f"{cloc}: control must be an object")
                    continue
                cid = ctrl.get("id")
                if not isinstance(cid, str) or not cid:
                    errors.append(f"{cloc}: missing control id")
                elif cid in control_ids:
                    errors.append(f"{cloc}: duplicate control id {cid!r}")
                else:
                    control_ids.add(cid)

                use_id = ctrl.get("use")
                merged: dict[str, Any] = {}
                allow_std_fallback = False
                if use_id is not None:
                    if use_id not in std_controls:
                        errors.append(f"{cloc}: unknown std.* control {use_id!r}")
                        continue
                    preset = std_controls[use_id]
                    if "type" in ctrl and ctrl["type"] != preset["type"]:
                        errors.append(
                            f"{cloc}: cannot override type of {use_id} ({preset['type']!r} -> {ctrl['type']!r})"
                        )
                    for key in ctrl:
                        if key in ("id", "use", "bind", "bindByPlatform", "type"):
                            continue
                        if key not in overridable:
                            errors.append(f"{cloc}: field {key!r} is not overridable on {use_id}")
                    merged = dict(preset)
                    merged.update(ctrl)
                    merged["type"] = preset["type"]
                    allow_std_fallback = True
                    if preset.get("requiresBind") and "bind" not in ctrl and "bindByPlatform" not in ctrl:
                        errors.append(f"{cloc}: {use_id} requires a bind definition")
                else:
                    merged = dict(ctrl)
                    if merged.get("type") not in CONTROL_TYPES:
                        errors.append(f"{cloc}: invalid or missing control type {merged.get('type')!r}")
                    if "titleKey" not in merged:
                        errors.append(f"{cloc}: custom control requires titleKey")

                ctype = merged.get("type", "")
                title_key = merged.get("titleKey", "")
                ctrl_title = _resolve_string(
                    title_key,
                    f"{cloc}.titleKey",
                    strings,
                    std_strings,
                    allow_std_fallback,
                    errors,
                )
                for opt_key in ("subtitleKey", "unitKey", "placeholderKey", "buttonLabelKey"):
                    if opt_key in merged:
                        _resolve_string(
                            merged[opt_key],
                            f"{cloc}.{opt_key}",
                            strings,
                            std_strings,
                            allow_std_fallback,
                            errors,
                        )

                if ctype == "action_row" and merged.get("builtinAction") == "open_link":
                    link_key = merged.get("linkKey")
                    link_val = product_links.get(link_key) if isinstance(link_key, str) else None
                    if not isinstance(link_val, str) or not link_val.startswith("https://"):
                        errors.append(f"{cloc}.linkKey: {link_key!r} must reference an https:// URL in product.links")

                if ctype == "subtitle_preview":
                    sp = merged.get("subtitlePreview")
                    if not isinstance(sp, dict):
                        errors.append(f"{cloc}: subtitle_preview requires a subtitlePreview object")
                    else:
                        _resolve_string(sp.get("speakerKey", ""), f"{cloc}.subtitlePreview.speakerKey", strings, std_strings, False, errors)
                        _resolve_string(sp.get("sampleKey", ""), f"{cloc}.subtitlePreview.sampleKey", strings, std_strings, False, errors)
                        for ref_field in ("enabledControlId", "colorControlId", "colorPresetControlId", "sizeControlId", "backgroundControlId"):
                            ref_id = sp.get(ref_field)
                            if isinstance(ref_id, str) and ref_id:
                                deferred_control_refs.append((ref_id, f"{cloc}.subtitlePreview.{ref_field}"))

                if ctype == "radial_wheel_preview":
                    bref = merged.get("bindingControlId")
                    if isinstance(bref, str) and bref:
                        deferred_control_refs.append((bref, f"{cloc}.bindingControlId"))

                if ctype == "controller_diagram":
                    bref = merged.get("bindingControlId")
                    if isinstance(bref, str) and bref:
                        deferred_control_refs.append((bref, f"{cloc}.bindingControlId"))
                    rref = merged.get("rebindControlId")
                    if isinstance(rref, str) and rref:
                        deferred_rebind_refs.append((rref, f"{cloc}.rebindControlId"))
                    c_st = merged.get("supportedTypes")
                    if c_st is not None:
                        if not isinstance(c_st, list) or not c_st:
                            errors.append(f"{cloc}.supportedTypes: must be a non-empty list")
                        else:
                            seen_cst: set[str] = set()
                            for idx, ct in enumerate(c_st):
                                if ct not in VALID_CONTROLLER_TYPES:
                                    errors.append(f"{cloc}.supportedTypes[{idx}]: unknown controller type {ct!r}")
                                elif ct in seen_cst:
                                    errors.append(f"{cloc}.supportedTypes[{idx}]: duplicate controller type {ct!r}")
                                else:
                                    seen_cst.add(ct)
                                    if declared_controller_types is not None and ct not in declared_controller_types:
                                        errors.append(
                                            f"{cloc}.supportedTypes[{idx}]: {ct!r} is not in capabilities.controller.supportedTypes {declared_controller_types!r}"
                                        )
                    slot_controls = merged.get("slotControls")
                    if slot_controls is not None:
                        if not isinstance(slot_controls, dict):
                            errors.append(f"{cloc}.slotControls: must be an object")
                        else:
                            for slot_key, ref_id in slot_controls.items():
                                if slot_key not in VALID_DIAGRAM_SLOT_KEYS:
                                    errors.append(f"{cloc}.slotControls.{slot_key}: unknown slot key {slot_key!r}")
                                if not isinstance(ref_id, str) or not ref_id:
                                    errors.append(f"{cloc}.slotControls.{slot_key}: control id must be a non-empty string")
                                else:
                                    deferred_slot_refs.append((ref_id, f"{cloc}.slotControls.{slot_key}"))
                    extra_hints = merged.get("extraHints")
                    if extra_hints is not None:
                        if not isinstance(extra_hints, list):
                            errors.append(f"{cloc}.extraHints: must be a list")
                        else:
                            for hidx, hint in enumerate(extra_hints):
                                hloc = f"{cloc}.extraHints[{hidx}]"
                                if not isinstance(hint, dict):
                                    errors.append(f"{hloc}: hint must be an object")
                                    continue
                                _resolve_string(
                                    hint.get("templateKey", ""),
                                    f"{hloc}.templateKey",
                                    strings,
                                    std_strings,
                                    allow_std_fallback,
                                    errors,
                                )
                                h_layouts = hint.get("layouts")
                                if h_layouts is not None:
                                    if not isinstance(h_layouts, list) or not h_layouts:
                                        errors.append(f"{hloc}.layouts: must be a non-empty list")
                                    else:
                                        seen_hl: set[str] = set()
                                        for lidx, lt in enumerate(h_layouts):
                                            if lt not in VALID_CONTROLLER_TYPES:
                                                errors.append(f"{hloc}.layouts[{lidx}]: unknown controller type {lt!r}")
                                            elif lt in seen_hl:
                                                errors.append(f"{hloc}.layouts[{lidx}]: duplicate controller type {lt!r}")
                                            else:
                                                seen_hl.add(lt)
                                if "visibleWhen" in hint:
                                    deferred_predicates.append((hint["visibleWhen"], f"{hloc}.visibleWhen"))
                                h_vars = hint.get("vars")
                                if h_vars is not None:
                                    if not isinstance(h_vars, dict):
                                        errors.append(f"{hloc}.vars: must be an object")
                                    else:
                                        for vname, vref in h_vars.items():
                                            if not isinstance(vref, str) or not vref:
                                                errors.append(f"{hloc}.vars.{vname}: control id must be a non-empty string")
                                            else:
                                                deferred_control_refs.append((vref, f"{hloc}.vars.{vname}"))

                for mod_flag in ("detailsPane", "showConflicts", "allowZipDrop"):
                    if mod_flag in merged:
                        if not isinstance(merged[mod_flag], bool):
                            errors.append(f"{cloc}.{mod_flag}: must be a boolean")
                        elif ctype != "ordered_list":
                            errors.append(f"{cloc}.{mod_flag}: only supported on ordered_list controls (got {ctype!r})")
                if merged.get("allowZipDrop") is True and not (
                    isinstance(mods_cap, dict) and mods_cap.get("allowZipImport") is True
                ):
                    errors.append(f"{cloc}.allowZipDrop: requires capabilities.mods.allowZipImport to be true")

                if isinstance(cid, str) and cid:
                    control_types[cid] = ctype

                _check_platform_filter(merged, cloc, ctrl_title, "Control", errors, diffs)
                _check_envs(merged, cloc, errors)
                _check_bounds_and_choices(
                    merged,
                    cloc,
                    ctype,
                    errors,
                    strings,
                    std_strings,
                    allow_std_fallback,
                    diffs,
                    ctrl_title,
                )

                # Security check: secret controls cannot bind to plaintext persistent files or registry
                bindings_to_check: list[tuple[str, Any]] = []
                if isinstance(ctrl.get("bind"), dict):
                    bindings_to_check.append((f"{cloc}", ctrl.get("bind")))
                if isinstance(ctrl.get("bindByPlatform"), dict):
                    for bp, bval in ctrl["bindByPlatform"].items():
                        if isinstance(bval, dict):
                            bindings_to_check.append((f"{cloc}.bindByPlatform.{bp}", bval))
                valid_ini_bases = ("game_dir", "data_dir", "documents", "appdata_roaming", "appdata_local", "user_config", "saved_games")
                for bloc, bind in bindings_to_check:
                    driver = bind.get("driver")
                    if driver == "ini":
                        base = bind.get("base", "game_dir")
                        if base not in valid_ini_bases:
                            errors.append(f"{bloc}.base: invalid ini base {base!r}")
                        ini_file = bind.get("file")
                        if not isinstance(ini_file, str) or not ini_file or ini_file.startswith(("/", "\\")) or "\x00" in ini_file or re.match(r"^[A-Za-z]:", ini_file) or re.search(r"(?:^|[\\/])\.\.(?:[\\/]|$)", ini_file):
                            errors.append(f"{bloc}.file: unsafe or empty ini file path {ini_file!r}")
                    if ctype == "secret":
                        if driver == "ini":
                            errors.append(f"{bloc}: secret control cannot bind to plaintext ini driver")
                        elif driver == "registry":
                            errors.append(f"{bloc}: secret control cannot bind to plaintext registry driver")
                        elif driver == "launch_plan":
                            errors.append(
                                f"{bloc}: secret control cannot bind to launch_plan CLI args or env vars; use adapter"
                            )
                        elif driver == "launcher_json" and not bind.get("ephemeral"):
                            errors.append(
                                f"{bloc}: secret control cannot bind to persistent launcher_json; use adapter or ephemeral=true"
                            )

                if "visibleWhen" in merged:
                    deferred_predicates.append((merged["visibleWhen"], f"{cloc}.visibleWhen"))
                if "enabledWhen" in merged:
                    deferred_predicates.append((merged["enabledWhen"], f"{cloc}.enabledWhen"))

    # Home rows validation
    home = launcher.get("home") or {}
    if isinstance(home, dict):
        launch_btn = home.get("launchButton") or {}
        if isinstance(launch_btn, dict):
            _resolve_string(launch_btn.get("titleKey", ""), "home.launchButton.titleKey", strings, std_strings, False, errors)
            if "subtitleKey" in launch_btn:
                _resolve_string(launch_btn["subtitleKey"], "home.launchButton.subtitleKey", strings, std_strings, False, errors)
        row_ids: set[str] = set()
        for ridx, row in enumerate(home.get("rows") or []):
            rloc = f"home.rows[{ridx}]"
            if not isinstance(row, dict):
                errors.append(f"{rloc}: row must be an object")
                continue
            rid = row.get("id")
            if not isinstance(rid, str) or not rid:
                errors.append(f"{rloc}: missing row id")
            elif rid in row_ids:
                errors.append(f"{rloc}: duplicate row id {rid!r}")
            else:
                row_ids.add(rid)
            rtitle = _resolve_string(row.get("titleKey", ""), f"{rloc}.titleKey", strings, std_strings, False, errors)
            for opt_key in ("subtitleKey", "badgeKey"):
                if opt_key in row:
                    _resolve_string(row[opt_key], f"{rloc}.{opt_key}", strings, std_strings, False, errors)
            _check_platform_filter(row, rloc, f"Home: {rtitle}", "Home Row", errors, diffs)
            _check_envs(row, rloc, errors)
            action = row.get("action") or {}
            if action.get("kind") == "open_tab" and action.get("target") not in tab_ids:
                errors.append(f"{rloc}: open_tab references unknown tab {action.get('target')!r}")
            if action.get("kind") == "launch_mode":
                declared_modes = set(home.get("launchModes") or [])
                if action.get("target") not in declared_modes:
                    errors.append(f"{rloc}: launch_mode references undeclared mode {action.get('target')!r}")
            if "visibleWhen" in row:
                deferred_predicates.append((row["visibleWhen"], f"{rloc}.visibleWhen"))
            if "enabledWhen" in row:
                deferred_predicates.append((row["enabledWhen"], f"{rloc}.enabledWhen"))

    for pred, ploc in deferred_predicates:
        _check_predicate(pred, ploc, control_ids, errors)
    for ref_id, rloc in deferred_control_refs:
        if ref_id not in control_ids:
            errors.append(f"{rloc}: references unknown control {ref_id!r}")
    for ref_id, rloc in deferred_rebind_refs:
        if ref_id not in control_ids:
            errors.append(f"{rloc}: references unknown control {ref_id!r}")
        elif control_types.get(ref_id) != "rebind_table":
            errors.append(f"{rloc}: must reference a rebind_table control (got {control_types.get(ref_id)!r})")
    for ref_id, rloc in deferred_slot_refs:
        if ref_id not in control_ids:
            errors.append(f"{rloc}: references unknown control {ref_id!r}")
        elif control_types.get(ref_id) not in ("choice", "segmented"):
            errors.append(f"{rloc}: must reference a choice or segmented control (got {control_types.get(ref_id)!r})")
    if deferred_sdl_swap_ref is not None and deferred_sdl_swap_ref in control_ids:
        if control_types.get(deferred_sdl_swap_ref) != "toggle":
            errors.append(
                f"capabilities.controller.sdlSwapAbxySetting: must reference a toggle control (got {control_types.get(deferred_sdl_swap_ref)!r})"
            )

    hosting_file = launcher.get("hostingOptionsFile")
    if hosting_file:
        hosting_path = _safe_relative_path(game_dir, hosting_file, "hostingOptionsFile", errors)
        if hosting_path is not None:
            if not hosting_path.is_file():
                errors.append(f"Missing hostingOptionsFile {hosting_path}")
            else:
                _check_hosting(hosting_path, schemas_dir, strings, std_strings, errors, diffs)

    lock_path = game_dir / "psylaunch.lock.json"
    if lock_path.is_file():
        _check_lockfile(lock_path, schemas_dir, errors)

    return errors, diffs, product_name


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_dir", type=Path, help="Directory containing launcher.json and strings.json")
    parser.add_argument("--std-catalog", type=Path, default=DEFAULT_STD_PATH)
    parser.add_argument("--schemas-dir", type=Path, default=DEFAULT_SCHEMAS_DIR)
    parser.add_argument("--write-platform-docs", type=Path, default=None)
    parser.add_argument("--check-platform-docs", type=Path, default=None)
    args = parser.parse_args(argv)

    errors, diffs, product_name = lint_game_dir(args.game_dir, args.std_catalog, args.schemas_dir)
    platform_md = render_platform_docs(product_name, diffs)

    if args.write_platform_docs and not errors:
        args.write_platform_docs.write_text(platform_md, encoding="utf-8")

    if args.check_platform_docs:
        if not args.check_platform_docs.is_file():
            errors.append(f"Missing platform docs file {args.check_platform_docs}")
        else:
            actual = args.check_platform_docs.read_text(encoding="utf-8")
            if actual != platform_md:
                errors.append(
                    f"{args.check_platform_docs} is out of date; regenerate with --write-platform-docs"
                )

    for err in errors:
        print(f"FAIL {err}")
    if not errors:
        print(f"OK {args.game_dir}: manifest valid ({len(diffs)} platform-filtered entries)")

    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as out:
            out.write(f"## Gate 1 Manifest Lint: `{args.game_dir}`\n\n")
            if errors:
                out.write("Errors:\n" + "\n".join(f"- `{e}`" for e in errors) + "\n\n")
            else:
                out.write(platform_md + "\n")

    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
