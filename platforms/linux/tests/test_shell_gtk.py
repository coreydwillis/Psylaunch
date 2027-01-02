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


if __name__ == "__main__":
    unittest.main()
