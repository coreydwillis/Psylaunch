"""Generic GTK 4 + libadwaita builders for all 11 Psylaunch control primitives."""
from __future__ import annotations

from dataclasses import dataclass
import math
import os
from pathlib import Path
import struct
from typing import Any, Callable

import gi

gi.require_version("Gtk", "4.0")
gi.require_version("Adw", "1")
from gi.repository import Adw, Gdk, Gio, GLib, Gtk, Pango  # noqa: E402

from psylaunch_core.addons import compute_mod_conflicts, discover_mods, import_mod_zip, is_safe_mod_thumbnail, merge_discovered_mods  # noqa: E402
from psylaunch_core.drivers import RuntimeSession, format_number  # noqa: E402
from psylaunch_core.manifest import ChoiceOption, _json_equals, ui_text  # noqa: E402
from psylaunch_core.ui_tree import format_control_value, normalize_control_value  # noqa: E402


@dataclass
class ControlBinding:
    id: str
    type: str
    title: str
    subtitle: str
    choices: tuple[ChoiceOption, ...]
    unit: str
    button_label: str
    placeholder: str
    picker_mode: str
    min_value: float | None
    max_value: float | None
    step: float | None
    builtin_action: str | None
    action_id: str | None
    getter: Callable[[], Any]
    setter: Callable[[Any], None]
    is_visible: Callable[[], bool]
    is_enabled: Callable[[], bool]
    actions: tuple[Any, ...] = ()
    presets: tuple[Any, ...] = ()
    callouts: dict[str, str] | None = None
    link_key: str | None = None
    binding_control_id: str | None = None
    subtitle_preview: dict[str, str] | None = None
    supported_types: tuple[str, ...] = ()
    diagram_layout_fn: Callable[[], str] | None = None
    diagram_callouts_fn: Callable[[], dict[str, str]] | None = None
    diagram_extra_hints_fn: Callable[[str], list[str]] | None = None
    nintendo_confirm_east: bool = True
    details_pane: bool = False
    show_conflicts: bool = False
    allow_zip_drop: bool = False
    on_status: Callable[[str], None] | None = None


class RenderedControl:
    """Wraps a live GTK widget plus metadata for state refresh and UI-tree inspection."""

    def __init__(
        self,
        binding: ControlBinding,
        widget: Gtk.Widget,
        focus_widget: Gtk.Widget,
        refresh_fn: Callable[[Any], None],
        ui_strings: dict[str, str],
        data_dir: Path,
        game_dir_fn: Callable[[], Path],
        game_ready_fn: Callable[[], bool],
    ) -> None:
        self.binding = binding
        self.widget = widget
        self.focus_widget = focus_widget
        self._refresh_fn = refresh_fn
        self._ui_strings = ui_strings
        self._data_dir = data_dir
        self._game_dir_fn = game_dir_fn
        self._game_ready_fn = game_ready_fn
        self.accessible_label = binding.title
        self.accessible_description = ""

    def refresh(self) -> None:
        vis = bool(self.binding.is_visible())
        en = bool(self.binding.is_enabled())
        raw = self.binding.getter()
        self.widget.set_visible(vis)
        self.widget.set_sensitive(en)
        self._refresh_fn(raw)
        norm = normalize_control_value(
            self.binding.type,
            raw,
            builtin_action=self.binding.builtin_action,
            data_dir=self._data_dir,
            game_dir=self._game_dir_fn(),
            game_ready=self._game_ready_fn(),
        )
        fmt = format_control_value(
            self.binding.type,
            norm,
            choices=self.binding.choices,
            unit=self.binding.unit,
            button_label=self.binding.button_label,
            ui_strings=self._ui_strings,
        )
        desc = self.binding.subtitle if self.binding.subtitle else fmt
        self.accessible_label = self.binding.title
        self.accessible_description = desc
        self.focus_widget.update_property(
            [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
            [self.accessible_label, self.accessible_description],
        )


def _set_a11y(widget: Gtk.Widget, label: str, desc: str = "") -> None:
    widget.update_property(
        [Gtk.AccessibleProperty.LABEL, Gtk.AccessibleProperty.DESCRIPTION],
        [label, desc],
    )


def _rgba_from_hex(hex_str: str) -> Gdk.RGBA:
    rgba = Gdk.RGBA()
    if not hex_str or not rgba.parse(hex_str):
        rgba.parse("#FFFFFF")
    return rgba


def _hex_from_rgba(rgba: Gdk.RGBA) -> str:
    r = max(0, min(255, round(rgba.red * 255)))
    g = max(0, min(255, round(rgba.green * 255)))
    b = max(0, min(255, round(rgba.blue * 255)))
    return f"#{r:02X}{g:02X}{b:02X}"


def _open_folder_uri(path: Path) -> None:
    if path.exists():
        Gio.AppInfo.launch_default_for_uri(path.as_uri(), None)


def make_non_truncating_combo_row(title: str, subtitle: str, labels: list[str]) -> Adw.ComboRow:
    """Create an Adw.ComboRow whose closed selection label never ellipsizes."""
    row = Adw.ComboRow(
        title=title,
        subtitle=subtitle,
        model=Gtk.StringList.new(labels),
        title_lines=0,
        subtitle_lines=0,        use_markup=False,
    )
    sel_factory = Gtk.SignalListItemFactory()

    def _setup(_f, list_item: Gtk.ListItem) -> None:
        lbl = Gtk.Label(xalign=1.0)
        lbl.set_ellipsize(Pango.EllipsizeMode.NONE)
        lbl.set_single_line_mode(True)
        list_item.set_child(lbl)

    def _bind(_f, list_item: Gtk.ListItem) -> None:
        item = list_item.get_item()
        lbl = list_item.get_child()
        if item is not None and lbl is not None:
            lbl.set_label(item.get_string())

    sel_factory.connect("setup", _setup)
    sel_factory.connect("bind", _bind)
    row.set_factory(sel_factory)
    list_factory = Gtk.SignalListItemFactory()

    def _list_setup(_f, list_item: Gtk.ListItem) -> None:
        lbl = Gtk.Label(xalign=0.0)
        lbl.set_ellipsize(Pango.EllipsizeMode.NONE)
        lbl.set_single_line_mode(True)
        list_item.set_child(lbl)

    def _list_bind(_f, list_item: Gtk.ListItem) -> None:
        item = list_item.get_item()
        lbl = list_item.get_child()
        if item is not None and lbl is not None:
            lbl.set_label(item.get_string())

    list_factory.connect("setup", _list_setup)
    list_factory.connect("bind", _list_bind)
    row.set_list_factory(list_factory)
    return row


def _wrap_in_preferences_row(child: Gtk.Widget) -> Adw.PreferencesRow:
    row = Adw.PreferencesRow(activatable=False, selectable=False, focusable=False)
    row.set_child(child)
    return row


def build_control_widget(
    binding: ControlBinding,
    *,
    session: RuntimeSession,
    parent_window: Gtk.Window,
    on_changed: Callable[[], None],
    on_action: Callable[[ControlBinding], None],
    game_ready_fn: Callable[[], bool],
) -> RenderedControl:
    """Build a native GTK 4 + libadwaita widget for any of the 11 Psylaunch control types."""
    ui = session.manifest.ui_strings
    updating = [False]
    ctype = binding.type

    def _wrap_change(fn: Callable[[Any], None], value: Any) -> None:
        if updating[0]:
            return
        fn(value)
        on_changed()

    if ctype == "toggle":
        row = Adw.SwitchRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        row.set_active(bool(binding.getter()))

        def _on_toggle(widget, _pspec) -> None:
            _wrap_change(binding.setter, bool(widget.get_active()))

        row.connect("notify::active", _on_toggle)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                row.set_active(bool(val))
            finally:
                updating[0] = False

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "choice":
        labels = [opt.label for opt in binding.choices]
        row = make_non_truncating_combo_row(binding.title, binding.subtitle, labels)

        def _on_sel(widget, _pspec) -> None:
            idx = int(widget.get_selected())
            if 0 <= idx < len(binding.choices):
                _wrap_change(binding.setter, binding.choices[idx].value)

        row.connect("notify::selected", _on_sel)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                sel = 0
                for idx, opt in enumerate(binding.choices):
                    if _json_equals(val, opt.value):
                        sel = idx
                        break
                if binding.choices:
                    row.set_selected(sel)
            finally:
                updating[0] = False

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "segmented":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, valign=Gtk.Align.CENTER)
        box.add_css_class("linked")
        buttons: list[Gtk.ToggleButton] = []
        first_btn: Gtk.ToggleButton | None = None
        for idx, opt in enumerate(binding.choices):
            btn = Gtk.ToggleButton(label=opt.label)
            btn.set_valign(Gtk.Align.CENTER)
            if first_btn is not None:
                btn.set_group(first_btn)
            else:
                first_btn = btn

            def _make_handler(opt_val: Any):
                def _on_toggled(b: Gtk.ToggleButton) -> None:
                    if b.get_active():
                        _wrap_change(binding.setter, opt_val)
                return _on_toggled

            btn.connect("toggled", _make_handler(opt.value))
            box.append(btn)
            buttons.append(btn)
        row.add_suffix(box)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                for opt, b in zip(binding.choices, buttons):
                    b.set_active(_json_equals(val, opt.value))
            finally:
                updating[0] = False

        focus = first_btn if first_btn is not None else row
        return RenderedControl(binding, row, focus, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "slider":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        lo = float(binding.min_value if binding.min_value is not None else 0.0)
        hi = float(binding.max_value if binding.max_value is not None else 100.0)
        step = float(binding.step if binding.step is not None and binding.step > 0 else 1.0)
        adj = Gtk.Adjustment(value=lo, lower=lo, upper=hi, step_increment=step, page_increment=step * 5, page_size=0)
        scale = Gtk.Scale(orientation=Gtk.Orientation.HORIZONTAL, adjustment=adj)
        scale.set_hexpand(False)
        scale.set_size_request(160, -1)
        scale.set_draw_value(False)
        scale.set_valign(Gtk.Align.CENTER)
        badge = Gtk.Label(valign=Gtk.Align.CENTER, width_chars=7, xalign=1.0)
        badge.add_css_class("numeric")
        badge.add_css_class("dim-label")
        row.add_suffix(scale)
        row.add_suffix(badge)

        def _fmt_num(v: float) -> str:
            return format_control_value(
                "slider",
                v,
                choices=(),
                unit=binding.unit,
                button_label="",
                ui_strings=ui,
            )

        def _on_val(w: Gtk.Scale) -> None:
            raw_v = w.get_value()
            snapped = lo + round((raw_v - lo) / step) * step
            snapped = max(lo, min(hi, snapped))
            out: Any = int(round(snapped)) if abs(snapped - round(snapped)) < 1e-9 else round(snapped, 4)
            badge.set_label(_fmt_num(float(out)))
            _wrap_change(binding.setter, out)

        scale.connect("value-changed", _on_val)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                num = float(val) if isinstance(val, (int, float)) and not isinstance(val, bool) else lo
                scale.set_value(max(lo, min(hi, num)))
                badge.set_label(_fmt_num(num))
            finally:
                updating[0] = False

        return RenderedControl(binding, row, scale, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "text":
        row = Adw.EntryRow(title=binding.title, use_markup=False)
        row.connect("changed", lambda w: _wrap_change(binding.setter, w.get_text()))

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                s = "" if val is None else str(val)
                if row.get_text() != s:
                    row.set_text(s)
            finally:
                updating[0] = False

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "secret":
        row = Adw.PasswordEntryRow(title=binding.title, use_markup=False)
        row.connect("changed", lambda w: _wrap_change(binding.setter, w.get_text()))

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                s = "" if val is None else str(val)
                if row.get_text() != s:
                    row.set_text(s)
            finally:
                updating[0] = False

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "number":
        lo = float(binding.min_value) if binding.min_value is not None else 0.0
        hi = float(binding.max_value) if binding.max_value is not None else 2147483647.0
        step = float(binding.step) if binding.step is not None and float(binding.step) > 0 else 1.0
        row = Adw.SpinRow.new_with_range(lo, hi, step)
        row.set_title(binding.title)
        row.set_subtitle(binding.subtitle)
        row.set_use_markup(False)

        def _on_num(w, _pspec) -> None:
            val = w.get_value()
            out = int(round(val)) if abs(val - round(val)) < 1e-9 else val
            _wrap_change(binding.setter, out)

        row.connect("notify::value", _on_num)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                num = float(val) if val is not None else lo
                if abs(row.get_value() - num) > 1e-6:
                    row.set_value(num)
            finally:
                updating[0] = False

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "color":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        hex_lbl = Gtk.Label(valign=Gtk.Align.CENTER)
        hex_lbl.add_css_class("monospace")
        hex_lbl.add_css_class("dim-label")
        dialog = Gtk.ColorDialog()
        btn = Gtk.ColorDialogButton(dialog=dialog, valign=Gtk.Align.CENTER)

        def _on_color(widget, _pspec) -> None:
            h = _hex_from_rgba(widget.get_rgba())
            hex_lbl.set_label(h)
            _wrap_change(binding.setter, h)

        btn.connect("notify::rgba", _on_color)
        row.add_suffix(hex_lbl)
        row.add_suffix(btn)

        def _refresh(val: Any) -> None:
            updating[0] = True
            try:
                h = val.upper() if isinstance(val, str) and val else "#FFFFFF"
                hex_lbl.set_label(h)
                btn.set_rgba(_rgba_from_hex(h))
            finally:
                updating[0] = False

        return RenderedControl(binding, row, btn, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "path_picker":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        btn_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6, valign=Gtk.Align.CENTER)
        btn_browse = Gtk.Button(label=ui["ui.path.browse"], valign=Gtk.Align.CENTER)
        btn_open = Gtk.Button(label=ui["ui.path.open_folder"], valign=Gtk.Align.CENTER)
        _set_a11y(btn_browse, f"{binding.title}: {ui["ui.path.browse"]}")
        _set_a11y(btn_open, f"{binding.title}: {ui["ui.path.open_folder"]}")

        def _on_browse(_btn) -> None:
            fd = Gtk.FileDialog(title=binding.title)

            def _done(d, res) -> None:
                try:
                    gf = d.select_folder_finish(res) if binding.picker_mode == "directory" else d.open_finish(res)
                except GLib.Error:
                    return
                if gf is not None and gf.get_path():
                    if binding.builtin_action == "choose_game_folder":
                        from psylaunch_core.installer import resolve_chosen_game_dir
                        picked = Path(gf.get_path())
                        probe = picked.parent if picked.is_file() else picked
                        resolved = resolve_chosen_game_dir(probe, session.manifest)
                        session.set_game_dir(resolved if resolved is not None else probe)
                    _wrap_change(binding.setter, gf.get_path())

            if binding.picker_mode == "directory":
                fd.select_folder(parent_window, None, _done)
            else:
                fd.open(parent_window, None, _done)

        def _on_open(_btn) -> None:
            cur = binding.getter()
            target = Path(str(cur)) if cur else session.game_dir
            if target.is_file():
                target = target.parent
            _open_folder_uri(target)

        btn_browse.connect("clicked", _on_browse)
        btn_open.connect("clicked", _on_open)
        btn_box.append(btn_browse)
        btn_box.append(btn_open)
        row.add_suffix(btn_box)

        def _refresh(val: Any) -> None:
            if (val is None or val == "") and binding.builtin_action == "choose_game_folder":
                from psylaunch_core.installer import display_game_path
                sub = display_game_path(session.game_dir) if game_ready_fn() else binding.subtitle
            else:
                from psylaunch_core.installer import display_game_path
                sub = display_game_path(str(val)) if val and binding.builtin_action == "choose_game_folder" else (str(val) if val else binding.subtitle)
            row.set_subtitle(sub)

        return RenderedControl(binding, row, btn_browse, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "action_row":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        btn = Gtk.Button(label=binding.button_label or binding.title, valign=Gtk.Align.CENTER)
        btn.connect("clicked", lambda _b: on_action(binding))
        row.add_suffix(btn)
        return RenderedControl(binding, row, btn, lambda _v: None, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "controller_diagram":
        from .controller_diagram import build_controller_diagram_widget

        supported_types = binding.supported_types or ("xbox", "playstation")
        cur_val = str(binding.getter() or "").lower()
        init_layout = binding.diagram_layout_fn() if binding.diagram_layout_fn else (cur_val if cur_val in supported_types else supported_types[0])
        init_callouts = binding.diagram_callouts_fn() if binding.diagram_callouts_fn else (binding.callouts or {})
        widget, focus_w, update_diag = build_controller_diagram_widget(
            binding.title,
            ui,
            init_callouts,
            supported_layouts=supported_types,
            initial_layout=init_layout,
            nintendo_confirm_east=binding.nintendo_confirm_east,
            extra_hints_fn=binding.diagram_extra_hints_fn,
        )
        last_resolved_layout = [init_layout]

        def _refresh(val: Any) -> None:
            sval = str(val or "").lower()
            next_callouts = binding.diagram_callouts_fn() if binding.diagram_callouts_fn else (binding.callouts or {})
            if binding.diagram_layout_fn:
                cur_resolved = binding.diagram_layout_fn()
            elif sval in ("xbox", "playstation", "nintendo"):
                cur_resolved = sval
            else:
                cur_resolved = last_resolved_layout[0]
            next_layout: str | None = None
            if cur_resolved != last_resolved_layout[0]:
                last_resolved_layout[0] = cur_resolved
                next_layout = cur_resolved
            update_diag(next_layout, next_callouts)

        row = _wrap_in_preferences_row(widget)
        return RenderedControl(binding, row, focus_w, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "info_row":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        row.set_focusable(True)
        val_lbl = Gtk.Label(label="", xalign=1.0, wrap=True, valign=Gtk.Align.CENTER)
        val_lbl.add_css_class("dim-label")
        row.add_suffix(val_lbl)

        def _refresh(val: Any) -> None:
            val_lbl.set_label("" if val is None else str(val))

        return RenderedControl(binding, row, row, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "subtitle_preview":
        gi.require_version("PangoCairo", "1.0")
        from gi.repository import PangoCairo  # noqa: E402

        spec = binding.subtitle_preview or {}
        outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        outer.add_css_class("card")
        outer.set_margin_top(6)
        outer.set_margin_bottom(6)
        outer.set_margin_start(6)
        outer.set_margin_end(6)
        if binding.title:
            hdr = Gtk.Label(label=binding.title, xalign=0.0, wrap=True, margin_top=10, margin_start=12, margin_end=12)
            hdr.add_css_class("heading")
            outer.append(hdr)
        area = Gtk.DrawingArea()
        area.set_content_height(100)
        area.set_hexpand(True)
        area.set_focusable(True)
        area.set_margin_top(4)
        area.set_margin_bottom(10)
        area.set_margin_start(12)
        area.set_margin_end(12)
        outer.append(area)

        def _draw_preview(_area: Gtk.DrawingArea, ctx: Any, w: int, h: int) -> None:
            import cairo  # type: ignore[import-not-found]

            # Rounded dark green-slate gradient card (#1C2621 -> #0F1512)
            r = 8.0
            ctx.new_sub_path()
            ctx.arc(w - r, r, r, -1.5707963, 0.0)
            ctx.arc(w - r, h - r, r, 0.0, 1.5707963)
            ctx.arc(r, h - r, r, 1.5707963, 3.1415926)
            ctx.arc(r, r, r, 3.1415926, 4.7123889)
            ctx.close_path()
            pat = cairo.LinearGradient(0, 0, w, h)
            pat.add_color_stop_rgb(0.0, 0x1C / 255.0, 0x26 / 255.0, 0x21 / 255.0)
            pat.add_color_stop_rgb(1.0, 0x0F / 255.0, 0x15 / 255.0, 0x12 / 255.0)
            ctx.set_source(pat)
            ctx.fill()

            en_id = spec.get("enabledControlId") or ""
            enabled = bool(session.get_value(en_id)) if en_id else True
            layout = PangoCairo.create_layout(ctx)
            layout.set_alignment(Pango.Alignment.CENTER)
            layout.set_wrap(Pango.WrapMode.WORD_CHAR)
            layout.set_width(int(max(80, w - 36) * Pango.SCALE))
            if not enabled:
                fd = Pango.FontDescription.from_string("Sans 11")
                layout.set_font_description(fd)
                layout.set_text(ui["ui.subtitle_preview.off"], -1)
                _ink, logical = layout.get_pixel_extents()
                ctx.set_source_rgba(0.90, 0.92, 0.94, 0.72)
                ctx.move_to((w - max(80, w - 36)) * 0.5, (h - logical.height) * 0.5)
                PangoCairo.show_layout(ctx, layout)
                return

            preset_id = spec.get("colorPresetControlId") or ""
            color_id = spec.get("colorControlId") or ""
            hex_color = _resolve_subtitle_hex(session, preset_id, color_id)
            rgba = _rgba_from_hex(hex_color)

            size_id = spec.get("sizeControlId") or ""
            raw_size = session.get_value(size_id) if size_id else 100
            size_pct = float(raw_size) if isinstance(raw_size, (int, float)) and not isinstance(raw_size, bool) else 100.0
            size_pct = max(50.0, min(200.0, size_pct))
            font_px = max(10.0, min(26.0, 14.0 * size_pct / 100.0))

            bg_id = spec.get("backgroundControlId") or ""
            raw_bg = session.get_value(bg_id) if bg_id else 80
            bg_pct = float(raw_bg) if isinstance(raw_bg, (int, float)) and not isinstance(raw_bg, bool) else 80.0
            bg_pct = max(0.0, min(100.0, bg_pct))

            speaker = spec.get("speaker") or ""
            sample = spec.get("sample") or ""
            text = f"{speaker}: {sample}" if speaker else sample
            fd = Pango.FontDescription.from_string(f"Sans {font_px:.1f}px")
            if speaker:
                # Apply bold only to speaker prefix using byte length
                end_idx = len(f"{speaker}:".encode("utf-8"))
                a = Pango.attr_weight_new(Pango.Weight.BOLD)
                a.start_index = 0
                a.end_index = end_idx
                attrs = Pango.AttrList()
                attrs.insert(a)
                layout.set_attributes(attrs)
            layout.set_font_description(fd)
            layout.set_text(text, -1)
            _ink, logical = layout.get_pixel_extents()
            pad_x, pad_y = 12.0, 6.0
            pill_w = min(w - 16.0, logical.width + pad_x * 2.0)
            pill_h = min(h - 12.0, logical.height + pad_y * 2.0)
            pill_x = (w - pill_w) * 0.5
            pill_y = (h - pill_h) * 0.5
            if bg_pct > 0.0:
                pr = 6.0
                ctx.new_sub_path()
                ctx.arc(pill_x + pill_w - pr, pill_y + pr, pr, -1.5707963, 0.0)
                ctx.arc(pill_x + pill_w - pr, pill_y + pill_h - pr, pr, 0.0, 1.5707963)
                ctx.arc(pill_x + pr, pill_y + pill_h - pr, pr, 1.5707963, 3.1415926)
                ctx.arc(pill_x + pr, pill_y + pr, pr, 3.1415926, 4.7123889)
                ctx.close_path()
                ctx.set_source_rgba(0.0, 0.0, 0.0, bg_pct / 100.0)
                ctx.fill()
            ctx.set_source_rgb(rgba.red, rgba.green, rgba.blue)
            ctx.move_to((w - max(80, w - 36)) * 0.5, (h - logical.height) * 0.5)
            PangoCairo.show_layout(ctx, layout)

        area.set_draw_func(_draw_preview)

        def _refresh(_val: Any) -> None:
            area.queue_draw()

        row = _wrap_in_preferences_row(outer)
        return RenderedControl(binding, row, area, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "radial_wheel_preview":
        gi.require_version("PangoCairo", "1.0")
        from gi.repository import PangoCairo  # noqa: E402

        outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6, margin_top=8, margin_bottom=8, margin_start=12, margin_end=12)
        title_lbl = Gtk.Label(label=binding.title, xalign=0.0, wrap=True)
        title_lbl.add_css_class("heading")
        outer.append(title_lbl)
        area = Gtk.DrawingArea(content_height=210, hexpand=True)
        area.set_focusable(True)
        outer.append(area)

        def _linked_wheel_enabled() -> bool:
            linked_id = binding.binding_control_id or binding.link_key
            if not linked_id:
                return True
            raw = str(session.get_value(linked_id) or "").strip().lower()
            return raw not in ("", "none", "off")

        def _draw_wheel_icon(ctx: Any, idx: int, cx: float, cy: float, r: float) -> None:
            ctx.save()
            ctx.translate(cx, cy)
            ctx.set_line_width(1.8)
            ctx.set_line_cap(1)
            ctx.set_line_join(1)
            s = r
            if idx == 0:  # blade
                ctx.move_to(-s * 0.65, s * 0.65)
                ctx.line_to(s * 0.65, -s * 0.65)
                ctx.move_to(-s * 0.45, s * 0.15)
                ctx.line_to(-s * 0.15, s * 0.45)
                ctx.stroke()
            elif idx == 1:  # pistol
                ctx.move_to(-s * 0.65, -s * 0.1)
                ctx.line_to(s * 0.55, -s * 0.1)
                ctx.line_to(s * 0.55, s * 0.18)
                ctx.line_to(-s * 0.2, s * 0.18)
                ctx.line_to(-s * 0.35, s * 0.65)
                ctx.line_to(-s * 0.6, s * 0.65)
                ctx.close_path()
                ctx.stroke()
            elif idx == 2:  # revolver
                ctx.arc(-s * 0.05, -s * 0.05, s * 0.28, 0.0, 2.0 * math.pi)
                ctx.stroke()
                ctx.move_to(s * 0.23, -s * 0.12)
                ctx.line_to(s * 0.72, -s * 0.12)
                ctx.move_to(-s * 0.33, s * 0.05)
                ctx.line_to(-s * 0.58, s * 0.6)
                ctx.stroke()
            elif idx == 3:  # shotgun
                ctx.move_to(-s * 0.78, s * 0.12)
                ctx.line_to(s * 0.75, -s * 0.18)
                ctx.move_to(-s * 0.75, s * 0.3)
                ctx.line_to(-s * 0.25, s * 0.2)
                ctx.move_to(s * 0.1, s * 0.06)
                ctx.line_to(s * 0.45, -s * 0.01)
                ctx.stroke()
            elif idx == 4:  # rifle
                ctx.move_to(-s * 0.78, s * 0.2)
                ctx.line_to(s * 0.78, -s * 0.2)
                ctx.move_to(-s * 0.1, s * 0.03)
                ctx.line_to(s * 0.02, s * 0.52)
                ctx.move_to(-s * 0.35, s * 0.1)
                ctx.line_to(-s * 0.48, s * 0.48)
                ctx.stroke()
            elif idx == 5:  # smg
                ctx.rectangle(-s * 0.55, -s * 0.22, s * 1.1, s * 0.34)
                ctx.stroke()
                ctx.move_to(-s * 0.2, s * 0.12)
                ctx.line_to(-s * 0.2, s * 0.62)
                ctx.move_to(s * 0.25, s * 0.12)
                ctx.line_to(s * 0.35, s * 0.55)
                ctx.stroke()
            elif idx == 6:  # heavy tube
                ctx.rectangle(-s * 0.72, -s * 0.22, s * 1.44, s * 0.44)
                ctx.stroke()
                ctx.move_to(-s * 0.15, s * 0.22)
                ctx.line_to(-s * 0.22, s * 0.62)
                ctx.move_to(s * 0.25, s * 0.22)
                ctx.line_to(s * 0.25, s * 0.55)
                ctx.stroke()
            else:  # lantern / grenade
                ctx.arc(0.0, s * 0.12, s * 0.42, 0.0, 2.0 * math.pi)
                ctx.stroke()
                ctx.move_to(-s * 0.2, -s * 0.32)
                ctx.line_to(s * 0.2, -s * 0.32)
                ctx.line_to(s * 0.15, -s * 0.58)
                ctx.line_to(-s * 0.15, -s * 0.58)
                ctx.close_path()
                ctx.stroke()
            ctx.restore()

        def _draw_wheel(_area, ctx, w: int, h: int) -> None:
            rw = session.manifest.radial_wheel_theme
            sec_bg = _rgba_from_hex(rw.sector_background)
            sel_bg = _rgba_from_hex(rw.selected_background)
            border_c = _rgba_from_hex(rw.border)
            sel_border_c = _rgba_from_hex(rw.selected_border)
            icon_c = _rgba_from_hex(rw.icon)
            sel_icon_c = _rgba_from_hex(rw.selected_icon)

            ctx.set_source_rgba(sec_bg.red, sec_bg.green, sec_bg.blue, max(0.94, rw.sector_alpha))
            ctx.rectangle(0, 0, w, h)
            ctx.fill()
            if not _linked_wheel_enabled():
                layout = PangoCairo.create_layout(ctx)
                fd = Pango.FontDescription.from_string("Sans 11")
                layout.set_font_description(fd)
                layout.set_text(ui["ui.radial_preview.off"], -1)
                _ink, logical = layout.get_pixel_extents()
                ctx.set_source_rgba(icon_c.red, icon_c.green, icon_c.blue, 0.78)
                ctx.move_to((w - logical.width) * 0.5, (h - logical.height) * 0.5)
                PangoCairo.show_layout(ctx, layout)
                return

            cx, cy = w * 0.5, h * 0.5
            min_dim = min(w, h)
            scale = min_dim / 300.0
            raw_diam = min_dim * (rw.diameter_viewport_ratio / 0.58) * 0.88
            diam = max(rw.min_diameter * scale, min(rw.max_diameter * scale, raw_diam))
            outer_r = max(44.0, min(min_dim * 0.46, diam * 0.5))
            inner_r = outer_r * rw.inner_radius_ratio
            slot_count = max(2, min(16, int(rw.slot_count)))
            lit = min(1, slot_count - 1)
            step = (2.0 * math.pi) / slot_count
            gap = 0.04
            for i in range(slot_count):
                center_ang = -math.pi * 0.5 + i * step
                a0 = center_ang - step * 0.5 + gap
                a1 = center_ang + step * 0.5 - gap
                ctx.new_path()
                ctx.arc(cx, cy, outer_r, a0, a1)
                ctx.arc_negative(cx, cy, inner_r, a1, a0)
                ctx.close_path()
                if i == lit:
                    ctx.set_source_rgba(sel_bg.red, sel_bg.green, sel_bg.blue, rw.selected_alpha)
                else:
                    ctx.set_source_rgba(sec_bg.red, sec_bg.green, sec_bg.blue, rw.sector_alpha)
                ctx.fill_preserve()
                if i == lit:
                    ctx.set_source_rgba(sel_border_c.red, sel_border_c.green, sel_border_c.blue, 1.0)
                    ctx.set_line_width(rw.selected_border_width)
                else:
                    ctx.set_source_rgba(border_c.red, border_c.green, border_c.blue, 0.9)
                    ctx.set_line_width(1.0)
                ctx.stroke()

                mid_r = (outer_r + inner_r) * 0.5
                ix = cx + math.cos(center_ang) * mid_r
                iy = cy + math.sin(center_ang) * mid_r
                if i == lit:
                    ctx.set_source_rgba(sel_icon_c.red, sel_icon_c.green, sel_icon_c.blue, 1.0)
                else:
                    ctx.set_source_rgba(icon_c.red, icon_c.green, icon_c.blue, 0.92)
                _draw_wheel_icon(ctx, i % 8, ix, iy, min(14.0, (outer_r - inner_r) * 0.24))

        area.set_draw_func(_draw_wheel)

        def _refresh_wheel(_val: Any) -> None:
            area.queue_draw()

        row = _wrap_in_preferences_row(outer)
        return RenderedControl(binding, row, area, _refresh_wheel, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "rebind_table":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        btn = Gtk.Button(label=ui["ui.rebind.configure"], valign=Gtk.Align.CENTER)
        btn.connect("clicked", lambda _b: _open_rebind_dialog(parent_window, binding, ui, on_changed, style_fn=session.active_prompt_style))
        row.add_suffix(btn)

        def _refresh(val: Any) -> None:
            if not val:
                row.set_subtitle(binding.subtitle or ui["ui.rebind.default_summary"])
            elif isinstance(val, (dict, list)):
                n = len(val)
                row.set_subtitle(ui_text(ui, "ui.rebind.count_one" if n == 1 else "ui.rebind.count_other", count=n))

        return RenderedControl(binding, row, btn, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "ordered_list":
        from psylaunch_core.addons import ModPackageInfo

        container = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4, margin_top=6, margin_bottom=6)
        header = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_start=12, margin_end=12, margin_top=6, margin_bottom=4)
        header.set_focusable(True)
        hdr_text = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True)
        hdr_title = Gtk.Label(label=binding.title, xalign=0.0, wrap=True)
        hdr_text.append(hdr_title)
        if binding.subtitle:
            hdr_sub = Gtk.Label(label=binding.subtitle, xalign=0.0, wrap=True)
            hdr_sub.add_css_class("dim-label")
            hdr_sub.add_css_class("caption")
            hdr_text.append(hdr_sub)
        header.append(hdr_text)

        mods_cap = session.manifest.capabilities.get("mods")
        can_zip_import = bool(
            binding.allow_zip_drop and isinstance(mods_cap, dict) and mods_cap.get("allowZipImport") is True
        )
        rich_mode = bool(binding.details_pane or binding.show_conflicts or can_zip_import)
        selected_key: list[str | None] = [None]
        current_items: list[list[Any]] = [[]]
        current_conflicts: list[dict[str, Any]] = [{}]

        def _item_id(entry: Any, idx: int) -> str:
            if isinstance(entry, dict) and entry.get("id"):
                return str(entry["id"])
            return f"__idx_{idx}"

        def _handle_import_path(zip_path: Path) -> None:
            try:
                res = import_mod_zip(zip_path, session.game_dir, session.manifest)
                existing = binding.getter()
                cur_list = list(existing) if isinstance(existing, (list, tuple)) else []
                merged = merge_discovered_mods(cur_list, [res.mod])
                _wrap_change(binding.setter, merged)
                if binding.on_status is not None:
                    binding.on_status(ui_text(ui, "ui.mods.imported", name=res.mod.name))
            except Exception as exc:
                if binding.on_status is not None:
                    binding.on_status(ui_text(ui, "ui.mods.import_failed", reason=str(exc)))

        if can_zip_import:
            btn_import = Gtk.Button(label=ui["ui.mods.import_zip"], valign=Gtk.Align.CENTER)

            def _on_import_clicked(_b: Gtk.Button) -> None:
                dialog = Gtk.FileDialog(title=ui["ui.mods.import_zip"])
                filt = Gtk.FileFilter()
                filt.add_pattern("*.zip")
                filters = Gio.ListStore.new(Gtk.FileFilter)
                filters.append(filt)
                dialog.set_filters(filters)

                def _on_done(dlg: Gtk.FileDialog, result: Gio.AsyncResult) -> None:
                    try:
                        gfile = dlg.open_finish(result)
                    except GLib.Error:
                        return
                    if gfile is not None and gfile.get_path():
                        _handle_import_path(Path(gfile.get_path()))

                dialog.open(parent_window, None, _on_done)

            btn_import.connect("clicked", _on_import_clicked)
            header.append(btn_import)

            drop_target = Gtk.DropTarget.new(Gio.File, Gdk.DragAction.COPY)

            def _on_drop(_target: Gtk.DropTarget, value: Any, _x: float, _y: float) -> bool:
                if isinstance(value, Gio.File) and value.get_path():
                    p = Path(value.get_path())
                    if p.suffix.lower() == ".zip":
                        _handle_import_path(p)
                        return True
                return False

            drop_target.connect("drop", _on_drop)
            container.add_controller(drop_target)

        body_box = Gtk.Box(
            orientation=(Gtk.Orientation.HORIZONTAL if binding.details_pane else Gtk.Orientation.VERTICAL),
            spacing=8,
        )
        list_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4, hexpand=True)
        body_box.append(list_box)

        details_box: Gtk.Box | None = None
        if binding.details_pane:
            details_box = Gtk.Box(
                orientation=Gtk.Orientation.VERTICAL,
                spacing=6,
                margin_start=8,
                margin_end=12,
                margin_top=6,
                margin_bottom=6,
            )
            details_box.set_size_request(240, -1)
            details_box.add_css_class("card")
            body_box.append(details_box)

        container.append(header)
        if can_zip_import:
            drop_hint = Gtk.Label(
                label=ui["ui.mods.drop_hint"],
                xalign=0.0,
                wrap=True,
                margin_start=12,
                margin_end=12,
            )
            drop_hint.add_css_class("dim-label")
            drop_hint.add_css_class("caption")
            container.append(drop_hint)
        container.append(body_box)

        def _render_details() -> None:
            if details_box is None:
                return
            while (child := details_box.get_first_child()) is not None:
                details_box.remove(child)
            hdr = Gtk.Label(label=ui["ui.mods.details_title"], xalign=0.0, margin_start=10, margin_end=10, margin_top=10)
            hdr.add_css_class("heading")
            details_box.append(hdr)
            items = current_items[0]
            chosen = None
            chosen_idx = -1
            for idx, entry in enumerate(items):
                if _item_id(entry, idx) == selected_key[0]:
                    chosen = entry
                    chosen_idx = idx
                    break
            if chosen is None or not isinstance(chosen, dict):
                prompt = Gtk.Label(
                    label=ui["ui.mods.select_prompt"],
                    xalign=0.0,
                    wrap=True,
                    margin_start=10,
                    margin_end=10,
                    margin_bottom=10,
                )
                prompt.add_css_class("dim-label")
                details_box.append(prompt)
                return
            thumb_raw = chosen.get("thumbnailPath")
            if isinstance(thumb_raw, str) and is_safe_mod_thumbnail(thumb_raw, session.game_dir, session.manifest):
                pic = Gtk.Picture.new_for_filename(str(Path(thumb_raw).resolve()))
                pic.set_size_request(64, 64)
                pic.set_content_fit(Gtk.ContentFit.COVER)
                pic.set_halign(Gtk.Align.START)
                pic.set_margin_start(10)
                details_box.append(pic)
            title_lbl = Gtk.Label(
                label=str(chosen.get("name") or chosen.get("id") or chosen_idx),
                xalign=0.0,
                wrap=True,
                margin_start=10,
                margin_end=10,
            )
            title_lbl.add_css_class("title-4")
            details_box.append(title_lbl)
            author = str(chosen.get("author") or "").strip()
            version = str(chosen.get("version") or "").strip()
            if author or version:
                av_text = ui_text(ui, "ui.mods.author_version", author=author or "-", version=version or "-")
                av_lbl = Gtk.Label(label=av_text, xalign=0.0, wrap=True, margin_start=10, margin_end=10)
                av_lbl.add_css_class("dim-label")
                av_lbl.add_css_class("caption")
                details_box.append(av_lbl)
            desc = str(chosen.get("description") or "").strip() or ui["ui.mods.no_description"]
            desc_lbl = Gtk.Label(label=desc, xalign=0.0, wrap=True, margin_start=10, margin_end=10)
            details_box.append(desc_lbl)
            if binding.show_conflicts:
                summary = current_conflicts[0].get(_item_id(chosen, chosen_idx))
                if summary is None or not summary.conflict_files:
                    ctext = ui["ui.mods.conflicts_none"]
                else:
                    parts = [ui_text(ui, "ui.mods.conflicts_count", count=len(summary.conflict_files))]
                    if summary.winning_count > 0:
                        parts.append(ui_text(ui, "ui.mods.conflict_wins", count=summary.winning_count))
                    if summary.overridden_count > 0:
                        winner = next(iter(summary.overridden_by.values()))
                        parts.append(ui_text(ui, "ui.mods.conflict_overridden", winner=winner, count=summary.overridden_count))
                    ctext = "\n".join(parts)
                clbl = Gtk.Label(label=ctext, xalign=0.0, wrap=True, margin_start=10, margin_end=10, margin_bottom=10)
                clbl.add_css_class("caption")
                if summary is not None and summary.overridden_count > 0:
                    clbl.add_css_class("warning")
                else:
                    clbl.add_css_class("dim-label")
                details_box.append(clbl)

        def _compute_conflicts(items: list[Any]) -> dict[str, Any]:
            if not binding.show_conflicts:
                return {}
            pkgs: list[ModPackageInfo] = []
            for idx, entry in enumerate(items):
                if not isinstance(entry, dict):
                    continue
                files_raw = entry.get("files")
                files = tuple(str(f) for f in files_raw if isinstance(f, str)) if isinstance(files_raw, (list, tuple)) else ()
                mid = _item_id(entry, idx)
                pkgs.append(
                    ModPackageInfo(
                        id=mid,
                        name=str(entry.get("name") or mid),
                        rel_files=files,
                        enabled=bool(entry.get("enabled", True)),
                    )
                )
            return compute_mod_conflicts(pkgs)

        def _enrich_items(raw_items: list[Any]) -> list[Any]:
            if not (binding.details_pane or binding.show_conflicts):
                return raw_items
            try:
                discovered = discover_mods(session.game_dir, session.manifest)
            except Exception:
                return raw_items
            if not discovered:
                return raw_items
            by_id = {m.id: m for m in discovered}
            enriched: list[Any] = []
            for entry in raw_items:
                if isinstance(entry, dict):
                    eid = str(entry.get("id") or "")
                    meta = by_id.get(eid)
                    if meta is not None:
                        copy_e = dict(entry)
                        if not copy_e.get("version") and meta.version:
                            copy_e["version"] = meta.version
                        if not copy_e.get("author") and meta.author:
                            copy_e["author"] = meta.author
                        if not copy_e.get("description") and meta.description:
                            copy_e["description"] = meta.description
                        if not copy_e.get("thumbnailPath") and meta.thumbnail_path:
                            copy_e["thumbnailPath"] = meta.thumbnail_path
                        if not copy_e.get("files") and meta.rel_files:
                            copy_e["files"] = list(meta.rel_files)
                        enriched.append(copy_e)
                        continue
                enriched.append(entry)
            return enriched

        def _rebuild(items: list[Any]) -> None:
            raw_list = list(items)
            display_items = _enrich_items(raw_list)
            current_items[0] = display_items
            current_conflicts[0] = _compute_conflicts(display_items)
            while (child := list_box.get_first_child()) is not None:
                list_box.remove(child)
            if not display_items:
                empty_lbl = Gtk.Label(
                    label=ui["ui.list.empty"],
                    xalign=0.0,
                    wrap=True,
                    margin_start=12,
                    margin_end=12,
                    margin_top=4,
                    margin_bottom=6,
                )
                empty_lbl.add_css_class("dim-label")
                list_box.append(empty_lbl)
                _render_details()
                return
            for idx, entry in enumerate(display_items):
                mid = _item_id(entry, idx)
                if isinstance(entry, dict):
                    label = str(entry.get("name") or entry.get("id") or idx)
                    enabled = bool(entry.get("enabled", True))
                    sub = str(entry.get("subtitle") or "").strip()
                    warn = str(entry.get("warning") or "").strip()
                    meta_parts = [p for p in (sub, warn) if p]
                    if binding.show_conflicts:
                        csum = current_conflicts[0].get(mid)
                        if csum is not None:
                            if csum.overridden_count > 0:
                                winner = next(iter(csum.overridden_by.values()))
                                meta_parts.append(ui_text(ui, "ui.mods.conflict_overridden", winner=winner, count=csum.overridden_count))
                            elif csum.winning_count > 0:
                                meta_parts.append(ui_text(ui, "ui.mods.conflict_wins", count=csum.winning_count))
                    meta = " | ".join(meta_parts)
                else:
                    label = str(entry)
                    enabled = True
                    meta = ""
                erow = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_start=12, margin_end=12, margin_top=4, margin_bottom=4)
                if rich_mode and binding.details_pane:
                    click_ctrl = Gtk.GestureClick()

                    def _on_select(_g: Gtk.GestureClick, _n: int, _x: float, _y: float, key: str = mid) -> None:
                        selected_key[0] = key
                        _render_details()

                    click_ctrl.connect("released", _on_select)
                    erow.add_controller(click_ctrl)
                text_col = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, hexpand=True, valign=Gtk.Align.CENTER)
                text_col.append(Gtk.Label(label=label, xalign=0.0, wrap=True))
                if meta:
                    meta_lbl = Gtk.Label(label=meta, xalign=0.0, wrap=True)
                    meta_lbl.add_css_class("dim-label")
                    meta_lbl.add_css_class("caption")
                    text_col.append(meta_lbl)
                erow.append(text_col)
                sw = Gtk.Switch(active=enabled, valign=Gtk.Align.CENTER)
                btn_up = Gtk.Button(label=ui["ui.list.move_up"], valign=Gtk.Align.CENTER)
                btn_down = Gtk.Button(label=ui["ui.list.move_down"], valign=Gtk.Align.CENTER)
                btn_up.set_sensitive(idx > 0)
                btn_down.set_sensitive(idx + 1 < len(raw_list))

                def _toggle_item(w, _pspec, i=idx, arr=raw_list) -> None:
                    nxt = list(arr)
                    cur_e = nxt[i]
                    if isinstance(cur_e, dict):
                        updated = dict(cur_e)
                        updated["enabled"] = bool(w.get_active())
                        nxt[i] = updated
                        _wrap_change(binding.setter, nxt)

                def _move_item(_b, i=idx, delta=-1, arr=raw_list) -> None:
                    j = i + delta
                    if 0 <= j < len(arr):
                        nxt = list(arr)
                        nxt[i], nxt[j] = nxt[j], nxt[i]
                        _wrap_change(binding.setter, nxt)

                sw.connect("notify::active", _toggle_item)
                btn_up.connect("clicked", lambda b, i=idx, arr=raw_list: _move_item(b, i, -1, arr))
                btn_down.connect("clicked", lambda b, i=idx, arr=raw_list: _move_item(b, i, 1, arr))
                if isinstance(entry, dict):
                    erow.append(sw)
                erow.append(btn_up)
                erow.append(btn_down)
                list_box.append(erow)
            _render_details()

        def _refresh(val: Any) -> None:
            items = list(val) if isinstance(val, (list, tuple)) else []
            _rebuild(items)

        row = _wrap_in_preferences_row(container)
        return RenderedControl(binding, row, header, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    # Fallback for unexpected future control type (should be rejected by Gate 1)
    row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
    return RenderedControl(binding, row, row, lambda _v: None, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)


_SUBTITLE_PRESET_HEX = {
    "original": "#E8ECEF",
    "white": "#FFFFFF",
    "yellow": "#FFE14D",
    "green": "#7CFC8A",
    "blue": "#66E0FF",
    "red": "#FF6666",
    "cyan": "#66E0FF",
    "amber": "#F0C040",
}


def _resolve_subtitle_hex(session: RuntimeSession, preset_id: str, color_id: str) -> str:
    def _norm_hex(raw: Any) -> str | None:
        if not isinstance(raw, str):
            return None
        s = raw.strip().lstrip("#")
        if len(s) == 6 and all(c in "0123456789abcdefABCDEF" for c in s):
            return "#" + s.upper()
        return None

    if preset_id:
        pv = session.get_value(preset_id)
        ps = str(pv or "").strip().lower()
        if ps == "custom":
            if color_id:
                hx = _norm_hex(session.get_value(color_id))
                if hx:
                    return hx
            return "#FFFFFF"
        hx = _norm_hex(pv)
        if hx:
            return hx
        if ps in _SUBTITLE_PRESET_HEX:
            return _SUBTITLE_PRESET_HEX[ps]
    if color_id:
        hx = _norm_hex(session.get_value(color_id))
        if hx:
            return hx
    return "#FFFFFF"


_LINUX_PAD_BUTTONS = (
    "PadA",
    "PadB",
    "PadX",
    "PadY",
    "PadLB",
    "PadRB",
    "PadBack",
    "PadStart",
    "PadGuide",
    "PadLStick",
    "PadRStick",
)

# Linux joystick ioctl constants (verified on Ubuntu 24.04 x86_64)
_JSIOCGNAME_128 = 0x80806A13
_JSIOCGAXES = 0x80016A11
_JSIOCGBUTTONS = 0x80016A12
_JSIOCGAXMAP = 0x80406A32
_JSIOCGBTNMAP = 0x84006A34

# Positional evdev mappings (note: Linux BTN_X == BTN_NORTH 0x133, BTN_Y == BTN_WEST 0x134)
_EVDEV_BTN_TO_CAPTURE = {
    0x130: "PadA",
    0x131: "PadB",
    0x133: "PadY",
    0x134: "PadX",
    0x136: "PadLB",
    0x137: "PadRB",
    0x138: "PadLT",
    0x139: "PadRT",
    0x13A: "PadBack",
    0x13B: "PadStart",
    0x13D: "PadLStick",
    0x13E: "PadRStick",
    0x220: "PadDpadUp",
    0x221: "PadDpadDown",
    0x222: "PadDpadLeft",
    0x223: "PadDpadRight",
}

_EVDEV_BTN_TO_NAV = {
    0x130: "a",
    0x131: "b",
    0x136: "lb",
    0x137: "rb",
    0x13A: "select",
    0x13B: "start",
    0x220: "up",
    0x221: "down",
    0x222: "left",
    0x223: "right",
}

_ABS_X = 0x00
_ABS_Y = 0x01
_ABS_Z = 0x02
_ABS_RZ = 0x05
_ABS_HAT0X = 0x10
_ABS_HAT0Y = 0x11


def _read_js_transport(idx: int) -> str:
    bus_path = Path(f"/sys/class/input/js{idx}/device/id/bustype")
    try:
        raw = bus_path.read_text(encoding="utf-8", errors="ignore").strip().lower()
        if raw in ("0003", "3"):
            return "USB"
        if raw in ("0005", "5"):
            return "Bluetooth"
    except OSError:
        pass
    return ""


def _read_js_metadata(fd: int, idx: int) -> tuple[str, int, list[int], list[int]]:
    import fcntl

    name = ""
    try:
        buf = bytearray(128)
        fcntl.ioctl(fd, _JSIOCGNAME_128, buf)
        name = bytes(buf).split(b"\x00", 1)[0].decode("utf-8", errors="replace").strip()
    except OSError:
        pass
    transport = _read_js_transport(idx)
    if name and transport:
        low_name = name.lower()
        if "usb" not in low_name and "bluetooth" not in low_name:
            name = f"{name} ({transport})"
    vid = 0
    try:
        vid_path = Path(f"/sys/class/input/js{idx}/device/id/vendor")
        if vid_path.is_file():
            vid = int(vid_path.read_text(encoding="utf-8").strip(), 16)
    except (OSError, ValueError):
        vid = 0
    axes: list[int] = []
    try:
        cnt_buf = bytearray(1)
        fcntl.ioctl(fd, _JSIOCGAXES, cnt_buf)
        ax_cnt = min(64, cnt_buf[0])
        ax_buf = bytearray(64)
        fcntl.ioctl(fd, _JSIOCGAXMAP, ax_buf)
        axes = list(ax_buf[:ax_cnt])
    except OSError:
        axes = []
    btns: list[int] = []
    try:
        cnt_buf = bytearray(1)
        fcntl.ioctl(fd, _JSIOCGBUTTONS, cnt_buf)
        btn_cnt = min(512, cnt_buf[0])
        btn_buf = bytearray(1024)
        fcntl.ioctl(fd, _JSIOCGBTNMAP, btn_buf)
        btns = [struct.unpack_from("<H", btn_buf, i * 2)[0] for i in range(btn_cnt)]
    except OSError:
        btns = []
    return name, vid, axes, btns


class _LinuxPadCapture:
    """Non-blocking Linux joystick (/dev/input/js*) event poller using Python stdlib only."""

    def __init__(self, on_input: Callable[[str], bool]) -> None:
        self._on_input = on_input
        self._fds: dict[int, tuple[list[int], list[int]]] = {}
        self._source_id: int | None = None

    def start(self) -> None:
        self.stop()
        for idx in range(16):
            dev = f"/dev/input/js{idx}"
            try:
                fd = os.open(dev, os.O_RDONLY | os.O_NONBLOCK)
                _name, _vid, axes, btns = _read_js_metadata(fd, idx)
                self._fds[fd] = (axes, btns)
            except OSError:
                continue
        if self._fds:
            self._source_id = GLib.timeout_add(30, self._poll)

    def _poll(self) -> bool:
        if not self._fds:
            self._source_id = None
            return False
        for fd in list(self._fds.keys()):
            axes, btns = self._fds[fd]
            while True:
                try:
                    raw = os.read(fd, 8)
                except BlockingIOError:
                    break
                except OSError:
                    try:
                        os.close(fd)
                    except OSError:
                        pass
                    self._fds.pop(fd, None)
                    break
                if len(raw) < 8:
                    break
                _ts, value, etype, number = struct.unpack("<IhBB", raw)
                if etype & 0x80:
                    continue
                if etype == 0x01 and value == 1:
                    name = ""
                    if number < len(btns):
                        name = _EVDEV_BTN_TO_CAPTURE.get(btns[number], "")
                    if not name:
                        name = _LINUX_PAD_BUTTONS[number] if number < len(_LINUX_PAD_BUTTONS) else f"PadButton{number}"
                    if self._on_input(name):
                        self.stop()
                        return False
                    continue
                if etype == 0x02:
                    ax_code = axes[number] if number < len(axes) else -1
                    if ax_code == _ABS_Z and value > 16000:
                        if self._on_input("PadLT"):
                            self.stop()
                            return False
                        continue
                    if ax_code == _ABS_RZ and value > 16000:
                        if self._on_input("PadRT"):
                            self.stop()
                            return False
                        continue
                    if ax_code == _ABS_HAT0X and abs(value) > 16000:
                        if self._on_input("PadDpadRight" if value > 0 else "PadDpadLeft"):
                            self.stop()
                            return False
                        continue
                    if ax_code == _ABS_HAT0Y and abs(value) > 16000:
                        if self._on_input("PadDpadDown" if value > 0 else "PadDpadUp"):
                            self.stop()
                            return False
                        continue
                    if abs(value) > 22000:
                        direction = "+" if value > 0 else "-"
                        name = f"PadAxis{number}{direction}"
                        if self._on_input(name):
                            self.stop()
                            return False
                        continue
        return True

    def stop(self) -> None:
        if self._source_id is not None:
            GLib.source_remove(self._source_id)
            self._source_id = None
        for fd in list(self._fds.keys()):
            try:
                os.close(fd)
            except OSError:
                pass
        self._fds.clear()


class LinuxPadPoller:
    """Non-blocking Linux /dev/input/js* state poller for UI controller navigation."""

    def __init__(
        self,
        *,
        open_fn: Callable[[str, int], int] = os.open,
        read_fn: Callable[[int, int], bytes] = os.read,
        close_fn: Callable[[int], None] = os.close,
        stat_fn: Callable[[str], Any] = os.stat,
        metadata_fn: Callable[[int, int], tuple[str, int, list[int], list[int]]] = _read_js_metadata,
    ) -> None:
        self._open_fn = open_fn
        self._read_fn = read_fn
        self._close_fn = close_fn
        self._stat_fn = stat_fn
        self._metadata_fn = metadata_fn
        # Map device index -> [fd, stat_id, btns, flx, fly, dx, dy, name, vid, ax_map, btn_map]
        self._fds: dict[int, list[Any]] = {}
        self._scan_ticks = 0

    @staticmethod
    def _stat_id(st: Any) -> tuple[int, int, int]:
        return (int(getattr(st, "st_dev", 0)), int(getattr(st, "st_ino", 0)), int(getattr(st, "st_rdev", 0)))

    def _close_idx(self, idx: int) -> None:
        entry = self._fds.pop(idx, None)
        if entry is None:
            return
        try:
            self._close_fn(entry[0])
        except OSError:
            pass

    def _scan_devices(self) -> None:
        for idx in range(16):
            dev = f"/dev/input/js{idx}"
            if idx in self._fds:
                try:
                    cur_id = self._stat_id(self._stat_fn(dev))
                except OSError:
                    self._close_idx(idx)
                    continue
                if cur_id == self._fds[idx][1]:
                    continue
                self._close_idx(idx)
            try:
                fd = self._open_fn(dev, os.O_RDONLY | os.O_NONBLOCK)
            except OSError:
                continue
            try:
                st_id = self._stat_id(self._stat_fn(dev))
            except OSError:
                st_id = (0, 0, 0)
            try:
                name, vid, axes, btns = self._metadata_fn(fd, idx)
            except OSError:
                try:
                    self._close_fn(fd)
                except OSError:
                    pass
                continue
            self._fds[idx] = [fd, st_id, set(), 0.0, 0.0, 0.0, 0.0, name, vid, axes, btns]

    def poll(self):
        from psylaunch_core.controller_nav import ControllerState, choose_preferred_controller

        self._scan_ticks += 1
        if self._scan_ticks == 1 or self._scan_ticks % 33 == 0:
            self._scan_devices()
        if not self._fds:
            return ControllerState(connected=False)

        fallback_btn_map = {0: "a", 1: "b", 4: "lb", 5: "rb", 6: "select", 7: "start"}
        all_buttons: set[str] = set()
        lx = 0.0
        ly = 0.0
        devices: list[tuple[str, int]] = []
        for idx in list(self._fds.keys()):
            entry = self._fds[idx]
            fd, _st_id, btns, flx, fly, dx, dy, dev_name, dev_vid, ax_map, btn_map = entry
            alive = True
            while True:
                try:
                    raw = self._read_fn(fd, 8)
                except BlockingIOError:
                    break
                except OSError:
                    self._close_idx(idx)
                    alive = False
                    break
                if len(raw) < 8:
                    break
                _ts, value, etype, number = struct.unpack("<IhBB", raw)
                base_type = etype & ~0x80
                if base_type == 0x01:
                    bname = _EVDEV_BTN_TO_NAV.get(btn_map[number]) if number < len(btn_map) else fallback_btn_map.get(number)
                    if bname:
                        if value:
                            btns.add(bname)
                        else:
                            btns.discard(bname)
                elif base_type == 0x02:
                    norm = max(-1.0, min(1.0, value / 32767.0))
                    if ax_map and number < len(ax_map):
                        ax_code = ax_map[number]
                        if ax_code == _ABS_X:
                            flx = norm
                        elif ax_code == _ABS_Y:
                            fly = norm
                        elif ax_code == _ABS_HAT0X:
                            dx = norm
                        elif ax_code == _ABS_HAT0Y:
                            dy = norm
                    else:
                        if number == 0:
                            flx = norm
                        elif number == 1:
                            fly = norm
                        elif number == 6:
                            dx = norm
                        elif number == 7:
                            dy = norm
            if alive and idx in self._fds:
                entry[2] = btns
                entry[3] = flx
                entry[4] = fly
                entry[5] = dx
                entry[6] = dy
                devices.append((dev_name, dev_vid))
                all_buttons.update(btns)
                if dx < -0.5:
                    all_buttons.add("left")
                elif dx > 0.5:
                    all_buttons.add("right")
                if dy < -0.5:
                    all_buttons.add("up")
                elif dy > 0.5:
                    all_buttons.add("down")
                if abs(flx) > abs(lx):
                    lx = flx
                if abs(fly) > abs(ly):
                    ly = fly
        connected = bool(self._fds)
        if connected:
            style, pref_name = choose_preferred_controller(devices)
        else:
            style, pref_name = "none", ""
        return ControllerState(connected=connected, buttons=frozenset(all_buttons), lx=lx, ly=ly, style=style, device_name=pref_name)

    def close(self) -> None:
        for idx in list(self._fds.keys()):
            self._close_idx(idx)


def _open_rebind_dialog(
    parent_window: Gtk.Window,
    binding: ControlBinding,
    ui: dict[str, str],
    on_changed: Callable[[], None],
    style_fn: Callable[[], str] | None = None,
) -> None:
    dlg = Gtk.Window(title=binding.title, transient_for=parent_window, modal=True, default_width=600, default_height=420)
    outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8, margin_top=12, margin_bottom=12, margin_start=12, margin_end=12)

    from psylaunch_core.input_names import (
        apply_binding,
        apply_preset,
        clear_binding,
        default_bindings_map,
        display_label,
        from_gamepad_button,
        from_gdk_key,
        from_gdk_mouse_button,
        from_gdk_scroll,
        normalize_bindings_map,
    )

    actions = list(binding.actions)
    presets = list(binding.presets)
    cur_map = normalize_bindings_map(binding.getter(), actions)

    status_lbl = Gtk.Label(
        label="",
        xalign=0.0,
        wrap=True,
        wrap_mode=Pango.WrapMode.WORD_CHAR,
        max_width_chars=64,
    )
    status_lbl.add_css_class("dim-label")
    status_lbl.set_visible(False)
    outer.append(status_lbl)

    rows_box = Gtk.ListBox(selection_mode=Gtk.SelectionMode.NONE)
    rows_box.add_css_class("boxed-list")
    rows_scroll = Gtk.ScrolledWindow(
        hscrollbar_policy=Gtk.PolicyType.NEVER,
        vscrollbar_policy=Gtk.PolicyType.AUTOMATIC,
        propagate_natural_height=True,
        max_content_height=360,
        vexpand=True,
    )
    rows_scroll.set_child(rows_box)
    outer.append(rows_scroll)

    if presets:
        preset_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6)
        for pre in presets:
            pbtn = Gtk.Button(label=pre.label)

            def _on_preset(_b, preset=pre) -> None:
                cur_map.clear()
                cur_map.update(apply_preset(actions, preset))
                binding.setter(dict(cur_map))
                status_lbl.set_visible(False)
                on_changed()
                _rebuild_rows()

            pbtn.connect("clicked", _on_preset)
            preset_box.append(pbtn)
        outer.append(preset_box)

    row_refs: dict[tuple[str, str], Gtk.Button] = {}
    active_ctrls: list[tuple[Gtk.Widget, Any]] = []
    active_slot: list[tuple[str, str] | None] = [None]

    def _active_style() -> str:
        return style_fn() if style_fn is not None else ""

    def _slot_text(aid: str, slot: str) -> str:
        val = (cur_map.get(aid) or {}).get(slot, "")
        return display_label(val, style=_active_style() if slot == "gamepad" else "") if val else ui["ui.rebind.unbound"]

    def _stop_capture() -> None:
        was_capturing = bool(getattr(parent_window, "_capturing_rebind", False))
        pad_cap.stop()
        for w, ctrl in active_ctrls:
            w.remove_controller(ctrl)
        active_ctrls.clear()
        if active_slot[0] is not None and active_slot[0] in row_refs:
            aid, slot = active_slot[0]
            row_refs[(aid, slot)].set_label(_slot_text(aid, slot))
        active_slot[0] = None
        if was_capturing:
            sync_fn = getattr(parent_window, "sync_controller_after_capture", None)
            if callable(sync_fn):
                sync_fn()
        setattr(parent_window, "_capturing_rebind", False)

    def _refresh_all_buttons() -> None:
        for (aid, slot), btn in row_refs.items():
            btn.set_label(_slot_text(aid, slot))

    def _commit_binding(aid: str, canonical: str) -> None:
        nonlocal cur_map
        updated, swapped_id, err = apply_binding(cur_map, actions, aid, canonical)
        style_hint = _active_style()
        if err == "disallowed":
            act_label = next((a.label for a in actions if a.id == aid), aid)
            status_lbl.set_text(ui_text(ui, "ui.rebind.disallowed_device", input=display_label(canonical, style=style_hint), action=act_label))
            status_lbl.set_visible(True)
            return
        if err:
            return
        cur_map = updated
        binding.setter(dict(cur_map))
        if swapped_id:
            other_label = next((a.label for a in actions if a.id == swapped_id), swapped_id)
            status_lbl.set_text(ui_text(ui, "ui.rebind.swapped", input=display_label(canonical, style=style_hint), action=other_label))
            status_lbl.set_visible(True)
        else:
            status_lbl.set_visible(False)
        _refresh_all_buttons()
        on_changed()

    def _on_pad_input(raw_name: str) -> bool:
        from psylaunch_core.controller_nav import ControllerNavProcessor

        target = active_slot[0]
        canon = from_gamepad_button(raw_name)
        if not target or not canon:
            return False
        if target[1] != "gamepad":
            nintendo_east = bool(getattr(getattr(parent_window, "manifest", None), "nintendo_confirm_east", True))
            if ControllerNavProcessor.is_cancel_input(canon, style=_active_style(), nintendo_confirm_east=nintendo_east):
                _stop_capture()
                status_lbl.set_visible(False)
                return True
            return False
        _stop_capture()
        _commit_binding(target[0], canon)
        return True

    pad_cap = _LinuxPadCapture(_on_pad_input)

    def _rebuild_rows() -> None:
        _stop_capture()
        row_refs.clear()
        child = rows_box.get_first_child()
        while child is not None:
            nxt = child.get_next_sibling()
            rows_box.remove(child)
            child = nxt

        display_actions = actions if actions else []
        if not display_actions and not cur_map:
            rows_box.append(Adw.ActionRow(title=ui["ui.rebind.default_summary"], title_lines=0, sensitive=False, use_markup=False))
            return

        iter_items = [(a.id, a.label, a.allowed_devices, a.allow_empty) for a in display_actions]
        if not iter_items:
            iter_items = [(k, k, ("keyboard", "mouse", "wheel"), True) for k in sorted(cur_map.keys())]

        for aid, alabel, allowed_devs, allow_empty in iter_items:
            erow = Adw.ActionRow(title=alabel, title_lines=0, use_markup=False)
            slots_to_show = []
            if any(d in ("keyboard", "mouse", "wheel") for d in allowed_devs):
                slots_to_show.append(("keyboard", ui["ui.rebind.keyboard_slot"]))
            if "gamepad" in allowed_devs:
                slots_to_show.append(("gamepad", ui["ui.rebind.gamepad_slot"]))

            for slot, slot_label in slots_to_show:
                btn = Gtk.Button(label=_slot_text(aid, slot), valign=Gtk.Align.CENTER)
                btn.update_property([Gtk.AccessibleProperty.LABEL], [f"{alabel}: {slot_label}"])
                row_refs[(aid, slot)] = btn

                def _start_capture(_b, act_id=aid, s=slot, button=btn) -> None:
                    _stop_capture()
                    setattr(parent_window, "_capturing_rebind", True)
                    active_slot[0] = (act_id, s)
                    button.set_label("...")
                    status_lbl.set_text(ui["ui.rebind.press_prompt"])
                    status_lbl.set_visible(True)

                    key_ctrl = Gtk.EventControllerKey()

                    def _on_key(_c, keyval: int, keycode: int, _state: Gdk.ModifierType) -> bool:
                        name = Gdk.keyval_name(keyval) or ""
                        if name == "Escape":
                            _stop_capture()
                            status_lbl.set_visible(False)
                            return True
                        if s == "gamepad":
                            return True
                        canon = from_gdk_key(keyval=keyval, keycode=keycode, name=name)
                        _stop_capture()
                        if canon:
                            _commit_binding(act_id, canon)
                        return True

                    key_ctrl.connect("key-pressed", _on_key)
                    dlg.add_controller(key_ctrl)
                    active_ctrls.append((dlg, key_ctrl))

                    if s != "gamepad":
                        click_ctrl = Gtk.GestureClick(button=0)

                        def _on_click(_g, _n_press: int, _x: float, _y: float) -> None:
                            canon = from_gdk_mouse_button(_g.get_current_button())
                            _stop_capture()
                            if canon:
                                _commit_binding(act_id, canon)

                        click_ctrl.connect("pressed", _on_click)
                        dlg.add_controller(click_ctrl)
                        active_ctrls.append((dlg, click_ctrl))

                        scroll_ctrl = Gtk.EventControllerScroll(flags=Gtk.EventControllerScrollFlags.BOTH_AXES)

                        def _on_scroll(_sc, dx: float, dy: float) -> bool:
                            canon = from_gdk_scroll(dx, dy)
                            _stop_capture()
                            if canon:
                                _commit_binding(act_id, canon)
                            return True

                        scroll_ctrl.connect("scroll", _on_scroll)
                        dlg.add_controller(scroll_ctrl)
                        active_ctrls.append((dlg, scroll_ctrl))
                    pad_cap.start()
                    button.grab_focus()

                btn.connect("clicked", _start_capture)
                erow.add_suffix(btn)

                if allow_empty:
                    clr_btn = Gtk.Button(label=ui["ui.rebind.clear"], valign=Gtk.Align.CENTER)
                    clr_btn.update_property([Gtk.AccessibleProperty.LABEL], [f"{ui['ui.rebind.clear']}: {alabel} ({slot_label})"])

                    def _on_clear(_b, act_id=aid, s=slot) -> None:
                        nonlocal cur_map
                        _stop_capture()
                        cur_map = clear_binding(cur_map, actions, act_id, s)
                        binding.setter(dict(cur_map))
                        _refresh_all_buttons()
                        on_changed()

                    clr_btn.connect("clicked", _on_clear)
                    erow.add_suffix(clr_btn)

            rows_box.append(erow)

    footer_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=8, margin_top=8, halign=Gtk.Align.END)
    reset_btn = Gtk.Button(label=ui["ui.rebind.reset"])

    def _on_reset(_b) -> None:
        nonlocal cur_map
        _stop_capture()
        cur_map = default_bindings_map(actions)
        binding.setter(dict(cur_map))
        status_lbl.set_visible(False)
        on_changed()
        _rebuild_rows()

    reset_btn.connect("clicked", _on_reset)
    close_btn = Gtk.Button(label=ui["ui.rebind.close"])
    close_btn.connect("clicked", lambda _b: dlg.close())
    footer_box.append(reset_btn)
    footer_box.append(close_btn)
    outer.append(footer_box)

    dlg.connect("close-request", lambda _d: (_stop_capture(), False)[1])
    _rebuild_rows()
    dlg.set_child(outer)
    dlg.present()
    return dlg
