"""Generic GTK 4 + libadwaita builders for all 11 Psylaunch control primitives."""
from __future__ import annotations

from dataclasses import dataclass
import os
from pathlib import Path
import struct
from typing import Any, Callable

import gi

gi.require_version("Gtk", "4.0")
gi.require_version("Adw", "1")
from gi.repository import Adw, Gdk, Gio, GLib, Gtk, Pango  # noqa: E402

from psylaunch_core.drivers import RuntimeSession, format_number  # noqa: E402
from psylaunch_core.manifest import ChoiceOption, _json_equals  # noqa: E402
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
                        session.set_game_dir(Path(gf.get_path()))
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
                sub = str(session.game_dir) if game_ready_fn() else binding.subtitle
            else:
                sub = str(val) if val else binding.subtitle
            row.set_subtitle(sub)

        return RenderedControl(binding, row, btn_browse, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "action_row":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        btn = Gtk.Button(label=binding.button_label or binding.title, valign=Gtk.Align.CENTER)
        btn.connect("clicked", lambda _b: on_action(binding))
        row.add_suffix(btn)
        return RenderedControl(binding, row, btn, lambda _v: None, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "rebind_table":
        row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        btn = Gtk.Button(label=ui["ui.rebind.configure"], valign=Gtk.Align.CENTER)
        btn.connect("clicked", lambda _b: _open_rebind_dialog(parent_window, binding, ui, on_changed))
        row.add_suffix(btn)

        def _refresh(val: Any) -> None:
            if not val:
                row.set_subtitle(binding.subtitle or ui["ui.rebind.default_summary"])
            elif isinstance(val, (dict, list)):
                from psylaunch_core.manifest import ui_text

                n = len(val)
                row.set_subtitle(ui_text(ui, "ui.rebind.count_one" if n == 1 else "ui.rebind.count_other", count=n))

        return RenderedControl(binding, row, btn, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    if ctype == "ordered_list":
        container = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        header = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
        header.set_focusable(True)
        list_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=4)
        container.append(header)
        container.append(list_box)

        def _rebuild(items: list[Any]) -> None:
            while (child := list_box.get_first_child()) is not None:
                list_box.remove(child)
            if not items:
                empty_row = Adw.ActionRow(title=ui["ui.list.empty"], sensitive=False, use_markup=False)
                list_box.append(empty_row)
                return
            for idx, entry in enumerate(items):
                if isinstance(entry, dict):
                    label = str(entry.get("name") or entry.get("id") or idx)
                    enabled = bool(entry.get("enabled", True))
                else:
                    label = str(entry)
                    enabled = True
                erow = Adw.ActionRow(title=label, title_lines=0, use_markup=False)
                sw = Gtk.Switch(active=enabled, valign=Gtk.Align.CENTER)
                btn_up = Gtk.Button(label=ui["ui.list.move_up"], valign=Gtk.Align.CENTER)
                btn_down = Gtk.Button(label=ui["ui.list.move_down"], valign=Gtk.Align.CENTER)
                btn_up.set_sensitive(idx > 0)
                btn_down.set_sensitive(idx + 1 < len(items))

                def _toggle_item(w, _pspec, i=idx, arr=items) -> None:
                    nxt = list(arr)
                    cur_e = nxt[i]
                    if isinstance(cur_e, dict):
                        updated = dict(cur_e)
                        updated["enabled"] = bool(w.get_active())
                        nxt[i] = updated
                        _wrap_change(binding.setter, nxt)

                def _move_item(_b, i=idx, delta=-1, arr=items) -> None:
                    j = i + delta
                    if 0 <= j < len(arr):
                        nxt = list(arr)
                        nxt[i], nxt[j] = nxt[j], nxt[i]
                        _wrap_change(binding.setter, nxt)

                sw.connect("notify::active", _toggle_item)
                btn_up.connect("clicked", lambda b, i=idx, arr=items: _move_item(b, i, -1, arr))
                btn_down.connect("clicked", lambda b, i=idx, arr=items: _move_item(b, i, 1, arr))
                if isinstance(entry, dict):
                    erow.add_suffix(sw)
                erow.add_suffix(btn_up)
                erow.add_suffix(btn_down)
                list_box.append(erow)

        def _refresh(val: Any) -> None:
            items = list(val) if isinstance(val, (list, tuple)) else []
            _rebuild(items)

        return RenderedControl(binding, container, header, _refresh, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)

    # Fallback for unexpected future control type (should be rejected by Gate 1)
    row = Adw.ActionRow(title=binding.title, subtitle=binding.subtitle, title_lines=0, subtitle_lines=0, use_markup=False)
    return RenderedControl(binding, row, row, lambda _v: None, ui, session.data_dir, lambda: session.game_dir, game_ready_fn)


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


class _LinuxPadCapture:
    """Non-blocking Linux joystick (/dev/input/js*) event poller using Python stdlib only."""

    def __init__(self, on_input: Callable[[str], None]) -> None:
        self._on_input = on_input
        self._fds: list[int] = []
        self._source_id: int | None = None

    def start(self) -> None:
        self.stop()
        for idx in range(4):
            dev = f"/dev/input/js{idx}"
            try:
                fd = os.open(dev, os.O_RDONLY | os.O_NONBLOCK)
                self._fds.append(fd)
            except OSError:
                continue
        if self._fds:
            self._source_id = GLib.timeout_add(30, self._poll)

    def _poll(self) -> bool:
        if not self._fds:
            self._source_id = None
            return False
        for fd in list(self._fds):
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
                    if fd in self._fds:
                        self._fds.remove(fd)
                    break
                if len(raw) < 8:
                    break
                _ts, value, etype, number = struct.unpack("<IhBB", raw)
                if etype & 0x80:
                    continue
                if etype == 0x01 and value == 1:
                    name = _LINUX_PAD_BUTTONS[number] if number < len(_LINUX_PAD_BUTTONS) else f"PadButton{number}"
                    self.stop()
                    self._on_input(name)
                    return False
                if etype == 0x02 and abs(value) > 22000:
                    direction = "+" if value > 0 else "-"
                    name = f"PadAxis{number}{direction}"
                    self.stop()
                    self._on_input(name)
                    return False
        return True

    def stop(self) -> None:
        if self._source_id is not None:
            GLib.source_remove(self._source_id)
            self._source_id = None
        for fd in self._fds:
            try:
                os.close(fd)
            except OSError:
                pass
        self._fds.clear()


def _open_rebind_dialog(
    parent_window: Gtk.Window,
    binding: ControlBinding,
    ui: dict[str, str],
    on_changed: Callable[[], None],
) -> None:
    dlg = Gtk.Window(title=binding.title, transient_for=parent_window, modal=True, default_width=460, default_height=360)
    outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8, margin_top=12, margin_bottom=12, margin_start=12, margin_end=12)
    rows_box = Gtk.ListBox(selection_mode=Gtk.SelectionMode.NONE)
    rows_box.add_css_class("boxed-list")
    outer.append(rows_box)

    raw = binding.getter()
    cur_map: dict[str, str] = {}
    if isinstance(raw, dict):
        cur_map = {str(k): str(v) for k, v in raw.items()}

    row_refs: dict[str, tuple[Adw.ActionRow, Gtk.Button]] = {}
    active_key_ctrl: list[tuple[Gtk.Widget, Gtk.EventControllerKey] | None] = [None]
    active_action: list[str | None] = [None]

    def _stop_capture() -> None:
        pad_cap.stop()
        if active_key_ctrl[0] is not None:
            w, ctrl = active_key_ctrl[0]
            w.remove_controller(ctrl)
            active_key_ctrl[0] = None
        if active_action[0] is not None and active_action[0] in row_refs:
            row_refs[active_action[0]][1].set_label(cur_map.get(active_action[0], "") or ui["ui.rebind.unbound"])
        active_action[0] = None

    def _commit_binding(act: str, new_input: str) -> None:
        prev = cur_map.get(act, "")
        for other_act, other_key in list(cur_map.items()):
            if other_act != act and other_key == new_input:
                cur_map[other_act] = prev
        cur_map[act] = new_input
        binding.setter(dict(cur_map))
        for k, (erow, button) in row_refs.items():
            val = cur_map.get(k, "")
            erow.set_subtitle(val)
            button.set_label(val or ui["ui.rebind.unbound"])
        on_changed()

    def _on_pad_input(name: str) -> None:
        act = active_action[0]
        _stop_capture()
        if act:
            _commit_binding(act, name)

    pad_cap = _LinuxPadCapture(_on_pad_input)

    def _rebuild_rows() -> None:
        _stop_capture()
        row_refs.clear()
        child = rows_box.get_first_child()
        while child is not None:
            nxt = child.get_next_sibling()
            rows_box.remove(child)
            child = nxt
        if not cur_map:
            rows_box.append(Adw.ActionRow(title=ui["ui.rebind.default_summary"], sensitive=False, use_markup=False))
            return
        for action_name, key_name in sorted(cur_map.items()):
            erow = Adw.ActionRow(title=action_name, subtitle=key_name, use_markup=False)
            btn = Gtk.Button(label=key_name or ui["ui.rebind.unbound"], valign=Gtk.Align.CENTER)
            row_refs[action_name] = (erow, btn)

            def _start_capture(_b, act=action_name, button=btn) -> None:
                _stop_capture()
                active_action[0] = act
                button.set_label("...")
                ctrl = Gtk.EventControllerKey()

                def _on_key(_c, keyval: int, _keycode: int, _state: Gdk.ModifierType) -> bool:
                    name = Gdk.keyval_name(keyval) or ""
                    _stop_capture()
                    if name and name != "Escape":
                        _commit_binding(act, name)
                    return True

                ctrl.connect("key-pressed", _on_key)
                button.add_controller(ctrl)
                active_key_ctrl[0] = (button, ctrl)
                pad_cap.start()
                button.grab_focus()

            btn.connect("clicked", _start_capture)
            erow.add_suffix(btn)
            rows_box.append(erow)

    add_box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=6, margin_top=6)
    add_entry = Gtk.Entry(placeholder_text=ui["ui.rebind.action_placeholder"], hexpand=True)
    add_btn = Gtk.Button(label=ui["ui.rebind.add"])

    def _on_add(_w=None) -> None:
        name = add_entry.get_text().strip()
        if not name:
            return
        if name not in cur_map:
            cur_map[name] = ""
            binding.setter(dict(cur_map))
            on_changed()
            _rebuild_rows()
        add_entry.set_text("")

    add_btn.connect("clicked", _on_add)
    add_entry.connect("activate", _on_add)
    add_box.append(add_entry)
    add_box.append(add_btn)
    outer.append(add_box)

    dlg.connect("close-request", lambda _d: (_stop_capture(), False)[1])
    _rebuild_rows()
    dlg.set_child(outer)
    dlg.present()
    return dlg
