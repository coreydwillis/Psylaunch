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


if __name__ == "__main__":
    unittest.main()
