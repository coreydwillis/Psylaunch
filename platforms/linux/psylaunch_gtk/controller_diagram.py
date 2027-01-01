"""Clean-room vector controller diagram widget for Xbox and PlayStation layouts (GTK 4 + Cairo)."""
from __future__ import annotations

import math
from typing import Any

import gi

gi.require_version("Gtk", "4.0")
from gi.repository import Gtk  # noqa: E402


def _bezier(ctx: Any, p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], p3: tuple[float, float]) -> None:
    ctx.curve_to(p1[0], p1[1], p2[0], p2[1], p3[0], p3[1])


def build_controller_diagram_widget(
    title: str,
    ui: dict[str, str],
    callouts: dict[str, str] | None = None,
    default_playstation: bool = False,
) -> tuple[Gtk.Widget, Gtk.Widget, Any]:
    state = {"playstation": default_playstation}
    callout_map = dict(callouts or {})

    outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
    outer.add_css_class("card")
    outer.set_margin_top(6)
    outer.set_margin_bottom(6)
    outer.set_margin_start(6)
    outer.set_margin_end(6)

    header = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=10, margin_start=12, margin_end=12)
    title_lbl = Gtk.Label(label=title or ui["ui.controller.diagram_title"], xalign=0.0, hexpand=True)
    title_lbl.add_css_class("heading")
    header.append(title_lbl)

    toggle_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=0)
    toggle_box.add_css_class("linked")
    btn_xbox = Gtk.ToggleButton(label=ui["ui.controller.layout_xbox"], active=not default_playstation)
    btn_ps = Gtk.ToggleButton(label=ui["ui.controller.layout_playstation"], active=default_playstation)
    btn_ps.set_group(btn_xbox)
    toggle_box.append(btn_xbox)
    toggle_box.append(btn_ps)
    header.append(toggle_box)
    outer.append(header)

    area = Gtk.DrawingArea()
    area.set_content_height(250)
    area.set_hexpand(True)

    def _draw(_area: Gtk.DrawingArea, ctx: Any, w: int, h: int) -> None:
        ps = state["playstation"]
        cx = w * 0.5
        cy = h * 0.5
        scale = max(0.5, min(w / 620.0, h / 230.0))

        def P(x: float, y: float) -> tuple[float, float]:
            return (cx + x * scale, cy + y * scale)

        # Shoulders / triggers
        def draw_shoulder(x0: float, x1: float, y0: float, y1: float, fill: tuple[float, float, float]) -> None:
            xm = (x0 + x1) * 0.5
            ctx.new_path()
            p0 = P(x0, y1)
            ctx.move_to(*p0)
            _bezier(ctx, p0, P(x0 + 2, y0), P(x1 - 2, y0), P(x1, y1))
            ctx.line_to(*P(xm, y1))
            ctx.close_path()
            ctx.set_source_rgb(*fill)
            ctx.fill_preserve()
            ctx.set_source_rgb(0.45, 0.47, 0.54)
            ctx.set_line_width(1.2 * scale)
            ctx.stroke()

        draw_shoulder(-78, -44, -66, -54, (0.14, 0.15, 0.18))
        draw_shoulder(44, 78, -66, -54, (0.14, 0.15, 0.18))
        draw_shoulder(-86, -38, -58, -44, (0.24, 0.25, 0.30))
        draw_shoulder(38, 86, -58, -44, (0.24, 0.25, 0.30))

        # Body silhouette
        ctx.new_path()
        if ps:
            ctx.move_to(*P(-40, -52))
            _bezier(ctx, P(-40, -52), P(-16, -54), P(16, -54), P(40, -52))
            _bezier(ctx, P(40, -52), P(70, -50), P(92, -38), P(102, -12))
            _bezier(ctx, P(102, -12), P(114, 22), P(122, 62), P(106, 78))
            _bezier(ctx, P(106, 78), P(95, 86), P(80, 76), P(70, 54))
            _bezier(ctx, P(70, 54), P(60, 36), P(48, 32), P(28, 32))
            _bezier(ctx, P(28, 32), P(10, 32), P(-10, 32), P(-28, 32))
            _bezier(ctx, P(-28, 32), P(-48, 32), P(-60, 36), P(-70, 54))
            _bezier(ctx, P(-70, 54), P(-80, 76), P(-95, 86), P(-106, 78))
            _bezier(ctx, P(-106, 78), P(-122, 62), P(-114, 22), P(-102, -12))
            _bezier(ctx, P(-102, -12), P(-92, -38), P(-70, -50), P(-40, -52))
        else:
            ctx.move_to(*P(-42, -54))
            _bezier(ctx, P(-42, -54), P(-16, -58), P(16, -58), P(42, -54))
            _bezier(ctx, P(42, -54), P(68, -52), P(90, -44), P(98, -20))
            _bezier(ctx, P(98, -20), P(112, 16), P(122, 54), P(108, 72))
            _bezier(ctx, P(108, 72), P(98, 82), P(80, 78), P(68, 62))
            _bezier(ctx, P(68, 62), P(56, 44), P(44, 34), P(26, 32))
            _bezier(ctx, P(26, 32), P(10, 30), P(-10, 30), P(-26, 32))
            _bezier(ctx, P(-26, 32), P(-44, 34), P(-56, 44), P(-68, 62))
            _bezier(ctx, P(-68, 62), P(-80, 78), P(-98, 82), P(-108, 72))
            _bezier(ctx, P(-108, 72), P(-122, 54), P(-112, 16), P(-98, -20))
            _bezier(ctx, P(-98, -20), P(-90, -44), P(-68, -52), P(-42, -54))
        ctx.close_path()
        ctx.set_source_rgb(0.22, 0.23, 0.28)
        ctx.fill_preserve()
        ctx.set_source_rgb(0.48, 0.50, 0.58)
        ctx.set_line_width(1.6 * scale)
        ctx.stroke()

        lt_pt = P(-60, -60)
        lb_pt = P(-62, -50)
        rt_pt = P(60, -60)
        rb_pt = P(62, -50)
        view_pt = P(-43, -34) if ps else P(-18, -18)
        menu_pt = P(43, -34) if ps else P(18, -18)
        ls_pt = P(-36, 12) if ps else P(-54, -14)
        dpad_pt = P(-66, -16) if ps else P(-30, 18)
        face_pt = P(66, -16) if ps else P(54, -14)
        rs_pt = P(36, 12) if ps else P(30, 18)

        if ps:
            ctx.new_path()
            ctx.move_to(*P(-34, -52))
            ctx.line_to(*P(34, -52))
            ctx.line_to(*P(29, -18))
            ctx.line_to(*P(-29, -18))
            ctx.close_path()
            ctx.set_source_rgb(0.12, 0.13, 0.16)
            ctx.fill_preserve()
            ctx.set_source_rgb(0.35, 0.62, 0.96)
            ctx.set_line_width(1.5 * scale)
            ctx.stroke()
        else:
            gx, gy = P(0, -38)
            ctx.arc(gx, gy, 9.5 * scale, 0, math.tau)
            ctx.set_source_rgb(0.18, 0.20, 0.24)
            ctx.fill_preserve()
            ctx.set_source_rgb(0.35, 0.62, 0.96)
            ctx.set_line_width(1.8 * scale)
            ctx.stroke()

        # Sticks
        for pt in (ls_pt, rs_pt):
            ctx.arc(pt[0], pt[1], 16.0 * scale, 0, math.tau)
            ctx.set_source_rgb(0.11, 0.12, 0.14)
            ctx.fill()
            ctx.arc(pt[0], pt[1], 12.0 * scale, 0, math.tau)
            ctx.set_source_rgb(0.30, 0.31, 0.37)
            ctx.fill_preserve()
            ctx.set_source_rgb(0.55, 0.57, 0.64)
            ctx.set_line_width(1.2 * scale)
            ctx.stroke()

        # D-pad
        ctx.arc(dpad_pt[0], dpad_pt[1], 16.0 * scale, 0, math.tau)
        ctx.set_source_rgb(0.11, 0.12, 0.14)
        ctx.fill()
        if ps:
            d, sz = 8.5 * scale, 4.0 * scale
            for dx, dy in ((0, -d), (0, d), (-d, 0), (d, 0)):
                ctx.rectangle(dpad_pt[0] + dx - sz, dpad_pt[1] + dy - sz, sz * 2, sz * 2)
                ctx.set_source_rgb(0.32, 0.34, 0.40)
                ctx.fill()
        else:
            arm, thick = 12.0 * scale, 4.2 * scale
            ctx.rectangle(dpad_pt[0] - thick, dpad_pt[1] - arm, thick * 2, arm * 2)
            ctx.rectangle(dpad_pt[0] - arm, dpad_pt[1] - thick, arm * 2, thick * 2)
            ctx.set_source_rgb(0.32, 0.34, 0.40)
            ctx.fill()

        # Face buttons
        fd = 13.5 * scale
        faces = (
            [
                (face_pt[0], face_pt[1] - fd, "△", (0.25, 0.84, 0.70)),
                (face_pt[0] - fd, face_pt[1], "□", (0.89, 0.50, 0.82)),
                (face_pt[0] + fd, face_pt[1], "○", (0.93, 0.42, 0.46)),
                (face_pt[0], face_pt[1] + fd, "×", (0.45, 0.66, 0.96)),
            ]
            if ps
            else [
                (face_pt[0], face_pt[1] - fd, "Y", (0.94, 0.78, 0.28)),
                (face_pt[0] - fd, face_pt[1], "X", (0.35, 0.65, 0.96)),
                (face_pt[0] + fd, face_pt[1], "B", (0.92, 0.37, 0.41)),
                (face_pt[0], face_pt[1] + fd, "A", (0.36, 0.80, 0.46)),
            ]
        )
        r = 7.2 * scale
        ctx.select_font_face("Sans", 0, 1)
        ctx.set_font_size(max(8.0, 9.0 * scale))
        for fx, fy, glyph, col in faces:
            ctx.arc(fx, fy, r, 0, math.tau)
            ctx.set_source_rgb(0.11, 0.12, 0.14)
            ctx.fill_preserve()
            ctx.set_source_rgb(*col)
            ctx.set_line_width(1.6 * scale)
            ctx.stroke()
            ext = ctx.text_extents(glyph)
            ctx.move_to(fx - ext.width * 0.5 - ext.x_bearing, fy + ext.height * 0.5)
            ctx.show_text(glyph)

        # Callouts
        left_x = cx - 134.0 * scale
        right_x = cx + 134.0 * scale
        left_items = [
            (lt_pt, cy - 64 * scale, ui["ui.controller.slot_l2_ps" if ps else "ui.controller.slot_l2_xbox"], callout_map.get("L2", "")),
            (lb_pt, cy - 32 * scale, ui["ui.controller.slot_l1_ps" if ps else "ui.controller.slot_l1_xbox"], callout_map.get("L1", "")),
            (view_pt, cy + 2 * scale, ui["ui.controller.slot_view_ps" if ps else "ui.controller.slot_view_xbox"], callout_map.get("View", "")),
            (ls_pt, cy + 36 * scale, ui["ui.controller.slot_left_stick"], callout_map.get("LeftStick", "")),
            (dpad_pt, cy + 70 * scale, ui["ui.controller.slot_dpad"], callout_map.get("Dpad", "")),
        ]
        right_items = [
            (rt_pt, cy - 64 * scale, ui["ui.controller.slot_r2_ps" if ps else "ui.controller.slot_r2_xbox"], callout_map.get("R2", "")),
            (rb_pt, cy - 32 * scale, ui["ui.controller.slot_r1_ps" if ps else "ui.controller.slot_r1_xbox"], callout_map.get("R1", "")),
            (menu_pt, cy + 2 * scale, ui["ui.controller.slot_menu_ps" if ps else "ui.controller.slot_menu_xbox"], callout_map.get("Menu", "")),
            (face_pt, cy + 36 * scale, ui["ui.controller.slot_face_ps" if ps else "ui.controller.slot_face_xbox"], callout_map.get("Face", "")),
            (rs_pt, cy + 70 * scale, ui["ui.controller.slot_right_stick"], callout_map.get("RightStick", "")),
        ]

        def draw_callout(anchor: tuple[float, float], edge_x: float, ly: float, align_right: bool, lbl: str, sub: str) -> None:
            elbow = edge_x + (10 * scale if align_right else -10 * scale)
            ctx.set_source_rgb(0.55, 0.57, 0.65)
            ctx.set_line_width(1.0)
            ctx.move_to(*anchor)
            ctx.line_to(elbow, ly)
            ctx.line_to(edge_x, ly)
            ctx.stroke()
            ctx.arc(anchor[0], anchor[1], 2.5 * scale, 0, math.tau)
            ctx.set_source_rgb(0.35, 0.62, 0.96)
            ctx.fill()

            ctx.select_font_face("Sans", 0, 1)
            ctx.set_font_size(max(10.0, 11.0 * scale))
            ctx.set_source_rgb(0.92, 0.93, 0.96)
            ext = ctx.text_extents(lbl)
            tx = (edge_x - 6 * scale - ext.width) if align_right else (edge_x + 6 * scale)
            ty = ly + (0 if sub else 4 * scale)
            ctx.move_to(tx, ty)
            ctx.show_text(lbl)
            if sub:
                ctx.select_font_face("Sans", 0, 0)
                ctx.set_font_size(max(9.5, 10.0 * scale))
                ctx.set_source_rgb(0.68, 0.70, 0.76)
                ext2 = ctx.text_extents(sub)
                sx = (edge_x - 6 * scale - ext2.width) if align_right else (edge_x + 6 * scale)
                ctx.move_to(sx, ly + 12 * scale)
                ctx.show_text(sub)

        for anchor, ly, lbl, sub in left_items:
            draw_callout(anchor, left_x, ly, True, lbl, sub)
        for anchor, ly, lbl, sub in right_items:
            draw_callout(anchor, right_x, ly, False, lbl, sub)

    def _update_a11y() -> None:
        ps = state["playstation"]
        layout_lbl = ui["ui.controller.layout_playstation" if ps else "ui.controller.layout_xbox"]
        parts = [
            f"{ui['ui.controller.slot_l2_ps' if ps else 'ui.controller.slot_l2_xbox']} {callout_map.get('L2', '')}".strip(),
            f"{ui['ui.controller.slot_l1_ps' if ps else 'ui.controller.slot_l1_xbox']} {callout_map.get('L1', '')}".strip(),
            f"{ui['ui.controller.slot_view_ps' if ps else 'ui.controller.slot_view_xbox']} {callout_map.get('View', '')}".strip(),
            f"{ui['ui.controller.slot_left_stick']} {callout_map.get('LeftStick', '')}".strip(),
            f"{ui['ui.controller.slot_dpad']} {callout_map.get('Dpad', '')}".strip(),
            f"{ui['ui.controller.slot_r2_ps' if ps else 'ui.controller.slot_r2_xbox']} {callout_map.get('R2', '')}".strip(),
            f"{ui['ui.controller.slot_r1_ps' if ps else 'ui.controller.slot_r1_xbox']} {callout_map.get('R1', '')}".strip(),
            f"{ui['ui.controller.slot_menu_ps' if ps else 'ui.controller.slot_menu_xbox']} {callout_map.get('Menu', '')}".strip(),
            f"{ui['ui.controller.slot_face_ps' if ps else 'ui.controller.slot_face_xbox']} {callout_map.get('Face', '')}".strip(),
            f"{ui['ui.controller.slot_right_stick']} {callout_map.get('RightStick', '')}".strip(),
        ]
        area.update_property(
            [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
            [f"{title or ui['ui.controller.diagram_title']}: {layout_lbl}", ", ".join(parts)],
        )

    area.set_draw_func(_draw)
    _update_a11y()
    outer.append(area)

    def _on_toggled(_b) -> None:
        state["playstation"] = btn_ps.get_active()
        _update_a11y()
        area.queue_draw()

    def _set_playstation(ps: bool) -> None:
        if state["playstation"] == bool(ps):
            return
        state["playstation"] = bool(ps)
        btn_ps.set_active(bool(ps))
        btn_xbox.set_active(not bool(ps))
        _update_a11y()
        area.queue_draw()

    btn_xbox.connect("toggled", _on_toggled)
    btn_ps.connect("toggled", _on_toggled)
    return outer, btn_xbox, _set_playstation
