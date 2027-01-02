"""Manifest loader, std.* control resolver, platform filter, and predicate evaluator."""
from __future__ import annotations

import json
import os
import re
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable

RELATIVE_PATH_RE = re.compile(r"^(?!/)(?![A-Za-z]:)(?!.*\\)(?!.*(?:^|/)\.\.(?:/|$))[A-Za-z0-9._/-]+$")
DEFAULT_STD_PATH = Path(__file__).resolve().parents[3] / "core" / "std_controls.json"


class ManifestError(ValueError):
    """Raised when a manifest file or relative path reference is invalid."""


def resolve_safe_path(base_dir: Path, rel_path: str, field_name: str = "path") -> Path:
    """Resolve a relative POSIX-style path strictly inside base_dir."""
    if not isinstance(rel_path, str) or not rel_path or not RELATIVE_PATH_RE.match(rel_path):
        raise ManifestError(f"{field_name}: {rel_path!r} must be a safe relative path")
    root = base_dir.resolve()
    target = (root / rel_path).resolve()
    if not target.is_relative_to(root):
        raise ManifestError(f"{field_name}: {rel_path!r} escapes {root}")
    return target


def _matches_context(item: dict[str, Any], platform: str, environment: str) -> bool:
    platforms = item.get("platforms")
    if platforms is not None and platform not in platforms:
        return False
    envs = item.get("environments")
    if envs is not None and environment not in envs:
        return False
    return True


def _string_entry(
    key: str,
    strings: dict[str, Any],
    std_strings: dict[str, Any],
    allow_std_fallback: bool,
) -> tuple[str, list[str]]:
    raw = strings.get(key)
    if raw is None and allow_std_fallback:
        raw = std_strings.get(key)
    if isinstance(raw, str):
        return raw, []
    if isinstance(raw, dict):
        text = str(raw.get("text") or "")
        kws = [str(k) for k in raw.get("keywords") or [] if isinstance(k, str) and k]
        return text, kws
    return key, []


@dataclass(frozen=True)
class ChoiceOption:
    value: Any
    label: str


@dataclass(frozen=True)
class ControlSpec:
    id: str
    type: str
    title: str
    subtitle: str
    keywords: tuple[str, ...]
    default: Any
    min_value: float | None
    max_value: float | None
    step: float | None
    choices: tuple[ChoiceOption, ...]
    dynamic_source: str | None
    bind: dict[str, Any] | None
    visible_when: dict[str, Any] | None
    enabled_when: dict[str, Any] | None
    builtin_action: str | None
    action_id: str | None
    unit: str
    placeholder: str = ""
    button_label: str = ""
    picker_mode: str = ""
    actions: tuple[RebindActionSpec, ...] = ()
    presets: tuple[RebindPresetSpec, ...] = ()
    binding_control_id: str | None = None
    rebind_control_id: str | None = None
    supported_types: tuple[str, ...] = ()
    callouts: dict[str, str] = field(default_factory=dict)
    slot_controls: dict[str, str] = field(default_factory=dict)
    extra_hints: tuple[DiagramHintSpec, ...] = ()
    link_key: str | None = None
    subtitle_preview: dict[str, str] | None = None
    details_pane: bool = False
    show_conflicts: bool = False
    allow_zip_drop: bool = False


@dataclass(frozen=True)
class DiagramHintSpec:
    template: str
    layouts: tuple[str, ...] = ()
    visible_when: dict[str, Any] | None = None
    vars: dict[str, str] = field(default_factory=dict)


@dataclass(frozen=True)
class RebindActionSpec:
    id: str
    label: str
    group: str = "default"
    allowed_devices: tuple[str, ...] = ("keyboard", "mouse", "wheel")
    default_bindings: dict[str, str] = field(default_factory=dict)
    allow_empty: bool = True


@dataclass(frozen=True)
class RebindPresetSpec:
    id: str
    label: str
    bindings: dict[str, dict[str, str]] = field(default_factory=dict)


@dataclass(frozen=True)
class SectionSpec:
    id: str
    title: str
    subtitle: str
    visible_when: dict[str, Any] | None
    controls: tuple[ControlSpec, ...]
    collapsible: bool = False
    default_collapsed: bool = False


@dataclass(frozen=True)
class TabSpec:
    id: str
    title: str
    kind: str
    icon: str
    restore_defaults: bool
    visible_when: dict[str, Any] | None
    sections: tuple[SectionSpec, ...]


@dataclass(frozen=True)
class HomeRowSpec:
    id: str
    title: str
    subtitle: str
    badge: str
    icon: str
    dynamic_badge: str | None
    action_kind: str
    action_target: str
    visible_when: dict[str, Any] | None
    enabled_when: dict[str, Any] | None


@dataclass(frozen=True)
class HomeSpec:
    launch_title: str
    launch_subtitle: str
    rows: tuple[HomeRowSpec, ...]


@dataclass(frozen=True)
class HostingSessionFields:
    show_room_name: bool = True
    show_visibility: bool = True
    show_room_code: bool = True
    show_password: bool = True
    show_port: bool = True
    show_save_slot: bool = True
    show_lan_address: bool = False
    default_port: int = 27777


@dataclass(frozen=True)
class HostingGroupSpec:
    id: str
    title_key: str
    title: str
    use_mode_title: bool = False


@dataclass(frozen=True)
class HostingModeSpec:
    id: str
    name: str
    help: str
    picks_world: bool
    world_visible_when_rule: str = ""
    world_visible_when_equals: Any = None


@dataclass(frozen=True)
class HostingWorldSpec:
    id: str
    name: str
    group_key: str


@dataclass(frozen=True)
class HostingRuleSpec:
    key: str
    label: str
    help: str
    group_key: str
    type: str
    default: Any
    min_value: float | None
    max_value: float | None
    step: float | None
    whole: bool
    choices: tuple[ChoiceOption, ...]
    modes: tuple[str, ...]
    mode_defaults: dict[str, Any] = field(default_factory=dict)


@dataclass(frozen=True)
class HostingSpec:
    groups: tuple[HostingGroupSpec, ...]
    modes: tuple[HostingModeSpec, ...]
    worlds: tuple[HostingWorldSpec, ...]
    rules: tuple[HostingRuleSpec, ...]
    session_fields: HostingSessionFields = field(default_factory=HostingSessionFields)


@dataclass(frozen=True)
class RadialWheelTheme:
    sector_background: str = "#14161A"
    sector_alpha: float = 0.88
    selected_background: str = "#2A2E36"
    selected_alpha: float = 0.94
    border: str = "#3C4048"
    selected_border: str = "#FFFFFF"
    selected_border_width: float = 2.0
    icon: str = "#F2F2F5"
    selected_icon: str = "#FFFFFF"
    diameter_viewport_ratio: float = 0.58
    min_diameter: float = 280.0
    max_diameter: float = 720.0
    inner_radius_ratio: float = 0.34
    slot_count: int = 8
    deadzone: float = 0.5


def _valid_hex_rgb(raw: Any, fallback: str) -> str:
    if isinstance(raw, str):
        s = raw.strip()
        if len(s) == 7 and s[0] == "#" and all(c in "0123456789abcdefABCDEF" for c in s[1:]):
            return s.upper()
    return fallback


def _clamped_num(raw: Any, fallback: float, lo: float, hi: float) -> float:
    if isinstance(raw, (int, float)) and not isinstance(raw, bool):
        return max(lo, min(hi, float(raw)))
    return fallback


def _load_radial_wheel_theme(manifest_root: Path, std_catalog_path: Path) -> RadialWheelTheme:
    candidates = [
        manifest_root / "theme_tokens.json",
        manifest_root / "core" / "theme_tokens.json",
        std_catalog_path.parent / "theme_tokens.json",
    ]
    raw_block: dict[str, Any] | None = None
    for cand in candidates:
        if cand.is_file():
            try:
                doc = _load_json_file(cand)
                if isinstance(doc, dict) and isinstance(doc.get("radialWheel"), dict):
                    raw_block = doc["radialWheel"]
                    break
            except Exception:
                continue
    if raw_block is None:
        return RadialWheelTheme()
    d = RadialWheelTheme()
    min_d = _clamped_num(raw_block.get("minDiameter"), d.min_diameter, 120.0, 1200.0)
    max_d = _clamped_num(raw_block.get("maxDiameter"), d.max_diameter, min_d, 2000.0)
    return RadialWheelTheme(
        sector_background=_valid_hex_rgb(raw_block.get("sectorBackground"), d.sector_background),
        sector_alpha=_clamped_num(raw_block.get("sectorAlpha"), d.sector_alpha, 0.0, 1.0),
        selected_background=_valid_hex_rgb(raw_block.get("selectedBackground"), d.selected_background),
        selected_alpha=_clamped_num(raw_block.get("selectedAlpha"), d.selected_alpha, 0.0, 1.0),
        border=_valid_hex_rgb(raw_block.get("border"), d.border),
        selected_border=_valid_hex_rgb(raw_block.get("selectedBorder"), d.selected_border),
        selected_border_width=_clamped_num(raw_block.get("selectedBorderWidth"), d.selected_border_width, 1.0, 8.0),
        icon=_valid_hex_rgb(raw_block.get("icon"), d.icon),
        selected_icon=_valid_hex_rgb(raw_block.get("selectedIcon"), d.selected_icon),
        diameter_viewport_ratio=_clamped_num(raw_block.get("diameterViewportRatio"), d.diameter_viewport_ratio, 0.2, 0.95),
        min_diameter=min_d,
        max_diameter=max_d,
        inner_radius_ratio=_clamped_num(raw_block.get("innerRadiusRatio"), d.inner_radius_ratio, 0.1, 0.75),
        slot_count=int(round(_clamped_num(raw_block.get("slotCount"), float(d.slot_count), 2.0, 16.0))),
        deadzone=_clamped_num(raw_block.get("deadzone"), d.deadzone, 0.1, 0.95),
    )


@dataclass(frozen=True)
class ResolvedManifest:
    manifest_dir: Path
    platform: str
    environment: str
    product: dict[str, Any]
    capabilities: dict[str, Any]
    settings_schema: dict[str, Any]
    adapter: dict[str, Any] | None
    tabs: tuple[TabSpec, ...]
    controls_by_id: dict[str, ControlSpec] = field(default_factory=dict)
    hosting_options: dict[str, Any] | None = None
    ui_strings: dict[str, str] = field(default_factory=dict)
    product_name: str = ""
    product_eyebrow: str = ""
    product_subtitle: str = ""
    product_version: str = ""
    product_icon_path: Path | None = None
    editions: dict[str, str] = field(default_factory=dict)
    home: HomeSpec = field(default_factory=lambda: HomeSpec(launch_title="", launch_subtitle="", rows=()))
    hosting: HostingSpec | None = None
    controller_prompts: tuple[ChoiceOption, ...] = ()
    product_theme: dict[str, str] = field(default_factory=dict)
    locale: str = "en"
    available_locales: tuple[ChoiceOption, ...] = ()
    supported_controller_types: tuple[str, ...] = ("xbox", "playstation")
    controller_default_layout: str = "auto"
    nintendo_confirm_east: bool = True
    radial_wheel_theme: RadialWheelTheme = field(default_factory=RadialWheelTheme)
    installer_runtimes: tuple[ChoiceOption, ...] = ()

    def capability_enabled(self, name: str) -> bool:
        if name == "controller_xbox":
            return self.capability_enabled("controller") and "xbox" in self.supported_controller_types
        if name == "controller_playstation":
            return self.capability_enabled("controller") and "playstation" in self.supported_controller_types
        if name == "controller_nintendo":
            return self.capability_enabled("controller") and "nintendo" in self.supported_controller_types
        entry = self.capabilities.get(name)
        return isinstance(entry, dict) and bool(entry.get("enabled"))

    def _preparation_flag(self, field_name: str, action_id: str | None = None) -> bool:
        inst = self.capabilities.get("installer")
        recomp = self.capabilities.get("recomp")
        inst_d = inst if isinstance(inst, dict) else {}
        recomp_d = recomp if isinstance(recomp, dict) else {}
        aid = (action_id or "").strip()
        if aid == "prepare_recomp":
            val = recomp_d.get(field_name)
            return val if isinstance(val, bool) else True
        if aid == "prepare_install":
            val = inst_d.get(field_name)
            if isinstance(val, bool):
                return val
            if inst_d.get("enabled") is not True:
                rval = recomp_d.get(field_name)
                if isinstance(rval, bool):
                    return rval
            return True
        val = inst_d.get(field_name)
        if isinstance(val, bool):
            return val
        rval = recomp_d.get(field_name)
        if isinstance(rval, bool):
            return rval
        return True

    def preparation_supports_cancel(self, action_id: str | None = None) -> bool:
        return self._preparation_flag("supportsCancel", action_id)

    def preparation_supports_hide(self, action_id: str | None = None) -> bool:
        return self._preparation_flag("supportsHide", action_id)

    def tab_by_id(self, tab_id: str) -> TabSpec | None:
        for tab in self.tabs:
            if tab.id == tab_id:
                return tab
        return None


def _json_equals(a: Any, b: Any) -> bool:
    if isinstance(a, bool) or isinstance(b, bool):
        return isinstance(a, bool) and isinstance(b, bool) and a is b
    if isinstance(a, (int, float)) and isinstance(b, (int, float)):
        return abs(float(a) - float(b)) < 1e-9
    if isinstance(a, list) and isinstance(b, list):
        return len(a) == len(b) and all(_json_equals(x, y) for x, y in zip(a, b))
    if isinstance(a, dict) and isinstance(b, dict):
        return a.keys() == b.keys() and all(_json_equals(a[k], b[k]) for k in a)
    return type(a) is type(b) and a == b


def evaluate_predicate(
    pred: dict[str, Any] | None,
    get_setting: Callable[[str], Any],
    get_capability: Callable[[str], bool],
) -> bool:
    """Evaluate a manifest visibleWhen or enabledWhen predicate."""
    if pred is None:
        return True
    if "setting" in pred:
        actual = get_setting(str(pred["setting"]))
        if "equals" in pred and not _json_equals(actual, pred["equals"]):
            return False
        if "notEquals" in pred and _json_equals(actual, pred["notEquals"]):
            return False
        if "in" in pred and not any(_json_equals(actual, item) for item in pred["in"]):
            return False
        return True
    if "capability" in pred:
        return get_capability(str(pred["capability"])) == bool(pred.get("equals"))
    if "all" in pred:
        return all(evaluate_predicate(p, get_setting, get_capability) for p in pred["all"])
    if "any" in pred:
        return any(evaluate_predicate(p, get_setting, get_capability) for p in pred["any"])
    return True


def _load_json_file(path: Path) -> dict[str, Any]:
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError) as exc:
        raise ManifestError(f"{path}: failed to load JSON ({exc})") from exc
    if not isinstance(data, dict):
        raise ManifestError(f"{path}: root must be an object")
    return data


LOCALE_AUTONYMS: dict[str, str] = {
    "en": "English",
    "en-US": "English (US)",
    "en-GB": "English (UK)",
    "de": "Deutsch",
    "de-AT": "Deutsch (Österreich)",
    "de-DE": "Deutsch (Deutschland)",
    "es": "Español",
    "fr": "Français",
    "ja": "日本語",
    "cs": "Čeština",
    "it": "Italiano",
    "pt": "Português",
    "pt-BR": "Português (Brasil)",
    "zh": "中文",
    "ko": "한국어",
    "ru": "Русский",
    "pl": "Polski",
}


def detect_os_locale() -> str | None:
    for env_key in ("LC_ALL", "LC_MESSAGES", "LANG"):
        raw = os.environ.get(env_key) or ""
        if raw and raw.upper() not in ("C", "POSIX", "C.UTF-8"):
            tag = raw.split(".", 1)[0].split("@", 1)[0].replace("_", "-")
            if tag:
                return tag
    try:
        import locale as _locale

        loc = _locale.getlocale()[0]
        if loc and loc.upper() not in ("C", "POSIX"):
            return loc.split(".", 1)[0].replace("_", "-")
    except Exception:
        pass
    return None


def build_locale_candidates(requested: str | None, os_locale: str | None, default_locale: str) -> list[str]:
    eff = requested.strip() if isinstance(requested, str) and requested.strip() and requested.strip().lower() != "auto" else (os_locale or default_locale)
    eff = eff.replace("_", "-")
    out: list[str] = []
    parts = [p for p in eff.split("-") if p]
    for i in range(len(parts), 0, -1):
        cand = "-".join(parts[:i])
        if cand not in out:
            out.append(cand)
    if default_locale and default_locale not in out:
        out.append(default_locale)
    return out


def _merge_string_catalog(target: dict[str, Any], overlay: dict[str, Any], base: dict[str, Any]) -> None:
    for k, v in overlay.items():
        if not isinstance(k, str):
            continue
        base_entry = base.get(k)
        base_kws = list(base_entry.get("keywords") or []) if isinstance(base_entry, dict) else []
        if isinstance(v, str) and v:
            if base_kws:
                target[k] = {"text": v, "keywords": base_kws}
            else:
                target[k] = v
        elif isinstance(v, dict) and isinstance(v.get("text"), str) and v.get("text"):
            merged = dict(v)
            kws = [str(kw) for kw in (v.get("keywords") or []) if isinstance(kw, str) and kw]
            for bkw in base_kws:
                if bkw not in kws:
                    kws.append(bkw)
            if kws:
                merged["keywords"] = kws
            target[k] = merged


def load_manifest(
    manifest_dir: Path,
    platform: str = "linux",
    environment: str = "native",
    std_catalog_path: Path = DEFAULT_STD_PATH,
    locale: str | None = None,
) -> ResolvedManifest:
    """Load and resolve a game manifest set for the requested platform and environment."""
    manifest_root = manifest_dir.resolve()
    launcher = _load_json_file(manifest_root / "launcher.json")
    strings_rel = launcher.get("stringsFile") or "strings.json"
    strings_doc = _load_json_file(resolve_safe_path(manifest_root, strings_rel, "stringsFile"))
    base_strings = dict(strings_doc.get("strings") or {})
    strings = dict(base_strings)

    default_locale = str(launcher.get("defaultLocale") or strings_doc.get("locale") or "en")
    raw_locales = launcher.get("stringsLocales")
    strings_locales: dict[str, str] = {
        str(k): str(v)
        for k, v in (raw_locales.items() if isinstance(raw_locales, dict) else ())
        if isinstance(k, str) and isinstance(v, str) and v
    }

    std_doc = _load_json_file(std_catalog_path)
    std_controls = std_doc.get("controls") or {}
    base_std_strings = dict(std_doc.get("defaultStrings") or {})
    std_strings = dict(base_std_strings)
    std_ui_strings = dict(std_doc.get("uiStrings") or {})
    std_dynamic_choices = std_doc.get("dynamicChoices") or {}

    os_loc = detect_os_locale()
    candidates = build_locale_candidates(locale, os_loc, default_locale)
    core_locales_dir = std_catalog_path.parent / "locales"

    ui_strings: dict[str, str] = {}
    for k, v in std_ui_strings.items():
        if isinstance(k, str) and isinstance(v, str):
            ui_strings[k] = v

    resolved_locale = default_locale
    # Apply overlays from least specific to most specific (excluding default_locale base)
    for cand in reversed(candidates):
        if cand.lower() == default_locale.lower():
            continue
        core_loc_file = core_locales_dir / f"{cand}.json"
        if core_loc_file.is_file():
            core_loc_doc = _load_json_file(core_loc_file)
            core_loc_strings = core_loc_doc.get("strings") or {}
            _merge_string_catalog(std_strings, core_loc_strings, base_std_strings)
            for k, v in core_loc_strings.items():
                if isinstance(k, str) and k.startswith("ui."):
                    txt = v.get("text") if isinstance(v, dict) else v
                    if isinstance(txt, str) and txt:
                        ui_strings[k] = txt
            resolved_locale = cand
        loc_rel = next((v for lk, v in strings_locales.items() if lk.lower() == cand.lower()), None)
        if loc_rel:
            loc_doc = _load_json_file(resolve_safe_path(manifest_root, loc_rel, f"stringsLocales.{cand}"))
            _merge_string_catalog(strings, loc_doc.get("strings") or {}, base_strings)
            resolved_locale = cand

    for k, v in strings.items():
        if isinstance(k, str) and k.startswith("ui."):
            txt, _ = _string_entry(k, strings, {}, False)
            if txt:
                ui_strings[k] = txt

    avail_tags: list[str] = [default_locale]
    for lk in strings_locales.keys():
        if lk not in avail_tags:
            avail_tags.append(lk)
    if not strings_locales and core_locales_dir.is_dir():
        for p in sorted(core_locales_dir.glob("*.json")):
            if p.stem not in avail_tags:
                avail_tags.append(p.stem)
    available_locales = tuple(
        ChoiceOption(value=tag, label=LOCALE_AUTONYMS.get(tag, tag))
        for tag in avail_tags
    )

    product = dict(launcher.get("product") or {})
    product_icon_path: Path | None = None
    if "icon" in product and product["icon"]:
        product_icon_path = resolve_safe_path(manifest_root, str(product["icon"]), "product.icon")
    product_name = _string_entry(str(product.get("nameKey") or ""), strings, std_strings, False)[0] if product.get("nameKey") else ""
    product_eyebrow = _string_entry(str(product.get("eyebrowKey") or ""), strings, std_strings, False)[0] if product.get("eyebrowKey") else ""
    product_subtitle = _string_entry(str(product.get("subtitleKey") or ""), strings, std_strings, False)[0] if product.get("subtitleKey") else ""
    product_version = str(product.get("version") or "")

    capabilities = dict(launcher.get("capabilities") or {})
    editions: dict[str, str] = {}
    installer_cap = capabilities.get("installer")
    if isinstance(installer_cap, dict):
        for raw_ed in installer_cap.get("editions") or []:
            if isinstance(raw_ed, dict) and raw_ed.get("id") and raw_ed.get("labelKey"):
                ed_label, _ = _string_entry(str(raw_ed["labelKey"]), strings, std_strings, False)
                editions[str(raw_ed["id"])] = ed_label

    settings_schema = dict(launcher.get("settingsSchema") or {"version": 1, "storeFile": "settings.json"})
    adapter = dict(launcher["adapter"]) if isinstance(launcher.get("adapter"), dict) else None

    raw_home = launcher.get("home") or {}
    raw_launch = raw_home.get("launchButton") or {}
    launch_title = _string_entry(str(raw_launch.get("titleKey") or ""), strings, std_strings, False)[0] if raw_launch.get("titleKey") else ""
    launch_subtitle = _string_entry(str(raw_launch.get("subtitleKey") or ""), strings, std_strings, False)[0] if raw_launch.get("subtitleKey") else ""
    home_rows: list[HomeRowSpec] = []
    for raw_row in raw_home.get("rows") or []:
        if not isinstance(raw_row, dict) or not _matches_context(raw_row, platform, environment):
            continue
        r_title, _ = _string_entry(str(raw_row.get("titleKey") or ""), strings, std_strings, False)
        r_sub = _string_entry(str(raw_row["subtitleKey"]), strings, std_strings, False)[0] if raw_row.get("subtitleKey") else ""
        r_badge = _string_entry(str(raw_row["badgeKey"]), strings, std_strings, False)[0] if raw_row.get("badgeKey") else ""
        action = raw_row.get("action") or {}
        home_rows.append(
            HomeRowSpec(
                id=str(raw_row.get("id") or ""),
                title=r_title,
                subtitle=r_sub,
                badge=r_badge,
                icon=str(raw_row.get("icon") or ""),
                dynamic_badge=raw_row.get("dynamicBadge"),
                action_kind=str(action.get("kind") or ""),
                action_target=str(action.get("target") or ""),
                visible_when=raw_row.get("visibleWhen"),
                enabled_when=raw_row.get("enabledWhen"),
            )
        )
    home_spec = HomeSpec(launch_title=launch_title, launch_subtitle=launch_subtitle, rows=tuple(home_rows))

    hosting_options: dict[str, Any] | None = None
    hosting_spec: HostingSpec | None = None
    hosting_rel = launcher.get("hostingOptionsFile")
    if hosting_rel:
        hosting_options = _load_json_file(resolve_safe_path(manifest_root, hosting_rel, "hostingOptionsFile"))
        raw_sf = hosting_options.get("sessionFields") if isinstance(hosting_options.get("sessionFields"), dict) else {}
        def_port = raw_sf.get("defaultPort")
        sf = HostingSessionFields(
            show_room_name=bool(raw_sf.get("showRoomName", True)),
            show_visibility=bool(raw_sf.get("showVisibility", True)),
            show_room_code=bool(raw_sf.get("showRoomCode", True)),
            show_password=bool(raw_sf.get("showPassword", True)),
            show_port=bool(raw_sf.get("showPort", True)),
            show_save_slot=bool(raw_sf.get("showSaveSlot", True)),
            show_lan_address=bool(raw_sf.get("showLanAddress", False)),
            default_port=int(def_port) if isinstance(def_port, int) and not isinstance(def_port, bool) and 1 <= def_port <= 65535 else 27777,
        )
        h_groups: list[HostingGroupSpec] = []
        for g in hosting_options.get("groups") or []:
            if isinstance(g, dict):
                g_tk = str(g.get("titleKey") or "")
                g_title, _ = _string_entry(g_tk, strings, std_strings, False)
                h_groups.append(
                    HostingGroupSpec(
                        id=str(g.get("id") or ""),
                        title_key=g_tk,
                        title=g_title,
                        use_mode_title=bool(g.get("useModeTitle", False)),
                    )
                )
        h_modes: list[HostingModeSpec] = []
        for m in hosting_options.get("modes") or []:
            if isinstance(m, dict):
                m_name, _ = _string_entry(str(m.get("nameKey") or ""), strings, std_strings, False)
                m_help = _string_entry(str(m["helpKey"]), strings, std_strings, False)[0] if m.get("helpKey") else ""
                wvw = m.get("worldVisibleWhen") if isinstance(m.get("worldVisibleWhen"), dict) else {}
                h_modes.append(
                    HostingModeSpec(
                        id=str(m.get("id") or ""),
                        name=m_name,
                        help=m_help,
                        picks_world=bool(m.get("picksWorld", False)),
                        world_visible_when_rule=str(wvw.get("rule") or ""),
                        world_visible_when_equals=wvw.get("equals"),
                    )
                )
        h_worlds: list[HostingWorldSpec] = []
        for w in hosting_options.get("worlds") or []:
            if isinstance(w, dict):
                w_name, _ = _string_entry(str(w.get("nameKey") or ""), strings, std_strings, False)
                h_worlds.append(
                    HostingWorldSpec(
                        id=str(w.get("id") or ""),
                        name=w_name,
                        group_key=str(w.get("groupKey") or ""),
                    )
                )
        h_rules: list[HostingRuleSpec] = []
        for r in hosting_options.get("rules") or []:
            if not isinstance(r, dict) or not _matches_context(r, platform, environment):
                continue
            r_label, _ = _string_entry(str(r.get("labelKey") or ""), strings, std_strings, False)
            r_help = _string_entry(str(r["helpKey"]), strings, std_strings, False)[0] if r.get("helpKey") else ""
            r_choices: list[ChoiceOption] = []
            for opt in r.get("choices") or []:
                if not isinstance(opt, dict) or not _matches_context(opt, platform, environment):
                    continue
                olabel, _ = _string_entry(str(opt.get("labelKey") or ""), strings, std_strings, False)
                r_choices.append(ChoiceOption(value=opt.get("value"), label=olabel))
            raw_md = r.get("modeDefaults")
            m_defs = {str(k): v for k, v in raw_md.items()} if isinstance(raw_md, dict) else {}
            h_rules.append(
                HostingRuleSpec(
                    key=str(r.get("key") or ""),
                    label=r_label,
                    help=r_help,
                    group_key=str(r.get("groupKey") or ""),
                    type=str(r.get("type") or ""),
                    default=r.get("default"),
                    min_value=r.get("min"),
                    max_value=r.get("max"),
                    step=r.get("step"),
                    whole=bool(r.get("whole", False)),
                    choices=tuple(r_choices),
                    modes=tuple(str(mid) for mid in r.get("modes") or []),
                    mode_defaults=m_defs,
                )
            )
        hosting_spec = HostingSpec(
            groups=tuple(h_groups),
            modes=tuple(h_modes),
            worlds=tuple(h_worlds),
            rules=tuple(h_rules),
            session_fields=sf,
        )

    tabs: list[TabSpec] = []
    controls_by_id: dict[str, ControlSpec] = {}
    for raw_tab in launcher.get("tabs") or []:
        if not _matches_context(raw_tab, platform, environment):
            continue
        tab_title, _ = _string_entry(raw_tab["titleKey"], strings, std_strings, False)
        sections: list[SectionSpec] = []
        for raw_sec in raw_tab.get("sections") or []:
            if not _matches_context(raw_sec, platform, environment):
                continue
            sec_title, _ = _string_entry(raw_sec["titleKey"], strings, std_strings, False)
            sec_sub = ""
            if raw_sec.get("subtitleKey"):
                sec_sub, _ = _string_entry(raw_sec["subtitleKey"], strings, std_strings, False)
            controls: list[ControlSpec] = []
            for raw_ctrl in raw_sec.get("controls") or []:
                use_id = raw_ctrl.get("use")
                allow_std = use_id is not None
                if use_id is not None:
                    if use_id not in std_controls:
                        raise ManifestError(f"Unknown std.* control: {use_id}")
                    merged = dict(std_controls[use_id])
                    merged.update(raw_ctrl)
                    merged["type"] = std_controls[use_id]["type"]
                else:
                    merged = dict(raw_ctrl)
                if not _matches_context(merged, platform, environment):
                    continue

                title, title_kws = _string_entry(merged["titleKey"], strings, std_strings, allow_std)
                subtitle = ""
                if merged.get("subtitleKey"):
                    subtitle, sub_kws = _string_entry(merged["subtitleKey"], strings, std_strings, allow_std)
                else:
                    sub_kws = []
                unit = ""
                if merged.get("unitKey"):
                    unit, _ = _string_entry(merged["unitKey"], strings, std_strings, allow_std)
                placeholder = ""
                if merged.get("placeholderKey"):
                    placeholder, _ = _string_entry(merged["placeholderKey"], strings, std_strings, allow_std)
                button_label = ""
                if merged.get("buttonLabelKey"):
                    button_label, _ = _string_entry(merged["buttonLabelKey"], strings, std_strings, allow_std)
                picker_mode = str(merged.get("pickerMode") or ("directory" if merged.get("type") == "path_picker" else ""))

                kws = list(title_kws) + list(sub_kws) + [str(k) for k in merged.get("keywords") or [] if k]
                choices: list[ChoiceOption] = []
                raw_choices = merged.get("choices") or []
                dyn_src = merged.get("dynamicSource")
                if not raw_choices and dyn_src and dyn_src in std_dynamic_choices:
                    raw_choices = std_dynamic_choices[dyn_src]
                    allow_choice_std = True
                else:
                    allow_choice_std = allow_std
                for opt in raw_choices:
                    if not _matches_context(opt, platform, environment):
                        continue
                    label, opt_kws = _string_entry(opt["labelKey"], strings, std_strings, allow_choice_std)
                    choices.append(ChoiceOption(value=opt.get("value"), label=label))
                    kws.extend(opt_kws)

                rebind_actions: list[RebindActionSpec] = []
                for raw_act in merged.get("actions") or []:
                    if not isinstance(raw_act, dict) or not raw_act.get("id"):
                        continue
                    act_label, act_kws = _string_entry(str(raw_act.get("labelKey") or ""), strings, std_strings, allow_std)
                    kws.extend(act_kws)
                    devs = tuple(str(d) for d in (raw_act.get("allowedDevices") or ("keyboard", "mouse", "wheel")))
                    def_map: dict[str, str] = {}
                    raw_def_b = raw_act.get("defaultBindings")
                    if isinstance(raw_def_b, dict):
                        for dk, dv in raw_def_b.items():
                            if isinstance(dv, str) and dv:
                                def_map["gamepad" if dk == "gamepad" else "keyboard"] = dv
                    rebind_actions.append(
                        RebindActionSpec(
                            id=str(raw_act["id"]),
                            label=act_label,
                            group=str(raw_act.get("group") or "default"),
                            allowed_devices=devs,
                            default_bindings=def_map,
                            allow_empty=bool(raw_act.get("allowEmpty", True)),
                        )
                    )
                rebind_presets: list[RebindPresetSpec] = []
                for raw_pre in merged.get("presets") or []:
                    if not isinstance(raw_pre, dict) or not raw_pre.get("id"):
                        continue
                    pre_label, _ = _string_entry(str(raw_pre.get("labelKey") or ""), strings, std_strings, allow_std)
                    pre_bindings: dict[str, dict[str, str]] = {}
                    raw_pb = raw_pre.get("bindings")
                    if isinstance(raw_pb, dict):
                        for aid, bval in raw_pb.items():
                            if isinstance(bval, str) and bval:
                                pre_bindings[str(aid)] = {"gamepad" if bval.startswith("Gamepad") else "keyboard": bval}
                            elif isinstance(bval, dict):
                                slots: dict[str, str] = {}
                                for sk, sv in bval.items():
                                    if isinstance(sv, str) and sv:
                                        slots["gamepad" if sk == "gamepad" else "keyboard"] = sv
                                if slots:
                                    pre_bindings[str(aid)] = slots
                    rebind_presets.append(RebindPresetSpec(id=str(raw_pre["id"]), label=pre_label, bindings=pre_bindings))

                callouts: dict[str, str] = {}
                if isinstance(merged.get("callouts"), dict):
                    for ck, cv in merged["callouts"].items():
                        cval, ckws = _string_entry(str(cv), strings, std_strings, allow_std)
                        kws.extend(ckws)
                        callouts[str(ck)] = cval

                slot_controls: dict[str, str] = {}
                if isinstance(merged.get("slotControls"), dict):
                    for sk, sv in merged["slotControls"].items():
                        if isinstance(sk, str) and isinstance(sv, str) and sv:
                            slot_controls[sk] = sv

                extra_hints: list[DiagramHintSpec] = []
                if isinstance(merged.get("extraHints"), list):
                    for raw_hint in merged["extraHints"]:
                        if not isinstance(raw_hint, dict):
                            continue
                        tmpl_key = str(raw_hint.get("templateKey") or "")
                        tmpl_txt, _ = _string_entry(tmpl_key, strings, std_strings, allow_std)
                        raw_layouts = raw_hint.get("layouts")
                        hint_layouts = tuple(
                            str(lt).strip().lower()
                            for lt in (raw_layouts or ())
                            if isinstance(lt, str) and lt.strip().lower() in ("xbox", "playstation", "nintendo")
                        ) if isinstance(raw_layouts, list) else ()
                        raw_vars = raw_hint.get("vars")
                        hint_vars: dict[str, str] = {}
                        if isinstance(raw_vars, dict):
                            for vk, vv in raw_vars.items():
                                if isinstance(vk, str) and isinstance(vv, str) and vv:
                                    hint_vars[vk] = vv
                        raw_vw = raw_hint.get("visibleWhen")
                        extra_hints.append(
                            DiagramHintSpec(
                                template=tmpl_txt,
                                layouts=hint_layouts,
                                visible_when=raw_vw if isinstance(raw_vw, dict) else None,
                                vars=hint_vars,
                            )
                        )

                resolved_bind: dict[str, Any] | None = None
                bbp = merged.get("bindByPlatform")
                if isinstance(bbp, dict) and isinstance(bbp.get(platform), dict):
                    resolved_bind = dict(bbp[platform])
                elif isinstance(merged.get("bind"), dict):
                    resolved_bind = dict(merged["bind"])

                sub_preview: dict[str, str] | None = None
                raw_sp = merged.get("subtitlePreview")
                if isinstance(raw_sp, dict):
                    speaker_txt, _ = _string_entry(str(raw_sp.get("speakerKey") or ""), strings, std_strings, False)
                    sample_txt, _ = _string_entry(str(raw_sp.get("sampleKey") or ""), strings, std_strings, False)
                    sub_preview = {
                        "speaker": speaker_txt,
                        "sample": sample_txt,
                        "enabledControlId": str(raw_sp.get("enabledControlId") or ""),
                        "colorControlId": str(raw_sp.get("colorControlId") or ""),
                        "colorPresetControlId": str(raw_sp.get("colorPresetControlId") or ""),
                        "sizeControlId": str(raw_sp.get("sizeControlId") or ""),
                        "backgroundControlId": str(raw_sp.get("backgroundControlId") or ""),
                    }

                spec = ControlSpec(
                    id=str(merged["id"]),
                    type=str(merged["type"]),
                    title=title,
                    subtitle=subtitle,
                    keywords=tuple(kws),
                    default=merged.get("default"),
                    min_value=merged.get("min"),
                    max_value=merged.get("max"),
                    step=merged.get("step"),
                    choices=tuple(choices),
                    dynamic_source=dyn_src,
                    bind=resolved_bind,
                    visible_when=merged.get("visibleWhen"),
                    enabled_when=merged.get("enabledWhen"),
                    builtin_action=merged.get("builtinAction"),
                    action_id=merged.get("actionId"),
                    unit=unit,
                    placeholder=placeholder,
                    button_label=button_label,
                    picker_mode=picker_mode,
                    actions=tuple(rebind_actions),
                    presets=tuple(rebind_presets),
                    binding_control_id=merged.get("bindingControlId"),
                    rebind_control_id=merged.get("rebindControlId"),
                    supported_types=tuple(
                        str(ct).strip().lower()
                        for ct in (merged.get("supportedTypes") or ())
                        if isinstance(ct, str) and ct.strip().lower() in ("xbox", "playstation", "nintendo")
                    ),
                    callouts=callouts,
                    slot_controls=slot_controls,
                    extra_hints=tuple(extra_hints),
                    link_key=str(merged["linkKey"]) if merged.get("linkKey") else None,
                    subtitle_preview=sub_preview,
                    details_pane=bool(merged.get("detailsPane") is True),
                    show_conflicts=bool(merged.get("showConflicts") is True),
                    allow_zip_drop=bool(merged.get("allowZipDrop") is True),
                )
                controls.append(spec)
                controls_by_id[spec.id] = spec
            is_collapsible = bool(raw_sec.get("collapsible") is True)
            is_default_collapsed = bool(raw_sec.get("defaultCollapsed") is True) if is_collapsible else False
            sections.append(
                SectionSpec(
                    id=str(raw_sec["id"]),
                    title=sec_title,
                    subtitle=sec_sub,
                    visible_when=raw_sec.get("visibleWhen"),
                    controls=tuple(controls),
                    collapsible=is_collapsible,
                    default_collapsed=is_default_collapsed,
                )
            )
        tabs.append(
            TabSpec(
                id=str(raw_tab["id"]),
                title=tab_title,
                kind=str(raw_tab["kind"]),
                icon=str(raw_tab.get("icon") or ""),
                restore_defaults=bool(raw_tab.get("restoreDefaults", True)),
                visible_when=raw_tab.get("visibleWhen"),
                sections=tuple(sections),
            )
        )

    controller_prompts: list[ChoiceOption] = []
    for opt in capabilities.get("controllerPrompts") or []:
        if not isinstance(opt, dict) or not _matches_context(opt, platform, environment):
            continue
        if opt.get("labelKey"):
            lbl, _ = _string_entry(str(opt["labelKey"]), strings, std_strings, False)
        else:
            lbl = str(opt.get("label") or opt.get("value") or "")
        controller_prompts.append(ChoiceOption(value=opt.get("value"), label=lbl))

    controller_cap = capabilities.get("controller") if isinstance(capabilities.get("controller"), dict) else {}
    raw_supported_ct = controller_cap.get("supportedTypes")
    if isinstance(raw_supported_ct, list) and raw_supported_ct:
        supported_ct = tuple(
            str(ct).strip().lower()
            for ct in raw_supported_ct
            if isinstance(ct, str) and ct.strip().lower() in ("xbox", "playstation", "nintendo")
        )
    else:
        derived_ct = [
            str(opt.value).strip().lower()
            for opt in controller_prompts
            if str(opt.value or "").strip().lower() in ("xbox", "playstation", "nintendo")
        ]
        supported_ct = tuple(dict.fromkeys(derived_ct)) if derived_ct else ("xbox", "playstation")
    raw_def_layout = str(controller_cap.get("defaultLayout") or "auto").strip().lower()
    controller_default_layout = raw_def_layout if raw_def_layout in ("auto", "xbox", "playstation", "nintendo") else "auto"
    nintendo_confirm_east = str(controller_cap.get("nintendoConfirmStyle") or "east").strip().lower() != "south"

    installer_cap = capabilities.get("installer") if isinstance(capabilities.get("installer"), dict) else {}
    installer_runtimes: list[ChoiceOption] = []
    for rt in installer_cap.get("runtimes") or []:
        if not isinstance(rt, dict) or not _matches_context(rt, platform, environment):
            continue
        rt_id = str(rt.get("id") or "").strip()
        if not rt_id:
            continue
        lbl = _string_entry(str(rt["labelKey"]), strings, std_strings, False)[0] if rt.get("labelKey") else rt_id
        installer_runtimes.append(ChoiceOption(value=rt_id, label=lbl))

    product_theme = {
        str(k): str(v)
        for k, v in (product.get("theme") or {}).items()
        if isinstance(v, str) and v
    }

    return ResolvedManifest(
        manifest_dir=manifest_root,
        platform=platform,
        environment=environment,
        product=product,
        capabilities=capabilities,
        settings_schema=settings_schema,
        adapter=adapter,
        tabs=tuple(tabs),
        controls_by_id=controls_by_id,
        hosting_options=hosting_options,
        ui_strings=ui_strings,
        product_name=product_name,
        product_eyebrow=product_eyebrow,
        product_subtitle=product_subtitle,
        product_version=product_version,
        product_icon_path=product_icon_path,
        editions=editions,
        home=home_spec,
        hosting=hosting_spec,
        controller_prompts=tuple(controller_prompts),
        product_theme=product_theme,
        locale=resolved_locale,
        available_locales=available_locales,
        supported_controller_types=supported_ct or ("xbox", "playstation"),
        controller_default_layout=controller_default_layout,
        nintendo_confirm_east=nintendo_confirm_east,
        radial_wheel_theme=_load_radial_wheel_theme(manifest_root, std_catalog_path),
        installer_runtimes=tuple(installer_runtimes),
    )


def ui_text(ui_strings: dict[str, str], key: str, **params: Any) -> str:
    if key not in ui_strings:
        raise ManifestError(f"Missing uiString: {key}")
    text = ui_strings[key]
    for k, v in params.items():
        text = text.replace("{" + str(k) + "}", str(v))
    return text
