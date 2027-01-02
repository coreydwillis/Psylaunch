"""Canonical cross-OS UI-tree model and hosting tab synthesizer."""
from __future__ import annotations

from pathlib import Path
from typing import Any

from .drivers import RuntimeSession, format_number
from .manifest import ChoiceOption, ControlSpec, HostingRuleSpec, _json_equals
from .psynet_client import detect_lan_ip


def normalize_tree_path(raw: Any, data_dir: Path, game_dir: Path) -> str:
    """Replace exact runtime game/data directory paths with stable parity tokens."""
    if not isinstance(raw, str) or not raw:
        return ""
    cleaned = raw.rstrip("/\\")
    game_norm = str(game_dir.resolve()).rstrip("/\\")
    data_norm = str(data_dir.resolve()).rstrip("/\\")
    if cleaned == game_norm or raw == "<GAME_DIR>":
        return "<GAME_DIR>"
    if cleaned == data_norm or raw == "<DATA_DIR>":
        return "<DATA_DIR>"
    return raw


def _canonical_scalar_str(value: Any) -> str:
    if value is None:
        return ""
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (int, float)):
        return format_number(float(value))
    return str(value)


def normalize_control_value(
    ctrl_type: str,
    raw: Any,
    *,
    builtin_action: str | None = None,
    data_dir: Path,
    game_dir: Path,
    game_ready: bool,
) -> Any:
    """Normalize a control value for canonical UI-tree serialization (secrets never leaked)."""
    if ctrl_type == "secret":
        return "********" if isinstance(raw, str) and raw else ""
    if ctrl_type == "color":
        return raw.upper() if isinstance(raw, str) and raw else ""
    if ctrl_type == "path_picker":
        if (raw is None or raw == "") and builtin_action == "choose_game_folder":
            return "<GAME_DIR>" if game_ready else ""
        return normalize_tree_path(raw, data_dir, game_dir)
    if ctrl_type == "action_row":
        return ""
    if ctrl_type == "toggle":
        return bool(raw)
    if ctrl_type in ("slider", "number"):
        if isinstance(raw, bool) or raw is None:
            return 0
        if isinstance(raw, (int, float)):
            num = float(raw)
            if num.is_integer() and abs(num) < 1e15:
                return int(num)
            return num
        return raw
    if ctrl_type in ("text", "info_row"):
        return "" if raw is None else str(raw)
    if ctrl_type in ("subtitle_preview", "radial_wheel_preview"):
        return ""
    if ctrl_type == "rebind_table":
        return {} if raw is None else raw
    if ctrl_type == "ordered_list":
        return [] if raw is None else list(raw) if isinstance(raw, (list, tuple)) else []
    if ctrl_type == "controller_diagram":
        return "auto" if raw is None else str(raw)
    if isinstance(raw, (int, float)) and not isinstance(raw, bool):
        num = float(raw)
        if num.is_integer() and abs(num) < 1e15:
            return int(num)
    return raw


def format_control_value(
    ctrl_type: str,
    value: Any,
    *,
    choices: tuple[ChoiceOption, ...] | list[ChoiceOption],
    unit: str,
    button_label: str,
    ui_strings: dict[str, str],
) -> str:
    """Format a normalized control value identically across Linux, macOS, and Windows."""
    if ctrl_type == "toggle":
        return ui_strings["ui.value.on"] if value else ui_strings["ui.value.off"]
    if ctrl_type in ("choice", "segmented"):
        for opt in choices:
            if _json_equals(value, opt.value):
                return opt.label
        return _canonical_scalar_str(value)
    if ctrl_type in ("slider", "number"):
        num_str = format_number(float(value)) if isinstance(value, (int, float)) and not isinstance(value, bool) else "0"
        if not unit:
            return num_str
        if unit == "%":
            return f"{num_str}%"
        return f"{num_str} {unit}"
    if ctrl_type in ("text", "info_row"):
        return "" if value is None else str(value)
    if ctrl_type in ("subtitle_preview", "radial_wheel_preview"):
        return ""
    if ctrl_type == "secret":
        return "********" if isinstance(value, str) and value else ""
    if ctrl_type == "color":
        return value.upper() if isinstance(value, str) else ""
    if ctrl_type == "path_picker":
        return "" if value is None else str(value)
    if ctrl_type == "action_row":
        return button_label
    if ctrl_type == "controller_diagram":
        from .manifest import ui_text

        return ui_text(ui_strings, "ui.controller.diagram_title")
    if ctrl_type == "rebind_table":
        from .manifest import ui_text

        if not value:
            return ui_text(ui_strings, "ui.rebind.default_summary")
        if isinstance(value, (dict, list)):
            n = len(value)
            key = "ui.rebind.count_one" if n == 1 else "ui.rebind.count_other"
            return ui_text(ui_strings, key, count=n)
        return ui_text(ui_strings, "ui.rebind.default_summary")
    if ctrl_type == "ordered_list":
        from .manifest import ui_text

        count = len(value) if isinstance(value, (list, tuple)) else 0
        key = "ui.list.count_one" if count == 1 else "ui.list.count_other"
        return ui_text(ui_strings, key, count=count)
    return _canonical_scalar_str(value)


def hosting_rule_control_type(rule: HostingRuleSpec) -> str:
    if rule.type == "number":
        if rule.choices:
            return "choice"
        if rule.min_value is not None and rule.max_value is not None:
            return "slider"
        return "number"
    if rule.type in ("toggle", "choice", "text"):
        return rule.type
    return "text"


def synthesize_hosting_sections(session: RuntimeSession) -> list[dict[str, Any]]:
    """Build normalized section/control descriptors for a hosting tab."""
    manifest = session.manifest
    hosting = manifest.hosting
    if hosting is None:
        return []
    ui = manifest.ui_strings
    active_mode_id = session.get_hosting_mode()
    active_mode = next((m for m in hosting.modes if m.id == active_mode_id), hosting.modes[0] if hosting.modes else None)
    active_world_id = session.get_hosting_world()

    sf = hosting.session_fields
    world_visible = bool(active_mode.picks_world) if active_mode else False
    if world_visible and active_mode and active_mode.world_visible_when_rule:
        world_visible = _json_equals(
            session.get_hosting_rule(active_mode.world_visible_when_rule),
            active_mode.world_visible_when_equals,
        )

    session_controls: list[dict[str, Any]] = [
        {
            "id": "hosting_mode",
            "type": "choice",
            "title": ui["ui.hosting.mode"],
            "subtitle": active_mode.help if active_mode else "",
            "visible": True,
            "enabled": True,
            "value": active_mode_id,
            "choices": tuple(ChoiceOption(value=m.id, label=m.name) for m in hosting.modes),
            "unit": "",
            "button_label": "",
            "builtin_action": None,
            "min": None,
            "max": None,
            "step": None,
            "placeholder": "",
        },
        {
            "id": "hosting_world",
            "type": "choice",
            "title": ui["ui.hosting.world"],
            "subtitle": "",
            "visible": world_visible,
            "enabled": True,
            "value": active_world_id,
            "choices": tuple(ChoiceOption(value=w.id, label=w.name) for w in hosting.worlds),
            "unit": "",
            "button_label": "",
            "builtin_action": None,
            "min": None,
            "max": None,
            "step": None,
            "placeholder": "",
        },
    ]
    if sf.show_room_name:
        session_controls.append(
            {
                "id": "hosting_room_name",
                "type": "text",
                "title": ui["ui.hosting.room_name"],
                "subtitle": "",
                "visible": True,
                "enabled": True,
                "value": session.get_hosting_room_name(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )
    if sf.show_visibility:
        session_controls.append(
            {
                "id": "hosting_visibility",
                "type": "choice",
                "title": ui["ui.hosting.visibility"],
                "subtitle": "",
                "visible": True,
                "enabled": True,
                "value": session.get_hosting_visibility(),
                "choices": (
                    ChoiceOption(value="anyone", label=ui["ui.hosting.visibility.anyone"]),
                    ChoiceOption(value="friends", label=ui["ui.hosting.visibility.friends"]),
                    ChoiceOption(value="local", label=ui["ui.hosting.visibility.local"]),
                ),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )
    if sf.show_room_code:
        session_controls.append(
            {
                "id": "hosting_room_code",
                "type": "text",
                "title": ui["ui.hosting.room_code"],
                "subtitle": "",
                "visible": session.get_hosting_visibility() != "local",
                "enabled": True,
                "value": session.get_hosting_room_code(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )
    if sf.show_password:
        session_controls.append(
            {
                "id": "hosting_password",
                "type": "secret",
                "title": ui["ui.hosting.password"],
                "subtitle": "",
                "visible": True,
                "enabled": True,
                "value": session.get_hosting_password(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )
    if sf.show_port:
        session_controls.append(
            {
                "id": "hosting_port",
                "type": "number",
                "title": ui["ui.hosting.port"],
                "subtitle": "",
                "visible": True,
                "enabled": True,
                "value": session.get_hosting_port(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": 1,
                "max": 65535,
                "step": 1,
                "placeholder": "",
            }
        )
    if sf.show_save_slot:
        session_controls.append(
            {
                "id": "hosting_save_slot",
                "type": "text",
                "title": ui["ui.hosting.save_slot"],
                "subtitle": "",
                "visible": True,
                "enabled": True,
                "value": session.get_hosting_save_slot(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )
    if sf.show_lan_address:
        session_controls.append(
            {
                "id": "hosting_lan_ip",
                "type": "info_row",
                "title": ui["ui.hosting.lan_address"],
                "subtitle": ui["ui.hosting.lan_address_hint"],
                "visible": True,
                "enabled": True,
                "value": detect_lan_ip(),
                "choices": (),
                "unit": "",
                "button_label": "",
                "builtin_action": None,
                "min": None,
                "max": None,
                "step": None,
                "placeholder": "",
            }
        )

    sections: list[dict[str, Any]] = [
        {
            "id": "session",
            "title": ui["ui.hosting.section_session"],
            "subtitle": "",
            "visible": True,
            "controls": session_controls,
        }
    ]

    groups_by_key = {g.title_key: g for g in hosting.groups}
    grouped_rules: dict[str, list[HostingRuleSpec]] = {}
    group_order: list[str] = []
    for g in hosting.groups:
        grouped_rules[g.title_key] = []
        group_order.append(g.title_key)
    for rule in hosting.rules:
        gk = rule.group_key if rule.group_key in groups_by_key else "general"
        if gk not in grouped_rules:
            grouped_rules[gk] = []
            group_order.append(gk)
        grouped_rules[gk].append(rule)

    for gk in group_order:
        rules = grouped_rules[gk]
        if not rules:
            continue
        if gk in groups_by_key:
            grp = groups_by_key[gk]
            sec_id = grp.id
            sec_title = active_mode.name if (grp.use_mode_title and active_mode is not None) else grp.title
        else:
            sec_id = "general"
            sec_title = ui["ui.hosting.section_session"]
        ctrls: list[dict[str, Any]] = []
        for rule in rules:
            ctype = hosting_rule_control_type(rule)
            vis = (not rule.modes) or (active_mode_id in rule.modes)
            ctrls.append(
                {
                    "id": f"hosting_rule_{rule.key}",
                    "rule_key": rule.key,
                    "type": ctype,
                    "title": rule.label,
                    "subtitle": rule.help,
                    "visible": vis,
                    "enabled": True,
                    "value": session.get_hosting_rule(rule.key),
                    "choices": rule.choices,
                    "unit": "",
                    "button_label": "",
                    "builtin_action": None,
                    "min": rule.min_value,
                    "max": rule.max_value,
                    "step": rule.step,
                    "placeholder": "",
                }
            )
        sections.append(
            {
                "id": sec_id,
                "title": sec_title,
                "subtitle": "",
                "visible": True,
                "controls": ctrls,
            }
        )
    return sections


def detect_game_edition_status(session: RuntimeSession) -> tuple[bool, str, str]:
    """Return (game_ready, status_title, status_subtitle) from file markers and SHA-256 edition fingerprints."""
    from .installer import verify_game_edition

    result = verify_game_edition(session.game_dir, session.manifest, invoke_adapter=False)
    return result.ready, result.title, result.subtitle


def build_ui_tree(
    session: RuntimeSession,
    *,
    theme: str = "light",
    game_ready: bool | None = None,
    edition_subtitle: str | None = None,
    launch_state: str = "idle",
    update_visible: bool = False,
    update_message: str = "",
) -> dict[str, Any]:
    """Build the canonical cross-OS UI-tree JSON document for Gate 2 parity verification."""
    manifest = session.manifest
    ui = manifest.ui_strings
    det_ready, det_title, det_sub = detect_game_edition_status(session)
    ready = det_ready if game_ready is None else game_ready
    status_title = ui["ui.home.status.ready"] if ready else ui["ui.home.status.missing_game"]
    status_sub = (det_sub if edition_subtitle is None else edition_subtitle) if ready else ""

    nav_items: list[dict[str, Any]] = []
    nav_order = 0

    tabs_out: list[dict[str, Any]] = []
    for tab in manifest.tabs:
        tab_vis = session.is_visible(tab.visible_when) and not session.is_tab_hidden_by_simple_mode(tab.id)
        nav_items.append(
            {
                "id": tab.id,
                "title": tab.title,
                "kind": tab.kind,
                "visible": tab_vis,
                "tabOrder": nav_order if tab_vis else -1,
                "accessibleLabel": tab.title,
            }
        )
        if tab_vis:
            nav_order += 1

        tab_order = 0
        sections_out: list[dict[str, Any]] = []

        def _append_hosting_sections() -> None:
            nonlocal tab_order
            for sec in synthesize_hosting_sections(session):
                ctrls_out: list[dict[str, Any]] = []
                for c in sec["controls"]:
                    if c["id"] == "hosting_room_code":
                        raw_val = ""
                    elif c["id"] == "hosting_lan_ip":
                        raw_val = "<LAN_IP>"
                    else:
                        raw_val = c["value"]
                    val = normalize_control_value(
                        c["type"],
                        raw_val,
                        builtin_action=c["builtin_action"],
                        data_dir=session.data_dir,
                        game_dir=session.game_dir,
                        game_ready=ready,
                    )
                    fmt = format_control_value(
                        c["type"],
                        val,
                        choices=c["choices"],
                        unit=c["unit"],
                        button_label=c["button_label"],
                        ui_strings=ui,
                    )
                    vis = bool(tab_vis and sec["visible"] and c["visible"] and not session.is_control_hidden_by_simple_mode(c["id"]))
                    ctrls_out.append(
                        {
                            "id": c["id"],
                            "type": c["type"],
                            "title": c["title"],
                            "subtitle": c["subtitle"],
                            "visible": vis,
                            "enabled": bool(c["enabled"]),
                            "value": val,
                            "formattedValue": fmt,
                            "choices": [{"value": opt.value, "label": opt.label} for opt in c["choices"]],
                            "tabOrder": tab_order if vis else -1,
                            "accessibleLabel": c["title"],
                            "accessibleDescription": c["subtitle"] if c["subtitle"] else fmt,
                        }
                    )
                    if vis:
                        tab_order += 1
                sections_out.append(
                    {
                        "id": sec["id"],
                        "title": sec["title"],
                        "subtitle": sec["subtitle"],
                        "visible": bool(tab_vis and sec["visible"]),
                        "collapsible": False,
                        "defaultCollapsed": False,
                        "controls": ctrls_out,
                    }
                )

        def _append_browser_section() -> None:
            nonlocal tab_order
            mp = session.manifest.capabilities.get("multiplayer")
            mp_enabled = isinstance(mp, dict) and mp.get("enabled") is True
            if tab_vis and mp_enabled:
                btn_defs = (
                    ("browser_refresh", ui["ui.browser.refresh"]),
                    ("browser_host", ui["ui.browser.host"]),
                    ("browser_join", ui["ui.browser.join"]),
                )
                ctrls_out = []
                for bid, btitle in btn_defs:
                    ctrls_out.append(
                        {
                            "id": bid,
                            "type": "button",
                            "title": btitle,
                            "subtitle": "",
                            "visible": True,
                            "enabled": True,
                            "value": None,
                            "formattedValue": btitle,
                            "choices": [],
                            "tabOrder": tab_order,
                            "accessibleLabel": btitle,
                            "accessibleDescription": btitle,
                        }
                    )
                    tab_order += 1
                filter_choices = [
                    {"value": "all", "label": ui["ui.browser.filter_all"]},
                    {"value": "online", "label": ui["ui.browser.filter_online"]},
                    {"value": "local", "label": ui["ui.browser.filter_local"]},
                ]
                ctrls_out.append(
                    {
                        "id": "browser_filter",
                        "type": "segmented",
                        "title": ui["ui.browser.title"],
                        "subtitle": "",
                        "visible": True,
                        "enabled": True,
                        "value": "all",
                        "formattedValue": ui["ui.browser.filter_all"],
                        "choices": filter_choices,
                        "tabOrder": tab_order,
                        "accessibleLabel": ui["ui.browser.title"],
                        "accessibleDescription": ui["ui.browser.filter_all"],
                    }
                )
                tab_order += 1
                server_val = session.get_psynet_server_override()
                ctrls_out.append(
                    {
                        "id": "browser_server",
                        "type": "text",
                        "title": ui["ui.browser.server_label"],
                        "subtitle": "",
                        "visible": True,
                        "enabled": True,
                        "value": server_val,
                        "formattedValue": server_val,
                        "choices": [],
                        "tabOrder": tab_order,
                        "accessibleLabel": ui["ui.browser.server_label"],
                        "accessibleDescription": ui["ui.browser.server_label"],
                    }
                )
                tab_order += 1
                sections_out.append(
                    {
                        "id": "browser",
                        "title": ui["ui.browser.title"],
                        "subtitle": "",
                        "visible": True,
                        "collapsible": False,
                        "defaultCollapsed": False,
                        "controls": ctrls_out,
                    }
                )

        if tab.kind == "hosting":
            _append_hosting_sections()
        elif tab.kind == "room_browser":
            _append_browser_section()
        elif tab.kind == "multiplayer":
            _append_browser_section()
            if session.manifest.hosting is not None:
                _append_hosting_sections()
        else:
            for sec in tab.sections:
                sec_vis = bool(tab_vis and session.is_visible(sec.visible_when))
                ctrls_out = []
                for ctrl in sec.controls:
                    ctrl_vis = bool(sec_vis and session.is_visible(ctrl.visible_when) and not session.is_control_hidden_by_simple_mode(ctrl.id))
                    enabled = bool(session.is_control_enabled(ctrl))
                    val = normalize_control_value(
                        ctrl.type,
                        session.get_value(ctrl.id),
                        builtin_action=ctrl.builtin_action,
                        data_dir=session.data_dir,
                        game_dir=session.game_dir,
                        game_ready=ready,
                    )
                    resolved_choices = session.resolve_choices(ctrl)
                    fmt = format_control_value(
                        ctrl.type,
                        val,
                        choices=resolved_choices,
                        unit=ctrl.unit,
                        button_label=ctrl.button_label,
                        ui_strings=ui,
                    )
                    ctrls_out.append(
                        {
                            "id": ctrl.id,
                            "type": ctrl.type,
                            "title": ctrl.title,
                            "subtitle": ctrl.subtitle,
                            "visible": ctrl_vis,
                            "enabled": enabled,
                            "value": val,
                            "formattedValue": fmt,
                            "choices": [{"value": opt.value, "label": opt.label} for opt in resolved_choices],
                            "tabOrder": tab_order if ctrl_vis else -1,
                            "accessibleLabel": ctrl.title,
                            "accessibleDescription": ctrl.subtitle if ctrl.subtitle else fmt,
                        }
                    )
                    if ctrl_vis:
                        tab_order += 1
                sections_out.append(
                    {
                        "id": sec.id,
                        "title": sec.title,
                        "subtitle": sec.subtitle,
                        "visible": sec_vis,
                        "collapsible": bool(sec.collapsible),
                        "defaultCollapsed": bool(sec.default_collapsed),
                        "controls": ctrls_out,
                    }
                )

        tabs_out.append(
            {
                "id": tab.id,
                "title": tab.title,
                "kind": tab.kind,
                "visible": tab_vis,
                "restoreDefaults": tab.restore_defaults,
                "sections": sections_out,
            }
        )

    home_rows_out: list[dict[str, Any]] = []
    home_order = 2
    for row in manifest.home.rows:
        r_vis = session.is_visible(row.visible_when)
        r_enabled = session.evaluate_predicate(row.enabled_when) if hasattr(session, "evaluate_predicate") else (
            True if row.enabled_when is None else _eval_pred(session, row.enabled_when)
        )
        home_rows_out.append(
            {
                "id": row.id,
                "title": row.title,
                "subtitle": row.subtitle,
                "badge": row.badge,
                "icon": row.icon,
                "visible": r_vis,
                "enabled": r_enabled,
                "actionKind": row.action_kind,
                "actionTarget": row.action_target,
                "tabOrder": home_order if r_vis else -1,
                "accessibleLabel": row.title,
                "accessibleDescription": row.subtitle,
            }
        )
        if r_vis:
            home_order += 1

    return {
        "schemaVersion": 1,
        "platform": manifest.platform,
        "environment": manifest.environment,
        "theme": theme,
        "product": {
            "id": str(manifest.product.get("id") or ""),
            "name": manifest.product_name,
            "eyebrow": manifest.product_eyebrow,
            "subtitle": manifest.product_subtitle,
            "version": manifest.product_version,
        },
        "navigation": nav_items,
        "backButton": {
            "visible": True,
            "label": ui["ui.nav.back"],
            "accessibleLabel": ui["ui.nav.back"],
        },
        "search": {
            "visible": True,
            "placeholder": ui["ui.search.placeholder"],
            "accessibleLabel": ui["ui.search.placeholder"],
        },
        "home": {
            "hero": {
                "title": manifest.product_name,
                "eyebrow": manifest.product_eyebrow,
                "subtitle": manifest.product_subtitle,
                "version": manifest.product_version,
                "menuLabel": ui["ui.home.menu"],
                "tabOrder": 0,
                "accessibleLabel": f"{manifest.product_name} v{manifest.product_version}".strip(),
            },
            "updateBar": {
                "visible": update_visible,
                "message": update_message,
            },
            "launchButton": {
                "title": manifest.home.launch_title,
                "subtitle": manifest.home.launch_subtitle,
                "enabled": launch_state == "idle",
                "state": launch_state,
                "tabOrder": 1,
                "accessibleLabel": manifest.home.launch_title,
                "accessibleDescription": manifest.home.launch_subtitle,
            },
            "rows": home_rows_out,
            "gameCopyFooter": {
                "statusTitle": status_title,
                "statusSubtitle": status_sub,
                "buttonLabel": ui["ui.home.choose_game"],
                "tabOrder": home_order,
                "accessibleLabel": ui["ui.home.choose_game"],
                "accessibleDescription": status_sub,
            },
        },
        "tabs": tabs_out,
    }


def _eval_pred(session: RuntimeSession, pred: dict[str, Any] | None) -> bool:
    return session.is_visible(pred)
