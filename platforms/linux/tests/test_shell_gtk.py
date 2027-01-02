"""Unit tests for Linux shell CLI (--play, UI-tree, hosting synthesis, secret masking)."""
from __future__ import annotations

import json
import os
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
LINUX_DIR = ROOT / "platforms" / "linux"
DEMO_DIR = ROOT / "demo-game"
STD_PATH = ROOT / "core" / "std_controls.json"

sys.path.insert(0, str(LINUX_DIR))

from psylaunch_core import RuntimeSession, build_ui_tree, load_manifest  # noqa: E402


class LinuxShellTests(unittest.TestCase):
    def test_ui_tree_hosting_modes_and_secret_masking(self) -> None:
        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"")
            session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir)
            session.set_value("access_token", "top-secret-token-xyz", save=False)

            tree = build_ui_tree(session, theme="light")
            raw_json = json.dumps(tree)
            self.assertNotIn("top-secret-token-xyz", raw_json)
            self.assertEqual(tree["home"]["gameCopyFooter"]["statusSubtitle"], "Synthetic Demo Build")
            self.assertEqual(tree["navigation"][0]["id"], "display")
            self.assertEqual(tree["backButton"]["label"], "Back")

            hosting_tab = next(t for t in tree["tabs"] if t["id"] == "hosting")
            match_sec = next(s for s in hosting_tab["sections"] if s["id"] == "match")
            ff_ctrl = next(c for c in match_sec["controls"] if c["id"] == "hosting_rule_friendly_fire")
            rs_ctrl = next(c for c in match_sec["controls"] if c["id"] == "hosting_rule_round_seconds")
            self.assertTrue(ff_ctrl["visible"])
            self.assertFalse(rs_ctrl["visible"])

            session.set_hosting_mode("time_trial")
            tree2 = build_ui_tree(session, theme="dark")
            hosting_tab2 = next(t for t in tree2["tabs"] if t["id"] == "hosting")
            match_sec2 = next(s for s in hosting_tab2["sections"] if s["id"] == "match")
            ff_ctrl2 = next(c for c in match_sec2["controls"] if c["id"] == "hosting_rule_friendly_fire")
            rs_ctrl2 = next(c for c in match_sec2["controls"] if c["id"] == "hosting_rule_round_seconds")
            self.assertFalse(ff_ctrl2["visible"])
            self.assertTrue(rs_ctrl2["visible"])

            session.restore_tab_defaults("hosting")
            self.assertEqual(session.get_hosting_mode(), "coop")

            display_tab = next(t for t in tree["tabs"] if t["id"] == "display")
            res_ctrl = next(c for c in display_tab["sections"][0]["controls"] if c["id"] == "resolution")
            self.assertGreaterEqual(len(res_ctrl["choices"]), 5)
            self.assertEqual(res_ctrl["formattedValue"], "Automatic")

            controls_tab = next(t for t in tree["tabs"] if t["id"] == "controls")
            tok_ctrl = next(c for c in controls_tab["sections"][0]["controls"] if c["id"] == "access_token")
            self.assertEqual(tok_ctrl["value"], "********")
            self.assertEqual(tok_ctrl["formattedValue"], "********")

    def test_headless_play_dry_run_without_display(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            out_plan = Path(td) / "plan.json"
            env = os.environ.copy()
            env.pop("DISPLAY", None)
            env.pop("WAYLAND_DISPLAY", None)
            proc = subprocess.run(
                [
                    sys.executable,
                    str(LINUX_DIR / "psylaunch-linux"),
                    "--demo",
                    str(DEMO_DIR),
                    "--play",
                    "--dry-run",
                    "--launch-plan-out",
                    str(out_plan),
                ],
                env=env,
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(proc.returncode, 0, proc.stderr)
            plan = json.loads(out_plan.read_text(encoding="utf-8"))
            self.assertEqual(plan["executable"], "skyline-sample-bin")
            self.assertEqual(plan["env"]["SKYLINE_DEMO"], "1")
            self.assertEqual(plan["env"]["SKYLINE_SHOW_FPS"], "0")

    def test_headless_play_executes_real_binary(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            manifest_dir = td_path / "manifest"
            manifest_dir.mkdir()
            for fname in ("launcher.json", "strings.json", "hosting-options.json", "psylaunch.lock.json"):
                (manifest_dir / fname).write_text((DEMO_DIR / fname).read_text(encoding="utf-8"), encoding="utf-8")
            (manifest_dir / "assets").mkdir()
            (manifest_dir / "assets" / "icon.svg").write_text(
                (DEMO_DIR / "assets" / "icon.svg").read_text(encoding="utf-8"), encoding="utf-8"
            )
            marker_out = td_path / "ran.json"
            fake_bin = td_path / "fake-game.py"
            fake_bin.write_text(
                "#!/usr/bin/env python3\n"
                "import json, os, sys\n"
                f"open({str(marker_out)!r}, 'w').write(json.dumps({{'args': sys.argv[1:], 'demo': os.environ.get('SKYLINE_DEMO')}}))\n",
                encoding="utf-8",
            )
            fake_bin.chmod(fake_bin.stat().st_mode | stat.S_IXUSR)
            adapter = manifest_dir / "adapter.py"
            adapter.write_text(
                (DEMO_DIR / "adapter.py").read_text(encoding="utf-8").replace(
                    '"executable": "skyline-sample-bin"',
                    f'"executable": {str(fake_bin)!r}',
                ),
                encoding="utf-8",
            )

            proc = subprocess.run(
                [sys.executable, str(LINUX_DIR / "psylaunch-linux"), "--demo", str(manifest_dir), "--play"],
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(proc.returncode, 0, proc.stderr)
            ran = json.loads(marker_out.read_text(encoding="utf-8"))
            self.assertEqual(ran["demo"], "1")
            self.assertIn("--demo", ran["args"])

    def test_set_game_dir_and_resolve_launch_executable(self) -> None:
        from psylaunch_core import detect_game_edition_status, resolve_launch_executable

        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_a = Path(td) / "game_a"
            game_b = Path(td) / "game_b"
            data_dir.mkdir()
            game_a.mkdir()
            game_b.mkdir()
            (game_a / "skyline_data.pak").write_bytes(b"")
            session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_a)
            self.assertTrue(detect_game_edition_status(session)[0])
            session.set_game_dir(game_b)
            self.assertEqual(session.game_dir, game_b.resolve())
            self.assertFalse(detect_game_edition_status(session)[0])

            local_bin = game_b / "run-local"
            local_bin.write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
            local_bin.chmod(local_bin.stat().st_mode | stat.S_IXUSR)
            self.assertEqual(resolve_launch_executable("run-local", str(game_b)), str(local_bin))
            self.assertEqual(resolve_launch_executable("./run-local", str(game_b)), str(game_b / "run-local"))

    def test_gtk_overlap_detector_catches_overlap(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Gtk
            from psylaunch_gtk.window import LauncherWindow
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")

        # Exercise _walk_layout_problems directly on a Gtk.Box whose widgets have forced overlapping bounds
        class _FakeRect:
            def __init__(self, x: float, y: float, w: float, h: float) -> None:
                self._x, self._y, self._w, self._h = x, y, w, h

            def get_x(self) -> float:
                return self._x

            def get_y(self) -> float:
                return self._y

            def get_width(self) -> float:
                return self._w

            def get_height(self) -> float:
                return self._h

        box = Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL)
        a = Gtk.Button(label="One")
        b = Gtk.Button(label="Two")
        box.append(a)
        box.append(b)
        a.compute_bounds = lambda _r: (True, _FakeRect(0, 0, 100, 32))  # type: ignore[method-assign]
        b.compute_bounds = lambda _r: (True, _FakeRect(50, 0, 100, 32))  # type: ignore[method-assign]
        box.get_width = lambda: 200  # type: ignore[method-assign]
        box.get_height = lambda: 40  # type: ignore[method-assign]
        problems = LauncherWindow._walk_layout_problems(None, box, "test")  # type: ignore[arg-type]
        self.assertTrue(any("overlapping sibling widgets" in p for p in problems), problems)

        b.compute_bounds = lambda _r: (True, _FakeRect(110, 0, 100, 32))  # type: ignore[method-assign]
        self.assertEqual(LauncherWindow._walk_layout_problems(None, box, "test"), [])  # type: ignore[arg-type]

    def test_controller_navigation_and_hints(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import ControllerState, RuntimeSession, load_manifest
            from psylaunch_gtk.window import PsylaunchWindow
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native", std_catalog_path=STD_PATH)
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"")
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="dev.psylaunch.ControllerTest")
            win_holder: list[PsylaunchWindow] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark")
                win_holder.append(win)
                try:
                    # Window fits within 1280x800
                    dw, dh = win.get_default_size()
                    self.assertLessEqual(dw, 1280)
                    self.assertLessEqual(dh, 800)
                    self.assertFalse(win._controller_hints_label.get_visible())

                    # Connecting controller shows hints
                    acts = win.inject_controller_state(ControllerState(connected=True, buttons=frozenset(), style="playstation"), now_ms=100, is_focused=True)
                    self.assertEqual(acts, [])
                    self.assertTrue(win._controller_hints_label.get_visible())
                    self.assertIn(manifest.ui_strings["ui.controller.hints_home"], win._controller_hints_label.get_label())
                    self.assertIn(manifest.ui_strings["ui.controller.detected_playstation"], win._controller_hints_label.get_label())

                    # Ignored when unfocused, game running, or capturing rebind
                    self.assertEqual(
                        win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"down"})), now_ms=200, is_focused=False),
                        [],
                    )
                    win._launch_state = "running"
                    self.assertEqual(
                        win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"down"})), now_ms=300, is_focused=True),
                        [],
                    )
                    win._launch_state = "idle"
                    win._capturing_rebind = True
                    self.assertEqual(
                        win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"down"})), now_ms=400, is_focused=True),
                        [],
                    )
                    win._capturing_rebind = False
                    win.inject_controller_state(ControllerState(connected=True, buttons=frozenset()), now_ms=450, is_focused=True)

                    # Move focus in keyboard order and switch pages with LB/RB, adjust slider, B returns home
                    acts2 = win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"down"})), now_ms=500, is_focused=True)
                    self.assertEqual(acts2, ["move_down"])
                    win.show_page(manifest.tabs[0].id)
                    self.assertIn(manifest.ui_strings["ui.controller.hints_pages"], win._controller_hints_label.get_label())
                    win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"rb"})), now_ms=600, is_focused=True)
                    self.assertEqual(win.stack.get_visible_child_name(), manifest.tabs[1].id)
                    win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"lb"})), now_ms=700, is_focused=True)
                    self.assertEqual(win.stack.get_visible_child_name(), manifest.tabs[0].id)

                    # Adjust a slider via move_right
                    fov_rc = win._rendered_controls.get("fov")
                    if fov_rc is not None:
                        before_val = fov_rc.binding.getter()
                        win.set_focus(fov_rc.focus_widget)
                        win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"right"})), now_ms=800, is_focused=True)
                        self.assertNotEqual(fov_rc.binding.getter(), before_val)

                    # B returns to Home
                    win.inject_controller_state(ControllerState(connected=True, buttons=frozenset({"b"})), now_ms=900, is_focused=True)
                    self.assertEqual(win.stack.get_visible_child_name(), "home")
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(len(win_holder), 1)

    def test_nintendo_south_confirm_and_diagram_extra_hints(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import ControllerState, RuntimeSession, load_manifest
            from psylaunch_gtk.controller_diagram import build_controller_diagram_widget
            from psylaunch_gtk.window import PsylaunchWindow
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")
        import shutil

        with tempfile.TemporaryDirectory() as td:
            game = Path(td) / "game_south"
            shutil.copytree(DEMO_DIR, game)
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"] = {
                "enabled": True,
                "supportedTypes": ["xbox", "playstation", "nintendo"],
                "defaultLayout": "nintendo",
                "nintendoConfirmStyle": "south",
            }
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            manifest = load_manifest(game, platform="linux", environment="native")
            self.assertFalse(manifest.nintendo_confirm_east)
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "gamedir"
            data_dir.mkdir()
            game_dir.mkdir()
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="io.psylaunch.test.south")
            ran: list[bool] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark")
                try:
                    win.inject_controller_state(
                        ControllerState(connected=True, buttons=frozenset(), style="nintendo"),
                        now_ms=100,
                        is_focused=True,
                    )
                    self.assertIn(manifest.ui_strings["ui.controller.hints_home_nintendo_south"], win._controller_hints_label.get_label())
                    win.show_page(manifest.tabs[0].id)
                    self.assertIn(manifest.ui_strings["ui.controller.hints_pages_nintendo_south"], win._controller_hints_label.get_label())

                    extra_state = {"val": "Buttons"}
                    outer, _focus, update_diag = build_controller_diagram_widget(
                        "Test",
                        manifest.ui_strings,
                        {},
                        supported_layouts=["xbox", "playstation", "nintendo"],
                        initial_layout="nintendo",
                        nintendo_confirm_east=False,
                        extra_hints_fn=lambda lay: [f"Touchpad: {extra_state['val']}"] if lay == "playstation" else [],
                    )
                    labels: list[Gtk.Label] = []
                    child = outer.get_first_child()
                    while child is not None:
                        if isinstance(child, Gtk.Label):
                            labels.append(child)
                        child = child.get_next_sibling()
                    extra_lbl, hint_lbl = labels[0], labels[1]
                    self.assertFalse(extra_lbl.get_visible())
                    self.assertEqual(hint_lbl.get_label(), manifest.ui_strings["ui.controller.diagram_hint_nintendo_south"])

                    update_diag("playstation", None)
                    self.assertTrue(extra_lbl.get_visible())
                    self.assertEqual(extra_lbl.get_label(), "Touchpad: Buttons")
                    extra_state["val"] = "Cursor"
                    update_diag(None, None)
                    self.assertEqual(extra_lbl.get_label(), "Touchpad: Cursor")
                    update_diag("xbox", None)
                    self.assertFalse(extra_lbl.get_visible())
                    ran.append(True)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(ran, [True])

    def test_room_browser_filters_and_server_override(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.window import PsylaunchWindow
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            mock_dcote = Path(__file__).resolve().parents[3] / "tests" / "fixtures" / "mock-dcote"
            manifest = load_manifest(mock_dcote, platform="linux", environment="native")
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="io.psylaunch.test.browser")
            ran: list[bool] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark", is_demo=True, enable_pad_poll=False)
                try:
                    win.show_page("multiplayer_join")
                    self.assertEqual(len(win._browser_lobbies), 2)
                    win._browser_filter_btns["online"].set_active(True)
                    self.assertEqual(len(win._browser_lobbies), 1)
                    self.assertFalse(win._browser_lobbies[0].is_lan)
                    win._browser_filter_btns["local"].set_active(True)
                    self.assertEqual(len(win._browser_lobbies), 1)
                    self.assertTrue(win._browser_lobbies[0].is_lan)
                    win._render_browser_lobbies([], status_text="")
                    self.assertTrue(win._browser_status_lbl.get_visible())
                    self.assertEqual(win._browser_status_lbl.get_label(), manifest.ui_strings["ui.browser.empty_local"])

                    win._browser_server_entry.set_text("bad server")
                    win._apply_browser_server_override()
                    self.assertEqual(win._browser_status_lbl.get_label(), manifest.ui_strings["ui.browser.server_invalid"])
                    win._browser_server_entry.set_text("198.51.100.7:27780")
                    win._apply_browser_server_override()
                    self.assertEqual(session.get_psynet_server_override(), "198.51.100.7:27780")
                    win._reset_browser_server_override()
                    self.assertEqual(session.get_psynet_server_override(), "")
                    self.assertEqual(win._browser_server_entry.get_text(), "")
                    ran.append(True)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(ran, [True])

    def test_preparation_dialog_completion_and_nocancel(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, GLib, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.window import PsylaunchWindow
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")
        import shutil
        import sys
        import time
        from psylaunch_core import GameAdapterRunner

        def _find_buttons_and_labels(root_widget: Gtk.Widget) -> tuple[list[Gtk.Button], list[Gtk.Label]]:
            buttons: list[Gtk.Button] = []
            labels: list[Gtk.Label] = []
            stack = [root_widget]
            while stack:
                w = stack.pop()
                if isinstance(w, Gtk.Button):
                    buttons.append(w)
                elif isinstance(w, Gtk.Label):
                    labels.append(w)
                child = w.get_first_child()
                while child is not None:
                    stack.append(child)
                    child = child.get_next_sibling()
            return buttons, labels

        def _pump_until(cond, timeout_s: float = 5.0) -> bool:
            ctx = GLib.MainContext.default()
            deadline = time.monotonic() + timeout_s
            while time.monotonic() < deadline:
                while ctx.pending():
                    ctx.iteration(False)
                if cond():
                    return True
                time.sleep(0.015)
            return cond()

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            manifest_dir = root / "manifest"
            shutil.copytree(DEMO_DIR, manifest_dir)
            m_doc = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            inst_cfg = m_doc.setdefault("capabilities", {}).setdefault("installer", {})
            inst_cfg["enabled"] = True
            inst_cfg["supportsCancel"] = False
            inst_cfg["supportsHide"] = False
            (manifest_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            manifest = load_manifest(manifest_dir, platform="linux", environment="native")

            data_dir = root / "data"
            init_game = root / "init_game"
            valid_game = root / "valid_game"
            invalid_game = root / "invalid_game"
            for d in (data_dir, init_game, valid_game, invalid_game):
                d.mkdir()
            (valid_game / "skyline_data.pak").write_bytes(b"ok")

            gate1 = root / "gate1"
            stub = root / "stub_adapter.py"
            stub.write_text(
                "import json, os, sys, time\n"
                "mode, extra, gate = sys.argv[1], sys.argv[2], sys.argv[3]\n"
                "sys.stdin.read()\n"
                "print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.25, 'message': '', 'step': 'Working'}), flush=True)\n"
                "deadline = time.monotonic() + 5.0\n"
                "while not os.path.exists(gate) and time.monotonic() < deadline:\n"
                "    time.sleep(0.015)\n"
                "if mode == 'valid':\n"
                "    print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'gameDir': extra, 'message': 'Install finished cleanly.', 'refreshSettings': True}}), flush=True)\n"
                "elif mode == 'invalid':\n"
                "    print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'gameDir': extra, 'message': 'Done'}}), flush=True)\n"
                "else:\n"
                "    print('stderr leak ' + extra, file=sys.stderr, flush=True)\n"
                "    print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': False, 'error': {'code': 'install_failed', 'message': 'Disk error with ' + extra}}), flush=True)\n",
                encoding="utf-8",
            )

            app = Adw.Application(application_id="io.psylaunch.test.prep")
            ran: list[bool] = []

            def _on_activate(_app) -> None:
                session = RuntimeSession(manifest, data_dir, init_game)
                win = PsylaunchWindow(app, session, GameAdapterRunner([sys.executable, str(stub), "valid", str(valid_game), str(gate1)], root), "dark", enable_pad_poll=False)
                try:
                    # Case 1: supportsCancel=False, supportsHide=False, valid gameDir + completion message
                    dlg = win.start_preparation(action_id="prepare_install")
                    self.assertIsNotNone(dlg)
                    self.assertTrue(_pump_until(lambda: any(l.get_label() == "Working" for l in _find_buttons_and_labels(dlg)[1])))
                    btns, lbls = _find_buttons_and_labels(dlg)
                    cancel_btn = next(b for b in btns if b.get_label() == manifest.ui_strings["ui.prep.cancel"])
                    hide_btn = next(b for b in btns if b.get_label() == manifest.ui_strings["ui.prep.hide"])
                    self.assertFalse(cancel_btn.get_sensitive())
                    self.assertFalse(hide_btn.get_visible())
                    self.assertTrue(any(l.get_label() == manifest.ui_strings["ui.prep.cannot_cancel"] for l in lbls))
                    self.assertTrue(dlg.emit("close-request"))
                    self.assertIsNotNone(win._active_prep)

                    gate1.write_text("go", encoding="utf-8")
                    self.assertTrue(_pump_until(lambda: win._active_prep is None))
                    self.assertEqual(session.game_dir.resolve(), valid_game.resolve())
                    btns, lbls = _find_buttons_and_labels(dlg)
                    self.assertTrue(any(l.get_label() == manifest.ui_strings["ui.prep.complete"] for l in lbls))
                    self.assertTrue(any(l.get_label() == "Install finished cleanly." for l in lbls))
                    close_btn = next(b for b in btns if b.get_label() == manifest.ui_strings["ui.prep.close"])
                    self.assertTrue(close_btn.get_sensitive())
                    close_btn.emit("clicked")
                    self.assertTrue(_pump_until(lambda: win._prep_dialog is None))

                    # Case 2: invalid gameDir leaves session.game_dir unchanged
                    gate2 = root / "gate2"
                    gate2.write_text("go", encoding="utf-8")
                    win.runner = GameAdapterRunner([sys.executable, str(stub), "invalid", str(invalid_game), str(gate2)], root)
                    dlg2 = win.start_preparation(action_id="prepare_install")
                    self.assertTrue(_pump_until(lambda: win._active_prep is None))
                    self.assertEqual(session.game_dir.resolve(), valid_game.resolve())
                    btns2, lbls2 = _find_buttons_and_labels(dlg2)
                    self.assertTrue(any(l.get_label() == manifest.ui_strings["ui.prep.invalid_game_dir"] for l in lbls2))
                    close_btn2 = next(b for b in btns2 if b.get_label() == manifest.ui_strings["ui.prep.close"])
                    close_btn2.emit("clicked")
                    self.assertTrue(_pump_until(lambda: win._prep_dialog is None))

                    # Case 3: failure with secret shows Export Failure Log and redacts secret
                    redaction_marker = "TEST_PREP_REDACTION_MARKER_99"
                    session.set_value("access_token", redaction_marker)
                    gate3 = root / "gate3"
                    gate3.write_text("go", encoding="utf-8")
                    win.runner = GameAdapterRunner([sys.executable, str(stub), "fail", redaction_marker, str(gate3)], root)
                    dlg3 = win.start_preparation(action_id="prepare_install")
                    self.assertTrue(_pump_until(lambda: win._active_prep is None))
                    btns3, lbls3 = _find_buttons_and_labels(dlg3)
                    self.assertTrue(any(l.get_label() == manifest.ui_strings["ui.prep.failed"] for l in lbls3))
                    export_btn = next(b for b in btns3 if b.get_label() == manifest.ui_strings["ui.prep.export_log"])
                    self.assertTrue(export_btn.get_visible())
                    export_btn.emit("clicked")
                    log_path = data_dir / "prepare-failure.log"
                    self.assertTrue(log_path.is_file())
                    self.assertNotIn(redaction_marker, log_path.read_text(encoding="utf-8"))
                    close_btn3 = next(b for b in btns3 if b.get_label() == manifest.ui_strings["ui.prep.close"])
                    self.assertTrue(close_btn3.get_sensitive())
                    close_btn3.emit("clicked")
                    self.assertTrue(_pump_until(lambda: win._prep_dialog is None))
                    ran.append(True)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(ran, [True])

    def test_collapsible_sections_and_search_expand(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk  # noqa: E402
            from psylaunch_core import RuntimeSession, load_manifest  # noqa: E402
            from psylaunch_gtk.window import PsylaunchWindow  # noqa: E402
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            mock_dcote = Path(__file__).resolve().parents[3] / "tests" / "fixtures" / "mock-dcote"
            manifest = load_manifest(mock_dcote, platform="linux", environment="native")
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="io.psylaunch.test.collapsible")
            ran: list[bool] = []
            errors: list[BaseException] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark", is_demo=True, enable_pad_poll=False)
                try:
                    gyro_exp = win._section_expanders["controller:controller_gyro"]
                    pad_exp = win._section_expanders["controller:controller_gamepad_bindings"]
                    self.assertFalse(gyro_exp.get_expanded())
                    self.assertFalse(pad_exp.get_expanded())

                    tree = win.build_verified_ui_tree()
                    ctrl_tab = next(t for t in tree["tabs"] if t["id"] == "controller")
                    secs = {s["id"]: s for s in ctrl_tab["sections"]}
                    self.assertTrue(secs["controller_gyro"]["collapsible"])
                    self.assertTrue(secs["controller_gyro"]["defaultCollapsed"])
                    self.assertTrue(secs["controller_gamepad_bindings"]["collapsible"])
                    self.assertTrue(secs["controller_gamepad_bindings"]["defaultCollapsed"])

                    vis_orders = [c["tabOrder"] for s in ctrl_tab["sections"] for c in s["controls"] if c["visible"]]
                    self.assertEqual(vis_orders, list(range(len(vis_orders))))

                    self.assertFalse(gyro_exp.get_expanded())
                    self.assertFalse(pad_exp.get_expanded())

                    win._jump_to_hit("controller", "weapon_wheel", "controller_gamepad_bindings")
                    self.assertTrue(pad_exp.get_expanded())
                    ran.append(True)
                except BaseException as exc:  # pragma: no cover - surfaced below
                    errors.append(exc)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            if errors:
                raise errors[0]
            self.assertEqual(ran, [True])

    def test_choose_game_dialog_and_snapshot_manager_actions(self) -> None:
        import shutil
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.controls import ControlBinding
            from psylaunch_gtk.window import PsylaunchWindow
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        with tempfile.TemporaryDirectory() as td:
            base = Path(td)
            mdir = base / "game_manifest"
            shutil.copytree(DEMO_DIR, mdir)
            raw = json.loads((mdir / "launcher.json").read_text(encoding="utf-8"))
            raw["capabilities"]["installer"]["runtimes"] = [
                {"id": "native", "labelKey": "ui.nav.home"},
                {"id": "proton", "labelKey": "ui.nav.home"},
            ]
            raw["capabilities"]["snapshots"] = {
                "enabled": True,
                "maxSnapshots": 5,
                "includeLauncherSettings": True,
                "targets": [],
            }
            (mdir / "launcher.json").write_text(json.dumps(raw), encoding="utf-8")
            manifest = load_manifest(mdir, platform="linux", environment="native")
            data_dir = base / "data"
            game_dir = base / "gamedir"
            data_dir.mkdir()
            game_dir.mkdir()
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="io.psylaunch.test.choosegame_snaps")
            ran: list[bool] = []
            errors: list[BaseException] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark", is_demo=True, enable_pad_poll=False)
                try:
                    cg = win._open_choose_game_dialog(snapshot_demo=True)
                    self.assertIsNotNone(cg)
                    self.assertEqual(cg.get_title(), manifest.ui_strings["ui.home.choose_game"])
                    cg.close()

                    create_bind = ControlBinding(
                        id="_snap_create",
                        type="action_row",
                        title="Create",
                        subtitle="",
                        choices=(),
                        unit="",
                        button_label="Create",
                        placeholder="",
                        picker_mode="directory",
                        min_value=None,
                        max_value=None,
                        step=None,
                        builtin_action="create_snapshot",
                        action_id=None,
                        getter=lambda: None,
                        setter=lambda _v: None,
                        is_visible=lambda: True,
                        is_enabled=lambda: True,
                    )
                    win._on_control_action(create_bind)
                    snaps = session.list_snapshots()
                    self.assertEqual(len(snaps), 1)
                    self.assertIn(snaps[0].id, win._status_bar_label.get_label())

                    sdlg = win._open_snapshots_dialog()
                    self.assertEqual(sdlg.get_title(), manifest.ui_strings["ui.snapshots.title"])
                    sdlg.close()
                    ran.append(True)
                except BaseException as exc:  # pragma: no cover
                    errors.append(exc)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            if errors:
                raise errors[0]
            self.assertEqual(ran, [True])

    def test_rich_ordered_list_details_conflicts_and_zip_button(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Gdk, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.controls import ControlBinding, build_control_widget
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")
        import shutil

        def _collect_labels_and_buttons(root_w: Gtk.Widget) -> tuple[list[str], list[str]]:
            labels: list[str] = []
            buttons: list[str] = []
            stack = [root_w]
            while stack:
                w = stack.pop()
                if isinstance(w, Gtk.Button):
                    lbl = w.get_label()
                    if lbl:
                        buttons.append(lbl)
                elif isinstance(w, Gtk.Label):
                    labels.append(w.get_label())
                child = w.get_first_child()
                while child is not None:
                    stack.append(child)
                    child = child.get_next_sibling()
            return labels, buttons

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            manifest_dir = root / "manifest"
            shutil.copytree(DEMO_DIR, manifest_dir)
            m_doc = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            m_doc["capabilities"]["mods"] = {
                "enabled": True,
                "supportsLoadOrder": True,
                "modsDir": "mods",
                "allowZipImport": True,
                "suspendInMultiplayer": False,
            }
            (manifest_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            manifest = load_manifest(manifest_dir, platform="linux", environment="native")
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            session = RuntimeSession(manifest, data_dir, game_dir)
            items = [
                {"id": "a", "name": "Alpha", "enabled": True, "files": ["shared.pak"]},
                {"id": "b", "name": "Beta", "enabled": True, "files": ["shared.pak"]},
            ]
            binding = ControlBinding(
                id="mod_order",
                type="ordered_list",
                title="Mod Order",
                subtitle="",
                choices=(),
                unit="",
                button_label="",
                placeholder="",
                picker_mode="",
                min_value=None,
                max_value=None,
                step=None,
                builtin_action=None,
                action_id=None,
                getter=lambda: items,
                setter=lambda _v: None,
                is_visible=lambda: True,
                is_enabled=lambda: True,
                details_pane=True,
                show_conflicts=True,
                allow_zip_drop=True,
            )
            rc = build_control_widget(
                binding,
                session=session,
                parent_window=Gtk.Window(),
                on_changed=lambda: None,
                on_action=lambda _b: None,
                game_ready_fn=lambda: True,
            )
            rc.refresh()
            labels, buttons = _collect_labels_and_buttons(rc.widget)
            self.assertIn(manifest.ui_strings["ui.mods.details_title"], labels)
            self.assertIn(manifest.ui_strings["ui.mods.import_zip"], buttons)
            self.assertTrue(any("wins 1" in lbl for lbl in labels), labels)
            self.assertTrue(any("Overridden by a" in lbl for lbl in labels), labels)

    def test_corrupt_journal_blocks_gui_launch_until_repaired(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.window import PsylaunchWindow
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            game_dir = root / "game"
            (data_dir / "addons").mkdir(parents=True)
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"ok")
            jpath = data_dir / "addons" / "journal.json"
            jpath.write_text("{broken json", encoding="utf-8")
            manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="io.psylaunch.test.recovery_gate")
            ran: list[bool] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark", is_demo=False, enable_pad_poll=False)
                try:
                    win._is_headless = False
                    # Startup recovery fails on corrupt journal and blocks launch
                    self.assertFalse(win._ensure_pending_recovery_resolved())
                    self.assertTrue(bool(win._pending_recovery_error))
                    self.assertTrue(jpath.exists())
                    called: list[bool] = []
                    orig_assemble = session.assemble_launch_plan
                    session.assemble_launch_plan = lambda *a, **kw: called.append(True)  # type: ignore[method-assign]
                    try:
                        win._start_game()
                        self.assertEqual(called, [])
                        # Repair journal with phase="restored" and verify launch proceeds past recovery gate
                        jpath.write_text(
                            json.dumps(
                                {
                                    "id": "repaired",
                                    "version": "1.0",
                                    "phase": "restored",
                                    "fileCount": 0,
                                    "totalBytes": 0,
                                    "entries": [],
                                }
                            ),
                            encoding="utf-8",
                        )
                        from types import SimpleNamespace
                        win._spawn_launch_plan = lambda *a, **kw: called.append(True)  # type: ignore[method-assign]
                        session.assemble_launch_plan = lambda *a, **kw: SimpleNamespace(executable="/bin/true", preflight_warnings=[])  # type: ignore[method-assign]
                        win._start_game()
                        self.assertIsNone(win._pending_recovery_error)
                        self.assertFalse(jpath.exists())
                        self.assertEqual(called, [True])
                    finally:
                        session.assemble_launch_plan = orig_assemble  # type: ignore[method-assign]
                    ran.append(True)
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(ran, [True])

    def test_rich_ordered_list_mutation_keeps_raw_fields(self) -> None:
        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Gdk, Gtk
            from psylaunch_core import RuntimeSession, load_manifest
            from psylaunch_gtk.controls import ControlBinding, build_control_widget
        except Exception as exc:
            self.skipTest(f"GTK 4 not available: {exc}")
        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")
        import shutil

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            manifest_dir = root / "manifest"
            shutil.copytree(DEMO_DIR, manifest_dir)
            m_doc = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            m_doc["capabilities"]["mods"] = {
                "enabled": True,
                "supportsLoadOrder": True,
                "modsDir": "mods",
                "allowZipImport": True,
                "suspendInMultiplayer": False,
            }
            (manifest_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            manifest = load_manifest(manifest_dir, platform="linux", environment="native")
            data_dir = root / "data"
            game_dir = root / "game"
            mod_dir = game_dir / "mods" / "a"
            mod_dir.mkdir(parents=True)
            data_dir.mkdir()
            (mod_dir / "mod.json").write_text(
                json.dumps({"id": "a", "name": "Alpha", "version": "9.9.9", "author": "Discovered", "thumbnail": "thumb.png"}),
                encoding="utf-8",
            )
            (mod_dir / "thumb.png").write_bytes(b"\x89PNG\r\n\x1a\n")
            (mod_dir / "shared.pak").write_bytes(b"data")
            session = RuntimeSession(manifest, data_dir, game_dir)
            raw_items = [{"id": "a", "name": "Alpha", "enabled": True}]
            saved: list[Any] = []
            binding = ControlBinding(
                id="mod_order",
                type="ordered_list",
                title="Mod Order",
                subtitle="",
                choices=(),
                unit="",
                button_label="",
                placeholder="",
                picker_mode="",
                min_value=None,
                max_value=None,
                step=None,
                builtin_action=None,
                action_id=None,
                getter=lambda: raw_items,
                setter=lambda v: saved.append(v),
                is_visible=lambda: True,
                is_enabled=lambda: True,
                details_pane=True,
                show_conflicts=True,
                allow_zip_drop=False,
            )
            rc = build_control_widget(
                binding,
                session=session,
                parent_window=Gtk.Window(),
                on_changed=lambda: None,
                on_action=lambda _b: None,
                game_ready_fn=lambda: True,
            )
            rc.refresh()
            stack = [rc.widget]
            sw = None
            while stack:
                w = stack.pop()
                if isinstance(w, Gtk.Switch):
                    sw = w
                    break
                child = w.get_first_child()
                while child is not None:
                    stack.append(child)
                    child = child.get_next_sibling()
            self.assertIsNotNone(sw)
            sw.set_active(False)
            self.assertTrue(saved)
            mutated = saved[-1][0]
            self.assertFalse(mutated["enabled"])
            for ui_only in ("version", "author", "thumbnailPath", "files"):
                self.assertNotIn(ui_only, mutated)

    def test_wave3d2_pad_hotplug_modal_nav_multiplayer_and_port_check(self) -> None:
        import errno
        import socket
        import struct
        from types import SimpleNamespace

        try:
            import gi

            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gdk, Gtk
            from psylaunch_core import ControllerState, RuntimeSession, load_manifest
            from psylaunch_gtk.controls import LinuxPadPoller
            from psylaunch_gtk.window import PsylaunchWindow
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")

        # 1. LinuxPadPoller hotplug on tick 33 while Steam Deck virtual pad stays open + inode reopen
        next_fd = [100]
        closed_fds: list[int] = []
        opened_devs: list[str] = []
        devs: dict[str, dict] = {
            "/dev/input/js0": {"ino": 1, "name": "Steam Virtual Gamepad", "vid": 0x28DE, "events": []},
        }
        fd_to_path: dict[int, str] = {}

        def _open(path: str, _flags: int) -> int:
            if path not in devs:
                raise OSError(errno.ENOENT, "missing")
            fd = next_fd[0]
            next_fd[0] += 1
            fd_to_path[fd] = path
            opened_devs.append(path)
            return fd

        def _stat(path: str):
            if path not in devs:
                raise OSError(errno.ENOENT, "missing")
            return SimpleNamespace(st_dev=1, st_ino=devs[path]["ino"], st_rdev=2)

        def _meta(fd: int, _idx: int):
            info = devs[fd_to_path[fd]]
            return info["name"], info["vid"], [], []

        def _read(fd: int, _n: int) -> bytes:
            info = devs.get(fd_to_path[fd])
            if info is None or not info["events"]:
                raise BlockingIOError(errno.EAGAIN, "empty")
            return info["events"].pop(0)

        def _close(fd: int) -> None:
            closed_fds.append(fd)
            fd_to_path.pop(fd, None)

        poller = LinuxPadPoller(
            open_fn=_open,
            read_fn=_read,
            close_fn=_close,
            stat_fn=_stat,
            metadata_fn=_meta,
        )
        st1 = poller.poll()
        self.assertTrue(st1.connected)
        self.assertEqual(st1.style, "xbox")
        self.assertEqual(st1.device_name, "Steam Virtual Gamepad")
        fd0_first = next(iter(fd_to_path.keys()))

        # Hotplug external DualSense on js1 while js0 remains open
        devs["/dev/input/js1"] = {"ino": 2, "name": "DualSense Wireless Controller", "vid": 0x054C, "events": []}
        # Tick 2..32 do not rescan yet
        st_mid = None
        for _ in range(31):
            st_mid = poller.poll()
        assert st_mid is not None
        self.assertEqual(st_mid.style, "xbox")
        # Tick 33 rescans and selects DualSense over Steam virtual pad
        st33 = poller.poll()
        self.assertTrue(st33.connected)
        self.assertEqual(st33.style, "playstation")
        self.assertEqual(st33.device_name, "DualSense Wireless Controller")

        # Recycled inode on js0 triggers close + reopen on tick 66
        devs["/dev/input/js0"]["ino"] = 99
        devs["/dev/input/js0"]["events"].append(struct.pack("<IhBB", 0, 1, 0x01, 0))
        for _ in range(32):
            poller.poll()
        st66 = poller.poll()
        self.assertIn(fd0_first, closed_fds)
        self.assertGreaterEqual(opened_devs.count("/dev/input/js0"), 2)
        self.assertEqual(st66.style, "playstation")
        poller.close()

        if not Gtk.init_check() or Gdk.Display.get_default() is None:
            self.skipTest("GTK 4 display not available")

        # 2. Combined multiplayer tab, hosting_lan_ip, modal gamepad nav, and checkHostPort guard
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            m_dir = root / "manifest"
            data_dir = root / "data"
            game_dir = root / "game"
            for d in (m_dir, data_dir, game_dir):
                d.mkdir()
            for fname in ("launcher.json", "strings.json", "hosting-options.json"):
                (m_dir / fname).write_text((DEMO_DIR / fname).read_text(encoding="utf-8"), encoding="utf-8")
            (game_dir / "skyline_data.pak").write_bytes(b"")
            m_doc = json.loads((m_dir / "launcher.json").read_text(encoding="utf-8"))
            m_doc["capabilities"]["multiplayer"] = {
                "enabled": True,
                "uiMode": "combined",
                "psynetGameId": "demo",
                "protocolVersion": 1,
                "checkHostPort": True,
            }
            for tab in m_doc["tabs"]:
                if tab.get("kind") == "hosting":
                    tab["kind"] = "multiplayer"
            (m_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            h_doc = json.loads((m_dir / "hosting-options.json").read_text(encoding="utf-8"))
            h_doc.setdefault("sessionFields", {})["showLanAddress"] = True
            (m_dir / "hosting-options.json").write_text(json.dumps(h_doc), encoding="utf-8")

            manifest = load_manifest(m_dir, platform="linux", environment="native", std_catalog_path=STD_PATH)
            session = RuntimeSession(manifest, data_dir, game_dir)
            app = Adw.Application(application_id="dev.psylaunch.Wave3D2Test")
            ran: list[bool] = []

            def _on_activate(_app) -> None:
                win = PsylaunchWindow(app, session, None, "dark")
                ran.append(True)
                try:
                    mp_tab = next(t for t in manifest.tabs if t.kind == "multiplayer")
                    win.show_page(mp_tab.id)
                    self.assertIsNotNone(win._multiplayer_stack)
                    assert win._multiplayer_stack is not None
                    self.assertEqual(win._multiplayer_stack.get_visible_child_name(), "join")
                    win._multiplayer_view_btns["host"].set_active(True)
                    self.assertEqual(win._multiplayer_stack.get_visible_child_name(), "host")
                    self.assertIn("hosting_lan_ip", win._hosting_controls)
                    win._multiplayer_view_btns["join"].set_active(True)
                    self.assertEqual(win._multiplayer_stack.get_visible_child_name(), "join")
                    win.show_page("home")
                    win.show_hosting_page()
                    self.assertEqual(win.stack.get_visible_child_name(), mp_tab.id)
                    self.assertEqual(win._multiplayer_stack.get_visible_child_name(), "host")

                    # Modal gamepad nav blocks page_prev/page_next/launch and back closes modal
                    modal = Gtk.Window(transient_for=win, modal=True)
                    modal.present()
                    cur_page = win.stack.get_visible_child_name()
                    win.handle_controller_action("page_next")
                    self.assertEqual(win.stack.get_visible_child_name(), cur_page)
                    win.handle_controller_action("page_prev")
                    self.assertEqual(win.stack.get_visible_child_name(), cur_page)
                    win.handle_controller_action("launch")
                    self.assertEqual(win._launch_state, "idle")
                    win.handle_controller_action("back")
                    self.assertFalse(modal.get_visible())

                    # checkHostPort blocks multiplayer_host when port is bound
                    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as busy_sock:
                        busy_sock.bind(("127.0.0.1", 0))
                        busy_port = int(busy_sock.getsockname()[1])
                        session.set_hosting_port(busy_port)
                        win._start_game(launch_mode="multiplayer_host")
                        self.assertEqual(win._launch_state, "idle")
                        assert win._status_bar_label is not None
                        self.assertIn(str(busy_port), win._status_bar_label.get_label())
                finally:
                    win.close()
                    app.quit()

            app.connect("activate", _on_activate)
            app.run([])
            self.assertEqual(ran, [True])


if __name__ == "__main__":
    unittest.main()
