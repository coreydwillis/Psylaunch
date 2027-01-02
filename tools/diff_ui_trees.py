#!/usr/bin/env python3
"""Gate 2 cross-OS UI-tree diff verifier for Psylaunch."""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any

PLATFORMS = ("windows", "macos", "linux")
DEFAULT_STD_PATH = Path(__file__).resolve().parent.parent / "core" / "std_controls.json"


def _load_json(path: Path) -> dict[str, Any]:
    data = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError(f"{path}: root must be a JSON object")
    return data


def _json_eq(a: Any, b: Any) -> bool:
    if isinstance(a, bool) or isinstance(b, bool):
        return isinstance(a, bool) and isinstance(b, bool) and a is b
    if isinstance(a, (int, float)) and isinstance(b, (int, float)):
        return abs(float(a) - float(b)) < 1e-9
    if isinstance(a, list) and isinstance(b, list):
        return len(a) == len(b) and all(_json_eq(x, y) for x, y in zip(a, b))
    if isinstance(a, dict) and isinstance(b, dict):
        return a.keys() == b.keys() and all(_json_eq(a[k], b[k]) for k in a)
    return type(a) is type(b) and a == b


def _choice_key(val: Any) -> str:
    if isinstance(val, bool):
        return f"bool:{val}"
    if isinstance(val, (int, float)):
        num = float(val)
        return f"num:{int(num)}" if num.is_integer() else f"num:{num:.15g}"
    return f"{type(val).__name__}:{json.dumps(val, sort_keys=True)}"


def collect_declared_platforms(manifest_dir: Path, std_catalog_path: Path) -> tuple[dict[str, set[str]], list[str]]:
    """Return mapping of item key -> allowed platforms for restricted items, plus any missing-reason errors."""
    launcher = _load_json(manifest_dir / "launcher.json")
    std_doc = _load_json(std_catalog_path)
    std_controls = std_doc.get("controls") or {}
    errors: list[str] = []
    allowed: dict[str, set[str]] = {}

    def record(key: str, item: dict[str, Any]) -> None:
        plats = item.get("platforms")
        if plats is None:
            return
        pset = {str(p) for p in plats}
        if pset != set(PLATFORMS):
            reason = str(item.get("platformReason") or "").strip()
            if not reason:
                errors.append(f"Manifest item {key} restricts platforms {sorted(pset)} without platformReason")
            allowed[key] = pset

    for row in (launcher.get("home") or {}).get("rows") or []:
        if isinstance(row, dict) and row.get("id"):
            record(f"home.row:{row['id']}", row)

    for tab in launcher.get("tabs") or []:
        if not isinstance(tab, dict):
            continue
        tid = str(tab.get("id") or "")
        record(f"tab:{tid}", tab)
        for sec in tab.get("sections") or []:
            if not isinstance(sec, dict):
                continue
            sid = str(sec.get("id") or "")
            record(f"section:{tid}/{sid}", sec)
            for raw_ctrl in sec.get("controls") or []:
                if not isinstance(raw_ctrl, dict):
                    continue
                use_id = raw_ctrl.get("use")
                if use_id and use_id in std_controls:
                    merged = dict(std_controls[use_id])
                    merged.update(raw_ctrl)
                else:
                    merged = dict(raw_ctrl)
                cid = str(merged.get("id") or "")
                record(f"control:{tid}/{sid}/{cid}", merged)
                for opt in merged.get("choices") or []:
                    if isinstance(opt, dict):
                        record(f"choice:{tid}/{sid}/{cid}:{_choice_key(opt.get('value'))}", opt)

    hosting_rel = launcher.get("hostingOptionsFile")
    if hosting_rel:
        hosting = _load_json(manifest_dir / str(hosting_rel))
        for rule in hosting.get("rules") or []:
            if not isinstance(rule, dict):
                continue
            rk = str(rule.get("key") or "")
            cid = f"hosting_rule_{rk}"
            record(f"control:hosting/*/{cid}", rule)
            for opt in rule.get("choices") or []:
                if isinstance(opt, dict):
                    record(f"choice:hosting/*/{cid}:{_choice_key(opt.get('value'))}", opt)

    return allowed, errors


def _allowed_for(allowed_map: dict[str, set[str]], key: str) -> set[str]:
    if key in allowed_map:
        return allowed_map[key]
    if key.startswith("control:hosting/"):
        parts = key.split("/", 2)
        if len(parts) == 3:
            wild = f"control:hosting/*/{parts[2]}"
            if wild in allowed_map:
                return allowed_map[wild]
    if key.startswith("choice:hosting/"):
        parts = key.split("/", 2)
        if len(parts) == 3:
            wild = f"choice:hosting/*/{parts[2]}"
            if wild in allowed_map:
                return allowed_map[wild]
    return set(PLATFORMS)


def _check_contiguous_tab_order(items: list[dict[str, Any]], scope: str, errors: list[str]) -> None:
    orders = [item.get("tabOrder") for item in items if item.get("visible")]
    expected = list(range(len(orders)))
    if orders != expected:
        errors.append(f"{scope}: visible tabOrder is {orders}, expected {expected}")


def _check_a11y(item: dict[str, Any], scope: str, errors: list[str]) -> None:
    if item.get("visible") and not str(item.get("accessibleLabel") or "").strip():
        errors.append(f"{scope}: missing non-empty accessibleLabel")


def _check_order_consistent(per_os_ids: dict[str, list[str]], scope: str, errors: list[str]) -> None:
    present = [p for p in PLATFORMS if p in per_os_ids]
    for i in range(len(present)):
        pa = present[i]
        ids_a = per_os_ids[pa]
        for j in range(i + 1, len(present)):
            pb = present[j]
            ids_b = per_os_ids[pb]
            shared = [item_id for item_id in ids_a if item_id in ids_b]
            b_shared = [item_id for item_id in ids_b if item_id in shared]
            if b_shared != shared:
                errors.append(f"{scope}: relative order mismatch between {pa} and {pb} ({b_shared} vs {shared})")


def diff_trees(
    trees: dict[str, dict[str, Any]],
    manifest_dir: Path,
    std_catalog_path: Path = DEFAULT_STD_PATH,
) -> tuple[list[str], list[dict[str, str]]]:
    """Compare Linux, macOS, and Windows UI-tree JSON docs; return (errors, summary_rows)."""
    allowed_map, errors = collect_declared_platforms(manifest_dir, std_catalog_path)
    summary_rows: list[dict[str, str]] = []

    for plat in PLATFORMS:
        if plat not in trees:
            errors.append(f"Missing UI tree for platform {plat}")
            return errors, summary_rows
        if trees[plat].get("schemaVersion") != 1:
            errors.append(f"{plat}: schemaVersion must be 1")
        if trees[plat].get("platform") != plat:
            errors.append(f"{plat}: platform field is {trees[plat].get('platform')!r}, expected {plat!r}")

    # Product & Search parity
    for field in ("id", "name", "eyebrow", "subtitle", "version"):
        vals = {p: (trees[p].get("product") or {}).get(field) for p in PLATFORMS}
        if len({json.dumps(v, sort_keys=True) for v in vals.values()}) > 1:
            errors.append(f"product.{field}: mismatch across OSes: {vals}")

    for field in ("visible", "placeholder", "accessibleLabel"):
        vals = {p: (trees[p].get("search") or {}).get(field) for p in PLATFORMS}
        if len({json.dumps(v, sort_keys=True) for v in vals.values()}) > 1:
            errors.append(f"search.{field}: mismatch across OSes: {vals}")

    for field in ("visible", "label", "accessibleLabel"):
        vals = {p: (trees[p].get("backButton") or {}).get(field) for p in PLATFORMS}
        if len({json.dumps(v, sort_keys=True) for v in vals.values()}) > 1:
            errors.append(f"backButton.{field}: mismatch across OSes: {vals}")

    # Navigation parity
    nav_by_os: dict[str, dict[str, dict[str, Any]]] = {}
    nav_order_ids: dict[str, list[str]] = {}
    for plat in PLATFORMS:
        nav_list = list(trees[plat].get("navigation") or [])
        _check_contiguous_tab_order(nav_list, f"{plat}.navigation", errors)
        for item in nav_list:
            _check_a11y(item, f"{plat}.navigation[{item.get('id')}]", errors)
        nav_by_os[plat] = {str(n.get("id")): n for n in nav_list}
        nav_order_ids[plat] = [str(n.get("id")) for n in nav_list]
    _check_order_consistent(nav_order_ids, "navigation", errors)

    all_nav_ids = sorted({nid for d in nav_by_os.values() for nid in d})
    for nid in all_nav_ids:
        present = {p for p in PLATFORMS if nid in nav_by_os[p]}
        expected = _allowed_for(allowed_map, f"tab:{nid}")
        if present != expected:
            errors.append(f"Undeclared cross-OS presence drift for navigation tab {nid!r}: got {sorted(present)}, expected {sorted(expected)}")
        if len(present) > 1:
            for field in ("title", "kind", "visible", "accessibleLabel"):
                vals = {p: nav_by_os[p][nid].get(field) for p in sorted(present)}
                if not all(_json_eq(vals[p], next(iter(vals.values()))) for p in vals):
                    errors.append(f"navigation[{nid}].{field}: mismatch {vals}")

    # Home parity
    for section, fields in (
        ("hero", ("title", "eyebrow", "subtitle", "version", "menuLabel", "tabOrder", "accessibleLabel")),
        ("updateBar", ("visible", "message")),
        ("launchButton", ("title", "subtitle", "enabled", "state", "tabOrder", "accessibleLabel", "accessibleDescription")),
        ("gameCopyFooter", ("statusTitle", "statusSubtitle", "buttonLabel", "tabOrder", "accessibleLabel", "accessibleDescription")),
    ):
        for field in fields:
            vals = {p: ((trees[p].get("home") or {}).get(section) or {}).get(field) for p in PLATFORMS}
            if not all(_json_eq(vals[p], vals[PLATFORMS[0]]) for p in PLATFORMS):
                errors.append(f"home.{section}.{field}: mismatch {vals}")

    home_rows_by_os: dict[str, dict[str, dict[str, Any]]] = {}
    home_row_ids: dict[str, list[str]] = {}
    for plat in PLATFORMS:
        home = trees[plat].get("home") or {}
        rows = list(home.get("rows") or [])
        # Verify hero Menu=0, launchButton=1, visible rows=2..k+1, footer=k+2
        focus_items = [
            dict(home.get("hero") or {}, visible=True),
            dict(home.get("launchButton") or {}, visible=True),
        ] + rows + [dict(home.get("gameCopyFooter") or {}, visible=True)]
        _check_contiguous_tab_order(focus_items, f"{plat}.home", errors)
        for item in focus_items:
            _check_a11y(item, f"{plat}.home[{item.get('id') or 'button'}]", errors)
        home_rows_by_os[plat] = {str(r.get("id")): r for r in rows}
        home_row_ids[plat] = [str(r.get("id")) for r in rows]
    _check_order_consistent(home_row_ids, "home.rows", errors)

    for rid in sorted({r for d in home_rows_by_os.values() for r in d}):
        present = {p for p in PLATFORMS if rid in home_rows_by_os[p]}
        expected = _allowed_for(allowed_map, f"home.row:{rid}")
        if present != expected:
            errors.append(f"Undeclared cross-OS presence drift for home row {rid!r}: got {sorted(present)}, expected {sorted(expected)}")
        if len(present) > 1:
            for field in ("title", "subtitle", "badge", "visible", "enabled", "actionKind", "actionTarget", "accessibleLabel", "accessibleDescription"):
                vals = {p: home_rows_by_os[p][rid].get(field) for p in sorted(present)}
                if not all(_json_eq(vals[p], next(iter(vals.values()))) for p in vals):
                    errors.append(f"home.rows[{rid}].{field}: mismatch {vals}")

    # Tabs -> Sections -> Controls -> Choices parity
    tabs_by_os: dict[str, dict[str, dict[str, Any]]] = {}
    tab_order_ids: dict[str, list[str]] = {}
    for plat in PLATFORMS:
        tlist = list(trees[plat].get("tabs") or [])
        tabs_by_os[plat] = {str(t.get("id")): t for t in tlist}
        tab_order_ids[plat] = [str(t.get("id")) for t in tlist]
    _check_order_consistent(tab_order_ids, "tabs", errors)

    all_tab_ids = list(dict.fromkeys([tid for p in PLATFORMS for tid in tab_order_ids[p]]))
    for tid in all_tab_ids:
        present_t = {p for p in PLATFORMS if tid in tabs_by_os[p]}
        expected_t = _allowed_for(allowed_map, f"tab:{tid}")
        if present_t != expected_t:
            errors.append(f"Undeclared cross-OS presence drift for tab {tid!r}: got {sorted(present_t)}, expected {sorted(expected_t)}")
            continue

        for field in ("title", "kind", "visible", "restoreDefaults"):
            vals = {p: tabs_by_os[p][tid].get(field) for p in sorted(present_t)}
            if not all(_json_eq(vals[p], next(iter(vals.values()))) for p in vals):
                errors.append(f"tab[{tid}].{field}: mismatch {vals}")

        # Verify contiguous tabOrder across visible controls in this tab per OS
        for plat in sorted(present_t):
            flat_ctrls = [c for s in (tabs_by_os[plat][tid].get("sections") or []) for c in (s.get("controls") or [])]
            _check_contiguous_tab_order(flat_ctrls, f"{plat}.tabs[{tid}]", errors)
            for c in flat_ctrls:
                _check_a11y(c, f"{plat}.tabs[{tid}].control[{c.get('id')}]", errors)

        secs_by_os = {p: {str(s.get("id")): s for s in (tabs_by_os[p][tid].get("sections") or [])} for p in sorted(present_t)}
        sec_orders = {p: [str(s.get("id")) for s in (tabs_by_os[p][tid].get("sections") or [])] for p in PLATFORMS if p in present_t}
        if len(sec_orders) >= 2:
            _check_order_consistent(sec_orders, f"tabs[{tid}].sections", errors)

        all_sec_ids = list(dict.fromkeys([sid for p in sorted(present_t) for sid in sec_orders[p]]))
        shared_controls = 0
        declared_diffs = 0

        for sid in all_sec_ids:
            present_s = {p for p in sorted(present_t) if sid in secs_by_os[p]}
            expected_s = _allowed_for(allowed_map, f"section:{tid}/{sid}") & present_t
            if present_s != expected_s:
                errors.append(f"Undeclared cross-OS presence drift for section {tid}/{sid}: got {sorted(present_s)}, expected {sorted(expected_s)}")
                continue
            for field in ("title", "subtitle", "visible", "collapsible", "defaultCollapsed"):
                vals = {p: secs_by_os[p][sid].get(field) for p in sorted(present_s)}
                if not all(_json_eq(vals[p], next(iter(vals.values()))) for p in vals):
                    errors.append(f"tabs[{tid}].sections[{sid}].{field}: mismatch {vals}")

            ctrls_by_os = {p: {str(c.get("id")): c for c in (secs_by_os[p][sid].get("controls") or [])} for p in sorted(present_s)}
            ctrl_orders = {p: [str(c.get("id")) for c in (secs_by_os[p][sid].get("controls") or [])] for p in sorted(present_s)}
            if len(ctrl_orders) >= 2:
                _check_order_consistent(ctrl_orders, f"tabs[{tid}].sections[{sid}].controls", errors)

            all_ctrl_ids = list(dict.fromkeys([cid for p in sorted(present_s) for cid in ctrl_orders[p]]))
            for cid in all_ctrl_ids:
                present_c = {p for p in sorted(present_s) if cid in ctrls_by_os[p]}
                expected_c = _allowed_for(allowed_map, f"control:{tid}/{sid}/{cid}") & present_s
                if present_c != expected_c:
                    errors.append(f"Undeclared cross-OS presence drift for control {tid}/{sid}/{cid}: got {sorted(present_c)}, expected {sorted(expected_c)}")
                    continue
                if len(present_c) < len(PLATFORMS):
                    declared_diffs += 1
                else:
                    shared_controls += 1

                if len(present_c) > 1:
                    for field in ("type", "title", "subtitle", "visible", "enabled", "value", "formattedValue", "accessibleLabel", "accessibleDescription"):
                        vals = {p: ctrls_by_os[p][cid].get(field) for p in sorted(present_c)}
                        if not all(_json_eq(vals[p], next(iter(vals.values()))) for p in vals):
                            errors.append(f"control[{tid}/{sid}/{cid}].{field}: mismatch {vals}")

                    ch_by_os = {p: {_choice_key(o.get("value")): o for o in (ctrls_by_os[p][cid].get("choices") or [])} for p in sorted(present_c)}
                    ch_orders = {p: [_choice_key(o.get("value")) for o in (ctrls_by_os[p][cid].get("choices") or [])] for p in sorted(present_c)}
                    if len(ch_orders) >= 2:
                        _check_order_consistent(ch_orders, f"control[{tid}/{sid}/{cid}].choices", errors)
                    all_ch_keys = list(dict.fromkeys([ck for p in sorted(present_c) for ck in ch_orders[p]]))
                    for ck in all_ch_keys:
                        present_o = {p for p in sorted(present_c) if ck in ch_by_os[p]}
                        expected_o = _allowed_for(allowed_map, f"choice:{tid}/{sid}/{cid}:{ck}") & present_c
                        if present_o != expected_o:
                            errors.append(f"Undeclared cross-OS presence drift for choice {tid}/{sid}/{cid} ({ck}): got {sorted(present_o)}, expected {sorted(expected_o)}")
                            continue
                        if len(present_o) < len(present_c):
                            declared_diffs += 1
                        if len(present_o) > 1:
                            labels = {p: ch_by_os[p][ck].get("label") for p in sorted(present_o)}
                            if not all(_json_eq(labels[p], next(iter(labels.values()))) for p in labels):
                                errors.append(f"choice[{tid}/{sid}/{cid}:{ck}].label: mismatch {labels}")

        summary_rows.append(
            {
                "tab": tid,
                "shared_controls": str(shared_controls),
                "declared_diffs": str(declared_diffs),
            }
        )

    return errors, summary_rows


def render_summary(errors: list[str], summary_rows: list[dict[str, str]]) -> str:
    lines = [
        "## Gate 2: 3-OS UI-Tree Parity Diff",
        "",
        "| Tab | Shared Controls | Declared Platform Differences |",
        "| :--- | :---: | :---: |",
    ]
    for row in summary_rows:
        lines.append(f"| `{row['tab']}` | {row['shared_controls']} | {row['declared_diffs']} |")
    lines.append("")
    if errors:
        lines.append(f"**Status:** FAILED ({len(errors)} drift issue(s))")
        for err in errors:
            lines.append(f"- {err}")
    else:
        lines.append("**Status:** PASSED (zero undeclared drift across Windows, macOS, and Linux)")
    return "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, type=Path, help="Manifest directory")
    parser.add_argument("--linux", required=True, type=Path, help="Linux UI-tree JSON")
    parser.add_argument("--macos", required=True, type=Path, help="macOS UI-tree JSON")
    parser.add_argument("--windows", required=True, type=Path, help="Windows UI-tree JSON")
    parser.add_argument("--std-catalog", type=Path, default=DEFAULT_STD_PATH, help="std_controls.json path")
    parser.add_argument("--summary-out", type=Path, help="Optional Markdown summary output file")
    args = parser.parse_args(argv)

    trees = {
        "linux": _load_json(args.linux),
        "macos": _load_json(args.macos),
        "windows": _load_json(args.windows),
    }
    errors, rows = diff_trees(trees, args.manifest, args.std_catalog)
    md = render_summary(errors, rows)
    if args.summary_out:
        args.summary_out.parent.mkdir(parents=True, exist_ok=True)
        args.summary_out.write_text(md, encoding="utf-8")
    sys.stdout.write(md)
    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
