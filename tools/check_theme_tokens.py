#!/usr/bin/env python3
"""Gate 1 check: validate core/theme_tokens.json and WCAG AA contrast ratios."""
from __future__ import annotations

import json
import pathlib
import sys

REPO_ROOT = pathlib.Path(__file__).resolve().parent.parent
TOKENS_PATH = REPO_ROOT / "core" / "theme_tokens.json"
SCHEMA_PATH = REPO_ROOT / "schemas" / "theme-tokens.schema.json"


def _srgb_channel(c: int) -> float:
    x = c / 255.0
    return x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4


def relative_luminance(hex_color: str) -> float:
    s = hex_color.lstrip("#")
    if len(s) != 6:
        raise ValueError(f"Expected #RRGGBB color, got {hex_color!r}")
    r = _srgb_channel(int(s[0:2], 16))
    g = _srgb_channel(int(s[2:4], 16))
    b = _srgb_channel(int(s[4:6], 16))
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def contrast_ratio(fg: str, bg: str) -> float:
    l1 = relative_luminance(fg)
    l2 = relative_luminance(bg)
    hi, lo = max(l1, l2), min(l1, l2)
    return (hi + 0.05) / (lo + 0.05)


TEXT_PAIRS = (
    ("textPrimary", "window"),
    ("textPrimary", "surface"),
    ("textPrimary", "surfaceAlt"),
    ("textPrimary", "card"),
    ("textSecondary", "window"),
    ("textSecondary", "surface"),
    ("textSecondary", "surfaceAlt"),
    ("textSecondary", "card"),
    ("onAccent", "accent"),
    ("onAccent", "accentHover"),
    ("onAccent", "accentPressed"),
    ("heroText", "heroStart"),
    ("heroText", "heroEnd"),
    ("heroSubtext", "heroStart"),
    ("heroSubtext", "heroEnd"),
    ("pillForeground", "pillBackground"),
    ("good", "window"),
    ("good", "card"),
    ("warn", "window"),
    ("warn", "card"),
    ("bad", "window"),
    ("bad", "card"),
)

UI_PAIRS = (
    ("focusRing", "window"),
    ("focusRing", "surface"),
    ("focusRing", "card"),
)


def validate_tokens(tokens_path: pathlib.Path = TOKENS_PATH) -> list[str]:
    errors: list[str] = []
    doc = json.loads(tokens_path.read_text(encoding="utf-8"))
    if SCHEMA_PATH.is_file():
        try:
            import jsonschema

            schema = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
            jsonschema.validate(instance=doc, schema=schema)
        except ImportError:
            pass
        except Exception as exc:
            errors.append(f"{tokens_path.name}: schema validation failed: {exc}")
            return errors

    colors = doc.get("colors") or {}
    for mode in ("light", "dark", "highContrast"):
        pal = colors.get(mode) or {}
        min_text = 7.0 if mode == "highContrast" else 4.5
        for fg_k, bg_k in TEXT_PAIRS:
            fg = pal.get(fg_k)
            bg = pal.get(bg_k)
            if not fg or not bg:
                errors.append(f"{mode}: missing color key {fg_k} or {bg_k}")
                continue
            ratio = contrast_ratio(fg, bg)
            if ratio < min_text:
                errors.append(f"{mode}: {fg_k} ({fg}) on {bg_k} ({bg}) contrast {ratio:.2f}:1 < {min_text}:1")
        for fg_k, bg_k in UI_PAIRS:
            fg = pal.get(fg_k)
            bg = pal.get(bg_k)
            if not fg or not bg:
                errors.append(f"{mode}: missing color key {fg_k} or {bg_k}")
                continue
            ratio = contrast_ratio(fg, bg)
            if ratio < 3.0:
                errors.append(f"{mode}: {fg_k} ({fg}) on {bg_k} ({bg}) UI contrast {ratio:.2f}:1 < 3.00:1")

    radial = doc.get("radialWheel")
    if isinstance(radial, dict):
        def _composite_hex(fg_hex: str, bg_hex: str, alpha: float) -> str:
            a = max(0.0, min(1.0, float(alpha)))
            fr, fg_c, fb = (int(fg_hex[i:i + 2], 16) for i in (1, 3, 5))
            br, bg_c, bb = (int(bg_hex[i:i + 2], 16) for i in (1, 3, 5))
            rr = int(round(fr * a + br * (1.0 - a)))
            rg = int(round(fg_c * a + bg_c * (1.0 - a)))
            rb = int(round(fb * a + bb * (1.0 - a)))
            return f"#{rr:02X}{rg:02X}{rb:02X}"

        sec_bg = radial.get("sectorBackground")
        sel_bg = radial.get("selectedBackground")
        icon = radial.get("icon")
        sel_icon = radial.get("selectedIcon")
        sel_border = radial.get("selectedBorder")
        sec_alpha = radial.get("sectorAlpha", 1.0)
        sel_alpha = radial.get("selectedAlpha", 1.0)
        for req_k, req_v in (
            ("sectorBackground", sec_bg),
            ("selectedBackground", sel_bg),
            ("icon", icon),
            ("selectedIcon", sel_icon),
            ("selectedBorder", sel_border),
        ):
            if not req_v:
                errors.append(f"radialWheel: missing color key {req_k}")
        if sec_bg and sel_bg and icon and sel_icon and sel_border:
            for backdrop_name, backdrop_hex in (("dark", "#000000"), ("light", "#FFFFFF")):
                comp_sec = _composite_hex(str(sec_bg), backdrop_hex, float(sec_alpha))
                comp_sel = _composite_hex(str(sel_bg), comp_sec, float(sel_alpha))
                for fg_k, fg_hex, bg_k, bg_hex, min_ratio in (
                    ("icon", str(icon), "sectorBackground", comp_sec, 7.0),
                    ("selectedIcon", str(sel_icon), "selectedBackground", comp_sel, 7.0),
                    ("selectedBorder", str(sel_border), "selectedBackground", comp_sel, 4.5),
                ):
                    ratio = contrast_ratio(fg_hex, bg_hex)
                    if ratio < min_ratio:
                        errors.append(
                            f"radialWheel ({backdrop_name} backdrop): {fg_k} ({fg_hex}) on composited {bg_k} ({bg_hex}) "
                            f"contrast {ratio:.2f}:1 < {min_ratio:.1f}:1"
                        )
    return errors


def validate_product_theme(product_theme: dict[str, object], tokens_path: pathlib.Path = TOKENS_PATH) -> list[str]:
    errors: list[str] = []
    if not product_theme:
        return errors
    doc = json.loads(tokens_path.read_text(encoding="utf-8"))
    dark_pal = (doc.get("colors") or {}).get("dark") or {}
    light_pal = (doc.get("colors") or {}).get("light") or {}

    def _valid_hex(val: object, key: str) -> str | None:
        if val is None:
            return None
        if not isinstance(val, str) or len(val) != 7 or val[0] != "#" or not all(c in "0123456789abcdefABCDEF" for c in val[1:]):
            errors.append(f"product.theme.{key}: expected #RRGGBB hex color, got {val!r}")
            return None
        return val

    hero_start = _valid_hex(product_theme.get("heroStart"), "heroStart")
    hero_end = _valid_hex(product_theme.get("heroEnd"), "heroEnd")
    pill_bg = _valid_hex(product_theme.get("pillBackground"), "pillBackground")
    pill_fg = _valid_hex(product_theme.get("pillForeground"), "pillForeground")
    accent = _valid_hex(product_theme.get("accent"), "accent")

    for k, bg in (("heroStart", hero_start), ("heroEnd", hero_end)):
        if bg:
            for fg_k in ("heroText", "heroSubtext"):
                fg = dark_pal.get(fg_k)
                if fg:
                    ratio = contrast_ratio(fg, bg)
                    if ratio < 4.5:
                        errors.append(f"product.theme.{k} ({bg}) against {fg_k} ({fg}) contrast {ratio:.2f}:1 < 4.5:1")

    if pill_bg or pill_fg:
        eff_bg = pill_bg or dark_pal.get("pillBackground")
        eff_fg = pill_fg or dark_pal.get("pillForeground")
        if eff_bg and eff_fg:
            ratio = contrast_ratio(eff_fg, eff_bg)
            if ratio < 4.5:
                errors.append(f"product.theme pillForeground ({eff_fg}) on pillBackground ({eff_bg}) contrast {ratio:.2f}:1 < 4.5:1")

    if accent:
        on_accent = light_pal.get("onAccent") or "#ffffff"
        ratio = contrast_ratio(on_accent, accent)
        if ratio < 4.5:
            errors.append(f"product.theme.accent ({accent}) against onAccent ({on_accent}) contrast {ratio:.2f}:1 < 4.5:1")

    return errors


def main() -> int:
    errors = validate_tokens()
    if errors:
        for err in errors:
            sys.stderr.write(f"ERROR: {err}\n")
        return 1
    print("OK: core/theme_tokens.json passes schema and WCAG AA contrast checks")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
