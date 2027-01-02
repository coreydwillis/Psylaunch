"""Clean-room vector controller diagram widget for Xbox, PlayStation, and Nintendo layouts (GTK 4 + Cairo)."""
from __future__ import annotations

import math
from typing import Any, Callable, Sequence

import gi

gi.require_version("Gtk", "4.0")
gi.require_version("Adw", "1")
from gi.repository import Adw, Gtk  # noqa: E402

_VALID_LAYOUTS = ("xbox", "playstation", "nintendo")

_LAYOUT_LABEL_KEYS = {
    "xbox": "ui.controller.layout_xbox",
    "playstation": "ui.controller.layout_playstation",
    "nintendo": "ui.controller.layout_nintendo",
}

def _hint_key(layout: str, nintendo_confirm_east: bool) -> str:
    if layout == "playstation":
        return "ui.controller.diagram_hint_ps"
    if layout == "nintendo":
        return "ui.controller.diagram_hint_nintendo" if nintendo_confirm_east else "ui.controller.diagram_hint_nintendo_south"
    return "ui.controller.diagram_hint_xbox"


def _normalize_layouts(supported_layouts: Sequence[str] | None) -> list[str]:
    out: list[str] = []
    if supported_layouts:
        for item in supported_layouts:
            low = str(item or "").strip().lower()
            if low in _VALID_LAYOUTS and low not in out:
                out.append(low)
    return out if out else ["xbox", "playstation"]


def _slot_keys(layout: str) -> dict[str, str]:
    if layout == "playstation":
        return {
            "L2": "ui.controller.slot_l2_ps",
            "L1": "ui.controller.slot_l1_ps",
            "View": "ui.controller.slot_view_ps",
            "LeftStick": "ui.controller.slot_left_stick",
            "Dpad": "ui.controller.slot_dpad",
            "R2": "ui.controller.slot_r2_ps",
            "R1": "ui.controller.slot_r1_ps",
            "Menu": "ui.controller.slot_menu_ps",
            "Face": "ui.controller.slot_face_ps",
            "RightStick": "ui.controller.slot_right_stick",
        }
    if layout == "nintendo":
        return {
            "L2": "ui.controller.slot_l2_nintendo",
            "L1": "ui.controller.slot_l1_nintendo",
            "View": "ui.controller.slot_view_nintendo",
            "LeftStick": "ui.controller.slot_left_stick_nintendo",
            "Dpad": "ui.controller.slot_dpad",
            "R2": "ui.controller.slot_r2_nintendo",
            "R1": "ui.controller.slot_r1_nintendo",
            "Menu": "ui.controller.slot_menu_nintendo",
            "Face": "ui.controller.slot_face_nintendo",
            "RightStick": "ui.controller.slot_right_stick_nintendo",
        }
    return {
        "L2": "ui.controller.slot_l2_xbox",
        "L1": "ui.controller.slot_l1_xbox",
        "View": "ui.controller.slot_view_xbox",
        "LeftStick": "ui.controller.slot_left_stick",
        "Dpad": "ui.controller.slot_dpad",
        "R2": "ui.controller.slot_r2_xbox",
        "R1": "ui.controller.slot_r1_xbox",
        "Menu": "ui.controller.slot_menu_xbox",
        "Face": "ui.controller.slot_face_xbox",
        "RightStick": "ui.controller.slot_right_stick",
    }


def _bezier(ctx: Any, p1: tuple[float, float], p2: tuple[float, float], p3: tuple[float, float]) -> None:
    ctx.curve_to(p1[0], p1[1], p2[0], p2[1], p3[0], p3[1])


def _rounded_rect(ctx: Any, x: float, y: float, w: float, h: float, r: float) -> None:
    rad = min(r, w * 0.5, h * 0.5)
    ctx.new_path()
    ctx.arc(x + w - rad, y + rad, rad, -math.pi * 0.5, 0.0)
    ctx.arc(x + w - rad, y + h - rad, rad, 0.0, math.pi * 0.5)
    ctx.arc(x + rad, y + h - rad, rad, math.pi * 0.5, math.pi)
    ctx.arc(x + rad, y + rad, rad, math.pi, math.pi * 1.5)
    ctx.close_path()


def _truncate_text(ctx: Any, text: str, max_w: float) -> str:
    if max_w <= 12 or ctx.text_extents(text).width <= max_w:
        return text
    ellipsis = "..."
    lo, hi = 0, len(text)
    best = ellipsis
    while lo <= hi:
        mid = (lo + hi) // 2
        cand = text[:mid].rstrip() + ellipsis
        if ctx.text_extents(cand).width <= max_w:
            best = cand
            lo = mid + 1
        else:
            hi = mid - 1
    return best


def _wrap_text(ctx: Any, text: str, max_w: float, max_lines: int = 2) -> list[str]:
    if not text:
        return []
    if max_w <= 12 or max_lines <= 1 or ctx.text_extents(text).width <= max_w:
        return [_truncate_text(ctx, text, max_w)]
    tokens = text.split()
    if len(tokens) <= 1:
        for sep in ("/", "·"):
            if sep in text:
                parts = [p.strip() for p in text.split(sep) if p.strip()]
                if len(parts) > 1:
                    tokens = [f"{p} {sep}" for p in parts[:-1]] + [parts[-1]]
                    break
    lines: list[str] = []
    cur = ""
    for i, tok in enumerate(tokens):
        cand = tok if not cur else f"{cur} {tok}"
        if ctx.text_extents(cand).width <= max_w:
            cur = cand
            continue
        if not cur:
            if len(lines) + 1 >= max_lines:
                return lines + [_truncate_text(ctx, " ".join(tokens[i:]), max_w)]
            lines.append(_truncate_text(ctx, tok, max_w))
            cur = ""
        else:
            lines.append(cur)
            if len(lines) + 1 >= max_lines:
                rem = " ".join(tokens[i:])
                return lines + [_truncate_text(ctx, rem, max_w)]
            cur = tok
    if cur:
        lines.append(_truncate_text(ctx, cur, max_w))
    return lines[:max_lines]


def build_controller_diagram_widget(
    title: str,
    ui: dict[str, str],
    callouts: dict[str, str] | None = None,
    supported_layouts: Sequence[str] | None = None,
    initial_layout: str = "xbox",
    nintendo_confirm_east: bool = True,
    extra_hints_fn: Callable[[str], list[str]] | None = None,
) -> tuple[Gtk.Widget, Gtk.Widget, Callable[[str | None, dict[str, str] | None], None]]:
    layouts = _normalize_layouts(supported_layouts)
    init_low = str(initial_layout or "").strip().lower()
    active_layout = init_low if init_low in layouts else layouts[0]
    state: dict[str, Any] = {"layout": active_layout, "syncing": False, "extra_hints": []}
    callout_map = dict(callouts or {})

    outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
    outer.add_css_class("card")
    outer.set_margin_top(6)
    outer.set_margin_bottom(6)
    outer.set_margin_start(6)
    outer.set_margin_end(6)

    header = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=10, margin_start=12, margin_end=12)
    title_lbl = Gtk.Label(label=title or ui["ui.controller.diagram_title"], xalign=0.0, hexpand=True, wrap=True)
    title_lbl.add_css_class("heading")
    header.append(title_lbl)

    toggle_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=0)
    toggle_box.add_css_class("linked")
    layout_buttons: dict[str, Gtk.ToggleButton] = {}
    first_btn: Gtk.ToggleButton | None = None
    for lay in layouts:
        btn = Gtk.ToggleButton(label=ui[_LAYOUT_LABEL_KEYS[lay]], active=(lay == active_layout))
        if first_btn is not None:
            btn.set_group(first_btn)
        else:
            first_btn = btn
        toggle_box.append(btn)
        layout_buttons[lay] = btn
    toggle_box.set_visible(len(layouts) > 1)
    header.append(toggle_box)
    outer.append(header)

    area = Gtk.DrawingArea()
    area.set_size_request(520, 248)
    area.set_content_height(248)
    area.set_hexpand(True)
    area.set_focusable(len(layouts) <= 1)

    extra_hints_lbl = Gtk.Label(xalign=0.5, justify=Gtk.Justification.CENTER, wrap=True, margin_start=12, margin_end=12)
    extra_hints_lbl.add_css_class("caption")
    extra_hints_lbl.add_css_class("dim-label")
    extra_hints_lbl.set_visible(False)

    hint_lbl = Gtk.Label(xalign=0.5, justify=Gtk.Justification.CENTER, wrap=True, margin_start=12, margin_end=12, margin_bottom=10)
    hint_lbl.add_css_class("caption")
    hint_lbl.add_css_class("dim-label")

    style_mgr = Adw.StyleManager.get_default()

    def _draw(_area: Gtk.DrawingArea, ctx: Any, w: int, h: int) -> None:
        import cairo  # type: ignore[import-not-found]

        layout = state["layout"]
        ps = layout == "playstation"
        nin = layout == "nintendo"
        dark = bool(style_mgr.get_dark())

        cx = w * 0.5
        cy = h * 0.46
        scale = max(0.5, min(w / 650.0, h / 230.0))

        def P(x: float, y: float) -> tuple[float, float]:
            return (cx + x * scale, cy + y * scale)

        if dark:
            body_top = (62 / 255.0, 62 / 255.0, 74 / 255.0)
            body_bot = (36 / 255.0, 36 / 255.0, 44 / 255.0)
            body_stroke = (108 / 255.0, 108 / 255.0, 126 / 255.0)
            trim_fill = (28 / 255.0, 28 / 255.0, 34 / 255.0, 125 / 255.0)
            grip_fill = (32 / 255.0, 34 / 255.0, 42 / 255.0, 170 / 255.0)
            well_fill = (24 / 255.0, 24 / 255.0, 30 / 255.0)
            face_fill = (24 / 255.0, 24 / 255.0, 30 / 255.0)
            bump_fill = (50 / 255.0, 50 / 255.0, 62 / 255.0)
            cap_top = (84 / 255.0, 84 / 255.0, 98 / 255.0)
            cap_bot = (52 / 255.0, 52 / 255.0, 62 / 255.0)
            cap_stroke = (132 / 255.0, 132 / 255.0, 152 / 255.0)
            line_col = (115 / 255.0, 115 / 255.0, 134 / 255.0)
            shadow_col = (0.0, 0.0, 0.0, 60 / 255.0)
            title_col = (238 / 255.0, 241 / 255.0, 246 / 255.0)
            sub_col = (176 / 255.0, 182 / 255.0, 196 / 255.0)
            guide_fill = (40 / 255.0, 40 / 255.0, 48 / 255.0)
            accent_col = (89 / 255.0, 158 / 255.0, 245 / 255.0)
        else:
            body_top = (246 / 255.0, 247 / 255.0, 251 / 255.0)
            body_bot = (218 / 255.0, 222 / 255.0, 232 / 255.0)
            body_stroke = (150 / 255.0, 156 / 255.0, 172 / 255.0)
            trim_fill = (46 / 255.0, 48 / 255.0, 58 / 255.0, 210 / 255.0)
            grip_fill = (68 / 255.0, 72 / 255.0, 84 / 255.0, 190 / 255.0)
            well_fill = (202 / 255.0, 207 / 255.0, 218 / 255.0)
            face_fill = (46 / 255.0, 50 / 255.0, 60 / 255.0)
            bump_fill = (212 / 255.0, 216 / 255.0, 228 / 255.0)
            cap_top = (250 / 255.0, 251 / 255.0, 254 / 255.0)
            cap_bot = (222 / 255.0, 226 / 255.0, 236 / 255.0)
            cap_stroke = (138 / 255.0, 144 / 255.0, 160 / 255.0)
            line_col = (142 / 255.0, 148 / 255.0, 164 / 255.0)
            shadow_col = (20 / 255.0, 25 / 255.0, 40 / 255.0, 30 / 255.0)
            title_col = (30 / 255.0, 34 / 255.0, 44 / 255.0)
            sub_col = (94 / 255.0, 100 / 255.0, 114 / 255.0)
            guide_fill = (248 / 255.0, 250 / 255.0, 254 / 255.0)
            accent_col = (46 / 255.0, 118 / 255.0, 214 / 255.0)

        def trace_body(dy: float = 0.0) -> None:
            def Q(x: float, y: float) -> tuple[float, float]:
                return (cx + x * scale, cy + (y + dy) * scale)

            ctx.new_path()
            if ps:
                ctx.move_to(*Q(-44, -54))
                _bezier(ctx, Q(-18, -54), Q(18, -54), Q(44, -54))
                _bezier(ctx, Q(72, -52), Q(96, -44), Q(102, -18))
                _bezier(ctx, Q(116, 20), Q(124, 56), Q(108, 74))
                _bezier(ctx, Q(96, 82), Q(78, 76), Q(66, 52))
                _bezier(ctx, Q(58, 36), Q(44, 32), Q(28, 32))
                _bezier(ctx, Q(10, 32), Q(-10, 32), Q(-28, 32))
                _bezier(ctx, Q(-44, 32), Q(-58, 36), Q(-66, 52))
                _bezier(ctx, Q(-78, 76), Q(-96, 82), Q(-108, 74))
                _bezier(ctx, Q(-124, 56), Q(-116, 20), Q(-102, -18))
                _bezier(ctx, Q(-96, -44), Q(-72, -52), Q(-44, -54))
            elif nin:
                ctx.move_to(*Q(-46, -52))
                _bezier(ctx, Q(-18, -55), Q(18, -55), Q(46, -52))
                _bezier(ctx, Q(76, -49), Q(96, -38), Q(102, -14))
                _bezier(ctx, Q(112, 18), Q(118, 52), Q(103, 69))
                _bezier(ctx, Q(92, 81), Q(76, 77), Q(65, 62))
                _bezier(ctx, Q(56, 50), Q(46, 44), Q(34, 42))
                _bezier(ctx, Q(14, 41), Q(-14, 41), Q(-34, 42))
                _bezier(ctx, Q(-46, 44), Q(-56, 50), Q(-65, 62))
                _bezier(ctx, Q(-76, 77), Q(-92, 81), Q(-103, 69))
                _bezier(ctx, Q(-118, 52), Q(-112, 18), Q(-102, -14))
                _bezier(ctx, Q(-96, -38), Q(-76, -49), Q(-46, -52))
            else:
                ctx.move_to(*Q(-42, -54))
                _bezier(ctx, Q(-16, -58), Q(16, -58), Q(42, -54))
                _bezier(ctx, Q(68, -52), Q(90, -44), Q(98, -20))
                _bezier(ctx, Q(112, 16), Q(122, 54), Q(108, 72))
                _bezier(ctx, Q(98, 82), Q(80, 78), Q(68, 62))
                _bezier(ctx, Q(59, 50), Q(50, 43), Q(38, 41))
                _bezier(ctx, Q(16, 39), Q(-16, 39), Q(-38, 41))
                _bezier(ctx, Q(-50, 43), Q(-59, 50), Q(-68, 62))
                _bezier(ctx, Q(-80, 78), Q(-98, 82), Q(-108, 72))
                _bezier(ctx, Q(-122, 54), Q(-112, 16), Q(-98, -20))
                _bezier(ctx, Q(-90, -44), Q(-68, -52), Q(-42, -54))
            ctx.close_path()

        def draw_shoulder(x0: float, x1: float, y0: float, y1: float, fill: tuple[float, float, float]) -> None:
            xm = (x0 + x1) * 0.5
            ctx.new_path()
            ctx.move_to(*P(x0, y1))
            _bezier(ctx, P(x0 + 2, y0), P(x1 - 2, y0), P(x1, y1))
            ctx.line_to(*P(xm, y1))
            ctx.close_path()
            ctx.set_source_rgb(*fill)
            ctx.fill_preserve()
            ctx.set_source_rgb(*body_stroke)
            ctx.set_line_width(1.2 * scale)
            ctx.stroke()

        # Triggers and bumpers
        draw_shoulder(-78, -44, -66, -54, well_fill)
        draw_shoulder(44, 78, -66, -54, well_fill)
        draw_shoulder(-86, -38, -58, -44, bump_fill)
        draw_shoulder(38, 86, -58, -44, bump_fill)

        # Drop shadow + body gradient
        trace_body(dy=3.5)
        ctx.set_source_rgba(*shadow_col)
        ctx.fill()

        trace_body()
        body_pat = cairo.LinearGradient(cx, cy - 58 * scale, cx, cy + 82 * scale)
        body_pat.add_color_stop_rgb(0.0, *body_top)
        body_pat.add_color_stop_rgb(1.0, *body_bot)
        ctx.set_source(body_pat)
        ctx.fill_preserve()

        # Layout-specific trim clipped to body
        ctx.save()
        ctx.clip()
        if ps:
            ctx.new_path()
            ctx.move_to(*P(-44, -10))
            _bezier(ctx, P(-24, -6), P(24, -6), P(44, -10))
            _bezier(ctx, P(62, -4), P(72, 20), P(64, 38))
            _bezier(ctx, P(48, 32), P(24, 32), P(0, 32))
            _bezier(ctx, P(-24, 32), P(-48, 32), P(-64, 38))
            _bezier(ctx, P(-72, 20), P(-62, -4), P(-44, -10))
            ctx.close_path()
            ctx.set_source_rgba(*trim_fill)
            ctx.fill()
        elif nin:
            for side in (-1.0, 1.0):
                ctx.new_path()
                ctx.move_to(*P(side * 76, -16))
                _bezier(ctx, P(side * 96, -12), P(side * 116, 20), P(side * 114, 76))
                ctx.line_to(*P(side * 66, 76))
                _bezier(ctx, P(side * 64, 36), P(side * 66, 4), P(side * 76, -16))
                ctx.close_path()
                ctx.set_source_rgba(*grip_fill)
                ctx.fill()
        ctx.restore()

        trace_body()
        ctx.set_source_rgb(*body_stroke)
        ctx.set_line_width(1.6 * scale)
        ctx.stroke()

        def draw_pill(pt: tuple[float, float], pw: float, ph: float, angle_deg: float) -> None:
            ctx.save()
            ctx.translate(pt[0], pt[1])
            if angle_deg:
                ctx.rotate(math.radians(angle_deg))
            _rounded_rect(ctx, -pw * 0.5, -ph * 0.5, pw, ph, min(pw, ph) * 0.5)
            ctx.set_source_rgb(*cap_top)
            ctx.fill_preserve()
            ctx.set_source_rgb(*cap_stroke)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()
            ctx.restore()

        lt_pt = P(-60, -60)
        lb_pt = P(-62, -50)
        rt_pt = P(60, -60)
        rb_pt = P(62, -50)
        if ps:
            view_pt = P(-43, -34)
            menu_pt = P(43, -34)
            ls_pt = P(-36, 12)
            dpad_pt = P(-66, -16)
            face_pt = P(66, -16)
            rs_pt = P(36, 12)
        elif nin:
            view_pt = P(-21, -28)
            menu_pt = P(21, -28)
            ls_pt = P(-54, -14)
            dpad_pt = P(-30, 18)
            face_pt = P(54, -14)
            rs_pt = P(30, 18)
        else:
            view_pt = P(-18, -18)
            menu_pt = P(18, -18)
            ls_pt = P(-54, -14)
            dpad_pt = P(-30, 18)
            face_pt = P(54, -14)
            rs_pt = P(30, 18)

        if ps:
            ctx.new_path()
            ctx.move_to(*P(-34, -52))
            ctx.line_to(*P(34, -52))
            ctx.line_to(*P(29, -18))
            ctx.line_to(*P(-29, -18))
            ctx.close_path()
            ctx.set_source_rgb(*well_fill)
            ctx.fill_preserve()
            ctx.set_source_rgb(*accent_col)
            ctx.set_line_width(1.5 * scale)
            ctx.stroke()

            draw_pill(view_pt, 5.0 * scale, 10.0 * scale, -14.0)
            draw_pill(menu_pt, 5.0 * scale, 10.0 * scale, 14.0)

            psb = P(0, 12)
            ctx.arc(psb[0], psb[1], 6.0 * scale, 0, math.tau)
            ctx.set_source_rgb(*cap_top)
            ctx.fill_preserve()
            ctx.set_source_rgb(*cap_stroke)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()

            ctx.set_source_rgb(*body_stroke)
            for row_i in range(2):
                for col_i in range(-2, 3):
                    dp = P(col_i * 3.8, -6.0 + row_i * 3.5)
                    ctx.arc(dp[0], dp[1], 0.9 * scale, 0, math.tau)
                    ctx.fill()
        elif nin:
            draw_pill(view_pt, 10.0 * scale, 5.2 * scale, 0.0)
            draw_pill(menu_pt, 10.0 * scale, 5.2 * scale, 0.0)
            ctx.select_font_face("Sans", 0, 1)
            ctx.set_font_size(max(6.5, 7.5 * scale))
            ctx.set_source_rgb(*title_col)
            for pt, sym in ((view_pt, "-"), (menu_pt, "+")):
                ext = ctx.text_extents(sym)
                ctx.move_to(pt[0] - ext.width * 0.5 - ext.x_bearing, pt[1] + ext.height * 0.5 - 0.5 * scale)
                ctx.show_text(sym)

            cap_pt = P(-14, -8)
            _rounded_rect(ctx, cap_pt[0] - 4.8 * scale, cap_pt[1] - 4.8 * scale, 9.6 * scale, 9.6 * scale, 2.0 * scale)
            ctx.set_source_rgb(*cap_top)
            ctx.fill_preserve()
            ctx.set_source_rgb(*cap_stroke)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()

            home_pt = P(14, -8)
            ctx.arc(home_pt[0], home_pt[1], 5.6 * scale, 0, math.tau)
            ctx.set_source_rgb(*guide_fill)
            ctx.fill_preserve()
            ctx.set_source_rgb(*accent_col)
            ctx.set_line_width(1.4 * scale)
            ctx.stroke()
        else:
            gx, gy = P(0, -38)
            ctx.arc(gx, gy, 10.0 * scale, 0, math.tau)
            ctx.set_source_rgb(*guide_fill)
            ctx.fill_preserve()
            ctx.set_source_rgb(*accent_col)
            ctx.set_line_width(1.8 * scale)
            ctx.stroke()
            for pt in (view_pt, menu_pt):
                ctx.arc(pt[0], pt[1], 5.2 * scale, 0, math.tau)
                ctx.set_source_rgb(*cap_top)
                ctx.fill_preserve()
                ctx.set_source_rgb(*cap_stroke)
                ctx.set_line_width(1.0 * scale)
                ctx.stroke()
            draw_pill(P(0, -6), 9.0 * scale, 4.5 * scale, 0.0)

        # Analog sticks
        for pt in (ls_pt, rs_pt):
            ro = 16.5 * scale
            ri = 11.2 * scale
            rr = 7.4 * scale
            ctx.arc(pt[0], pt[1], ro, 0, math.tau)
            ctx.set_source_rgb(*well_fill)
            ctx.fill_preserve()
            ctx.set_source_rgba(*cap_stroke, 0.36)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()

            cap_pat = cairo.LinearGradient(pt[0], pt[1] - ri, pt[0], pt[1] + ri)
            cap_pat.add_color_stop_rgb(0.0, *cap_top)
            cap_pat.add_color_stop_rgb(1.0, *cap_bot)
            ctx.arc(pt[0], pt[1], ri, 0, math.tau)
            ctx.set_source(cap_pat)
            ctx.fill_preserve()
            ctx.set_source_rgb(*cap_stroke)
            ctx.set_line_width(1.2 * scale)
            ctx.stroke()

            ctx.arc(pt[0], pt[1], rr, 0, math.tau)
            ctx.set_source_rgba(*cap_stroke, 0.38)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()

        # D-pad
        if ps:
            arrows = [
                [(-4.5, -14), (4.5, -14), (4.5, -6.5), (0, -2.5), (-4.5, -6.5)],
                [(-4.5, 14), (4.5, 14), (4.5, 6.5), (0, 2.5), (-4.5, 6.5)],
                [(-14, -4.5), (-14, 4.5), (-6.5, 4.5), (-2.5, 0), (-6.5, -4.5)],
                [(14, -4.5), (14, 4.5), (6.5, 4.5), (2.5, 0), (6.5, -4.5)],
            ]
            for poly in arrows:
                ctx.new_path()
                for idx, (dx, dy) in enumerate(poly):
                    px, py = dpad_pt[0] + dx * scale, dpad_pt[1] + dy * scale
                    if idx == 0:
                        ctx.move_to(px, py)
                    else:
                        ctx.line_to(px, py)
                ctx.close_path()
                ctx.set_source_rgb(*cap_top)
                ctx.fill_preserve()
                ctx.set_source_rgb(*cap_stroke)
                ctx.set_line_width(1.0 * scale)
                ctx.stroke()
        else:
            dish = 15.5 * scale
            ctx.arc(dpad_pt[0], dpad_pt[1], dish, 0, math.tau)
            ctx.set_source_rgb(*well_fill)
            ctx.fill_preserve()
            ctx.set_source_rgba(*cap_stroke, 0.40)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()
            a, b = 4.6 * scale, 12.2 * scale
            pts = [
                (-a, -b), (a, -b), (a, -a), (b, -a),
                (b, a), (a, a), (a, b), (-a, b),
                (-a, a), (-b, a), (-b, -a), (-a, -a),
            ]
            ctx.new_path()
            for idx, (dx, dy) in enumerate(pts):
                if idx == 0:
                    ctx.move_to(dpad_pt[0] + dx, dpad_pt[1] + dy)
                else:
                    ctx.line_to(dpad_pt[0] + dx, dpad_pt[1] + dy)
            ctx.close_path()
            ctx.set_source_rgb(*cap_top)
            ctx.fill_preserve()
            ctx.set_source_rgb(*cap_stroke)
            ctx.set_line_width(1.0 * scale)
            ctx.stroke()

        # Face buttons
        fd = 13.5 * scale
        if ps:
            faces = [
                (face_pt[0], face_pt[1] - fd, "△", (64 / 255.0, 214 / 255.0, 178 / 255.0)),
                (face_pt[0] - fd, face_pt[1], "□", (228 / 255.0, 128 / 255.0, 210 / 255.0)),
                (face_pt[0] + fd, face_pt[1], "○", (238 / 255.0, 108 / 255.0, 118 / 255.0)),
                (face_pt[0], face_pt[1] + fd, "×", (116 / 255.0, 168 / 255.0, 246 / 255.0)),
            ]
        elif nin:
            faces = [
                (face_pt[0], face_pt[1] - fd, "X", (91 / 255.0, 143 / 255.0, 249 / 255.0)),
                (face_pt[0] - fd, face_pt[1], "Y", (92 / 255.0, 205 / 255.0, 118 / 255.0)),
                (face_pt[0] + fd, face_pt[1], "A", (235 / 255.0, 95 / 255.0, 105 / 255.0)),
                (face_pt[0], face_pt[1] + fd, "B", (240 / 255.0, 200 / 255.0, 72 / 255.0)),
            ]
        else:
            faces = [
                (face_pt[0], face_pt[1] - fd, "Y", (240 / 255.0, 200 / 255.0, 72 / 255.0)),
                (face_pt[0] - fd, face_pt[1], "X", (90 / 255.0, 165 / 255.0, 245 / 255.0)),
                (face_pt[0] + fd, face_pt[1], "B", (235 / 255.0, 95 / 255.0, 105 / 255.0)),
                (face_pt[0], face_pt[1] + fd, "A", (92 / 255.0, 205 / 255.0, 118 / 255.0)),
            ]
        fr = 7.2 * scale
        ctx.select_font_face("Sans", 0, 1)
        ctx.set_font_size(max(7.5, 8.8 * scale))
        for fx, fy, glyph, col in faces:
            ctx.arc(fx, fy, fr, 0, math.tau)
            ctx.set_source_rgb(*face_fill)
            ctx.fill_preserve()
            ctx.set_source_rgba(*col, 0.85 if dark else 0.95)
            ctx.set_line_width(1.4 * scale)
            ctx.stroke()
            ctx.set_source_rgb(*col)
            ext = ctx.text_extents(glyph)
            ctx.move_to(fx - ext.width * 0.5 - ext.x_bearing, fy + ext.height * 0.5)
            ctx.show_text(glyph)

        # Callouts
        skeys = _slot_keys(layout)
        left_x = cx - 124.0 * scale
        right_x = cx + 124.0 * scale
        left_items = [
            (lt_pt, cy - 68 * scale, ui[skeys["L2"]], callout_map.get("L2", "")),
            (lb_pt, cy - 34 * scale, ui[skeys["L1"]], callout_map.get("L1", "")),
            (view_pt, cy, ui[skeys["View"]], callout_map.get("View", "")),
            (ls_pt, cy + 35 * scale, ui[skeys["LeftStick"]], callout_map.get("LeftStick", "")),
            (dpad_pt, cy + 72 * scale, ui[skeys["Dpad"]], callout_map.get("Dpad", "")),
        ]
        right_items = [
            (rt_pt, cy - 68 * scale, ui[skeys["R2"]], callout_map.get("R2", "")),
            (rb_pt, cy - 34 * scale, ui[skeys["R1"]], callout_map.get("R1", "")),
            (menu_pt, cy, ui[skeys["Menu"]], callout_map.get("Menu", "")),
            (face_pt, cy + 35 * scale, ui[skeys["Face"]], callout_map.get("Face", "")),
            (rs_pt, cy + 72 * scale, ui[skeys["RightStick"]], callout_map.get("RightStick", "")),
        ]

        def draw_callout(anchor: tuple[float, float], edge_x: float, ly: float, align_right: bool, lbl: str, sub: str) -> None:
            elbow = edge_x + (10 * scale if align_right else -10 * scale)
            ctx.set_source_rgb(*line_col)
            ctx.set_line_width(1.0)
            ctx.move_to(*anchor)
            ctx.line_to(elbow, ly)
            ctx.line_to(edge_x, ly)
            ctx.stroke()
            ctx.arc(anchor[0], anchor[1], 2.5 * scale, 0, math.tau)
            ctx.set_source_rgb(*accent_col)
            ctx.fill()

            pad = 6 * scale
            max_w = max(40.0, (edge_x - pad - 4.0) if align_right else (w - (edge_x + pad) - 4.0))

            ctx.select_font_face("Sans", 0, 0)
            ctx.set_font_size(max(9.0, 9.8 * scale))
            sub_lines = _wrap_text(ctx, sub, max_w, max_lines=2) if sub else []

            ctx.select_font_face("Sans", 0, 1)
            ctx.set_font_size(max(10.0, 11.2 * scale))
            ctx.set_source_rgb(*title_col)
            shown_lbl = _truncate_text(ctx, lbl, max_w)
            ext = ctx.text_extents(shown_lbl)
            tx = (edge_x - pad - ext.width) if align_right else (edge_x + pad)
            if not sub_lines:
                ty = ly + 4 * scale
            elif len(sub_lines) > 1:
                ty = ly - 2 * scale
            else:
                ty = ly
            ctx.move_to(tx, ty)
            ctx.show_text(shown_lbl)
            if sub_lines:
                ctx.select_font_face("Sans", 0, 0)
                ctx.set_font_size(max(9.0, 9.8 * scale))
                ctx.set_source_rgb(*sub_col)
                for idx, sline in enumerate(sub_lines):
                    ext2 = ctx.text_extents(sline)
                    sx = (edge_x - pad - ext2.width) if align_right else (edge_x + pad)
                    sy = (ly + (9 if idx == 0 else 20) * scale) if len(sub_lines) > 1 else (ly + 11 * scale)
                    ctx.move_to(sx, sy)
                    ctx.show_text(sline)

        for anchor, ly, lbl, sub in left_items:
            draw_callout(anchor, left_x, ly, True, lbl, sub)
        for anchor, ly, lbl, sub in right_items:
            draw_callout(anchor, right_x, ly, False, lbl, sub)

    def _compute_extra_hints(lay: str) -> list[str]:
        if extra_hints_fn is None:
            return []
        return [str(line) for line in (extra_hints_fn(lay) or []) if str(line).strip()]

    def _update_meta() -> None:
        lay = state["layout"]
        layout_lbl = ui[_LAYOUT_LABEL_KEYS[lay]]
        extra_lines = _compute_extra_hints(lay)
        state["extra_hints"] = extra_lines
        extra_hints_lbl.set_label("\n".join(extra_lines))
        extra_hints_lbl.set_visible(bool(extra_lines))
        hint_lbl.set_label(ui[_hint_key(lay, nintendo_confirm_east)])
        skeys = _slot_keys(lay)
        parts = [
            f"{ui[skeys['L2']]} {callout_map.get('L2', '')}".strip(),
            f"{ui[skeys['L1']]} {callout_map.get('L1', '')}".strip(),
            f"{ui[skeys['View']]} {callout_map.get('View', '')}".strip(),
            f"{ui[skeys['LeftStick']]} {callout_map.get('LeftStick', '')}".strip(),
            f"{ui[skeys['Dpad']]} {callout_map.get('Dpad', '')}".strip(),
            f"{ui[skeys['R2']]} {callout_map.get('R2', '')}".strip(),
            f"{ui[skeys['R1']]} {callout_map.get('R1', '')}".strip(),
            f"{ui[skeys['Menu']]} {callout_map.get('Menu', '')}".strip(),
            f"{ui[skeys['Face']]} {callout_map.get('Face', '')}".strip(),
            f"{ui[skeys['RightStick']]} {callout_map.get('RightStick', '')}".strip(),
        ]
        area.update_property(
            [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
            [f"{title or ui['ui.controller.diagram_title']}: {layout_lbl}", ", ".join(parts)],
        )

    area.set_draw_func(_draw)
    _update_meta()
    outer.append(area)
    outer.append(extra_hints_lbl)
    outer.append(hint_lbl)

    dark_handler_id = style_mgr.connect("notify::dark", lambda *_args: area.queue_draw())
    outer.connect("destroy", lambda *_args: style_mgr.disconnect(dark_handler_id))

    def _on_toggled(btn: Gtk.ToggleButton, lay: str) -> None:
        if state["syncing"] or not btn.get_active():
            return
        if state["layout"] == lay:
            return
        state["layout"] = lay
        _update_meta()
        area.queue_draw()

    for lay, btn in layout_buttons.items():
        btn.connect("toggled", _on_toggled, lay)

    def _update(layout: str | None = None, new_callouts: dict[str, str] | None = None) -> None:
        changed = False
        if layout is not None:
            low = str(layout).strip().lower()
            if low in layouts and low != state["layout"]:
                state["syncing"] = True
                try:
                    state["layout"] = low
                    for k, b in layout_buttons.items():
                        b.set_active(k == low)
                finally:
                    state["syncing"] = False
                changed = True
        if new_callouts is not None:
            nxt = dict(new_callouts)
            if nxt != callout_map:
                callout_map.clear()
                callout_map.update(nxt)
                changed = True
        extra_changed = _compute_extra_hints(state["layout"]) != state["extra_hints"]
        if changed or extra_changed:
            _update_meta()
        if changed:
            area.queue_draw()

    focus_w: Gtk.Widget = first_btn if (len(layouts) > 1 and first_btn is not None) else area
    return outer, focus_w, _update
