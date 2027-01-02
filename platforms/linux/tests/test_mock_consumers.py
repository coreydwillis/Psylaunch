"""Comprehensive offline + headless GTK tests for clean-room mock consumer fixtures."""
from __future__ import annotations

import json
import os
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent.parent
LINUX_DIR = ROOT / "platforms" / "linux"
TOOLS_DIR = ROOT / "tools"
if str(LINUX_DIR) not in sys.path:
    sys.path.insert(0, str(LINUX_DIR))
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import lint_manifest  # noqa: E402
from psylaunch_core import (  # noqa: E402
    GameAdapterRunner,
    IniDriver,
    MonitorInfo,
    RuntimeSession,
    build_ui_tree,
    load_manifest,
)
from psylaunch_core.manifest import DEFAULT_STD_PATH  # noqa: E402
from psylaunch_core.ui_tree import synthesize_hosting_sections  # noqa: E402

MOCK_BT = ROOT / "tests" / "fixtures" / "mock-brain-tumbler"
MOCK_DCOTE = ROOT / "tests" / "fixtures" / "mock-dcote"
SIBLING_BT_HOSTING = Path(
    os.environ.get(
        "BT_HOSTING_OPTIONS_PATH",
        str(ROOT.parent / "brain-tumbler" / "brain-tumbler" / "brain_tumbler" / "core" / "hosting-options.json"),
    )
)


def _hosting_control_map(session: RuntimeSession) -> dict[str, dict]:
    out: dict[str, dict] = {}
    for sec in synthesize_hosting_sections(session):
        for ctrl in sec["controls"]:
            out[ctrl["id"]] = ctrl
    return out


class MockConsumerContractTests(unittest.TestCase):
    def test_lint_and_platform_docs_for_both_mocks(self) -> None:
        for fixture in (MOCK_BT, MOCK_DCOTE):
            with self.subTest(fixture=fixture.name):
                errors, diffs, name = lint_manifest.lint_game_dir(fixture)
                self.assertEqual(errors, [], f"{fixture.name} lint errors: {errors}")
                rendered = lint_manifest.render_platform_docs(name, diffs)
                committed = (fixture / "PLATFORMS.md").read_text(encoding="utf-8")
                self.assertEqual(rendered, committed)
                self.assertNotIn("\u2014", rendered)

    def test_mock_brain_tumbler_drivers_and_hosting(self) -> None:
        manifest = load_manifest(MOCK_BT, platform="linux", environment="native", std_catalog_path=DEFAULT_STD_PATH)
        self.assertEqual(len(manifest.tabs), 10)
        self.assertIsNotNone(manifest.hosting)
        assert manifest.hosting is not None
        self.assertEqual(len(manifest.hosting.modes), 15)
        self.assertEqual(len(manifest.hosting.worlds), 48)
        self.assertEqual(len(manifest.hosting.rules), 73)
        self.assertFalse(manifest.hosting.session_fields.show_save_slot)
        self.assertEqual(manifest.hosting.session_fields.default_port, 27777)

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "mock_bt.pak").write_bytes(b"mock")
            runner = GameAdapterRunner(
                manifest.adapter["command"],
                manifest_dir=MOCK_BT,
                platform="linux",
                environment="native",
                timeout_ms=10000,
            )
            session = RuntimeSession(manifest, data_dir, game_dir, adapter_runner=runner)

            # scaled_float INI driver
            session.set_value("master_volume", 75)
            audio_ini = (game_dir / "AudioSettings.ini").read_text(encoding="utf-8")
            self.assertIn("MasterVolume=0.75", audio_ini.replace(" ", ""))
            session.reload_all_stores()
            self.assertEqual(session.get_value("master_volume"), 75)

            # custom display mode kept without unavailable suffix
            session.enable_system_dynamic_choices([MonitorInfo(width=1920, height=1080, scale_factor=1.0, is_primary=True)])
            session.set_value("resolution", "custom")
            choices = session.resolve_choices(manifest.controls_by_id["resolution"])
            custom_opts = [c for c in choices if c.value == "custom"]
            self.assertEqual(len(custom_opts), 1)
            self.assertNotIn("unavailable", custom_opts[0].label.lower())

            # adapter_managed read_settings + run_action refreshSettings: true
            items = session.get_value("cut_content_items")
            self.assertIsInstance(items, list)
            self.assertEqual(len(items), 2)
            res = runner.invoke(
                "run_action",
                game_dir=str(game_dir),
                data_dir=str(data_dir),
                settings={},
                payload={"actionId": "refresh_cut_content"},
            )
            self.assertTrue(res.ok)
            self.assertTrue(res.result and res.result.get("refreshSettings"))
            session.reload_all_stores()
            self.assertEqual(len(session.get_value("cut_content_items")), 3)

            # restore_tab_defaults covers check_updates_on_start and rebind_table
            session.set_value("check_updates_on_start", False)
            session.restore_tab_defaults("launcher")
            self.assertTrue(session.get_value("check_updates_on_start"))

            session.set_value("rebind_table", {"jump": {"keyboard": "K"}})
            session.restore_tab_defaults("controls")
            restored_rebind = session.get_value("rebind_table")
            self.assertIsInstance(restored_rebind, dict)
            self.assertEqual(restored_rebind.get("jump", {}).get("keyboard"), "Space")

            # hosting sessionFields, room_code hidden on local, worldVisibleWhen, useModeTitle, modeDefaults
            session.set_hosting_mode("coop")
            hc = _hosting_control_map(session)
            self.assertNotIn("hosting_save_slot", hc)
            self.assertTrue(hc["hosting_room_code"]["visible"])
            self.assertFalse(hc["hosting_world"]["visible"])
            session.set_hosting_rule("coop_save_slot", "none")
            hc = _hosting_control_map(session)
            self.assertTrue(hc["hosting_world"]["visible"])

            session.set_hosting_visibility("local")
            hc = _hosting_control_map(session)
            self.assertFalse(hc["hosting_room_code"]["visible"])
            session.set_hosting_visibility("friends")

            # useModeTitle on this_mode group
            secs = synthesize_hosting_sections(session)
            this_mode_sec = next(s for s in secs if s["id"] == "this_mode")
            coop_mode = next(m for m in manifest.hosting.modes if m.id == "coop")
            self.assertEqual(this_mode_sec["title"], coop_mode.name)

            # modeDefaults update untouched rules on mode change, preserve values differing from old mode default
            self.assertTrue(session.get_hosting_rule("enemies_attack"))
            self.assertTrue(session.get_hosting_rule("attack_passive_animals"))
            self.assertFalse(session.get_hosting_rule("peaceful_aggressive_animals"))
            session.set_hosting_rule("attack_passive_animals", False)
            session.set_hosting_mode("freeroam")
            self.assertFalse(session.get_hosting_rule("enemies_attack"))
            self.assertTrue(session.get_hosting_rule("peaceful_aggressive_animals"))
            self.assertFalse(session.get_hosting_rule("attack_passive_animals"))
            # Explicit override in freeroam (enemies_attack=True != freeroam default False) is preserved on switch back to coop
            session.set_hosting_rule("enemies_attack", True)
            session.set_hosting_mode("coop")
            self.assertTrue(session.get_hosting_rule("enemies_attack"))
            self.assertFalse(session.get_hosting_rule("peaceful_aggressive_animals"))
            self.assertTrue(session.get_hosting_rule("attack_passive_animals"))

    def test_mock_dcote_bind_by_platform_ini_and_hosting(self) -> None:
        m_linux = load_manifest(MOCK_DCOTE, platform="linux", environment="native", std_catalog_path=DEFAULT_STD_PATH)
        m_win = load_manifest(MOCK_DCOTE, platform="windows", environment="native", std_catalog_path=DEFAULT_STD_PATH)
        self.assertEqual(len(m_linux.tabs), 12)
        self.assertEqual(len(m_win.tabs), 14)
        self.assertEqual(m_linux.controls_by_id["window_mode"].bind["file"], "Enhancements.cfg")
        self.assertEqual(m_linux.controls_by_id["window_mode"].bind["base"], "data_dir")
        self.assertEqual(m_linux.controls_by_id["window_mode"].bind["section"], "")
        self.assertTrue(m_linux.controls_by_id["film_grain"].bind["invert"])
        self.assertEqual(m_win.controls_by_id["window_mode"].bind["file"], "CoCHD.ini")
        self.assertFalse(m_win.controls_by_id["film_grain"].bind.get("invert", False))

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "mock_dcote.pak").write_bytes(b"mock")
            # Pre-seed INI with a section so preamble insert before [Section] is verified
            cfg_path = data_dir / "Enhancements.cfg"
            cfg_path.write_text("[Other]\nExisting=1\n", encoding="utf-8")

            runner = GameAdapterRunner(
                m_linux.adapter["command"],
                manifest_dir=MOCK_DCOTE,
                platform="linux",
                environment="native",
                timeout_ms=10000,
            )
            session = RuntimeSession(m_linux, data_dir, game_dir, adapter_runner=runner)

            # invert: true + sectionless "" + base: "data_dir"
            session.set_value("film_grain", True)
            raw_cfg = cfg_path.read_text(encoding="utf-8")
            self.assertLess(raw_cfg.index("NoFilmGrain"), raw_cfg.index("[Other]"))
            self.assertIn("NoFilmGrain=0", raw_cfg.replace(" ", ""))
            self.assertTrue(session.get_value("film_grain"))

            drv = IniDriver(cfg_path)
            self.assertEqual(drv.get_typed("", "NoFilmGrain", "bool_01", invert=True), True)

            # info_row + ordered_list metadata populated via read_settings
            self.assertEqual(session.get_value("controller_status"), "Ready (Synthetic XInput)")
            mods = session.get_value("mods_list")
            self.assertEqual(len(mods), 2)
            self.assertEqual(mods[0].get("subtitle"), "v1.2 by ModderA")
            self.assertEqual(mods[1].get("warning"), "Needs compatibility patch")

            # on_setting_changed refreshSettings: true (reshade_preset on windows manifest)
            m_win_session = RuntimeSession(m_win, data_dir, game_dir, adapter_runner=runner)
            m_win_session.set_value("controller_status", "stale")
            m_win_session.set_value("reshade_preset", "crisp")
            self.assertEqual(m_win_session.get_value("controller_status"), "Ready (Synthetic XInput)")

            # hosting port default
            self.assertEqual(session.get_hosting_port(), 39741)
            self.assertFalse(m_linux.hosting.session_fields.show_save_slot)

    def test_sibling_brain_tumbler_hosting_coverage(self) -> None:
        if not SIBLING_BT_HOSTING.is_file():
            self.skipTest("Sibling brain-tumbler repo not present")
        src = json.loads(SIBLING_BT_HOSTING.read_text(encoding="utf-8"))
        mock = json.loads((MOCK_BT / "hosting-options.json").read_text(encoding="utf-8"))
        self.assertEqual({m["id"] for m in src["modes"]}, {m["id"] for m in mock["modes"]})
        self.assertEqual({w["id"] for w in src["worlds"]}, {w["id"] for w in mock["worlds"]})
        self.assertEqual({r["key"] for r in src["rules"]}, {r["key"] for r in mock["rules"]})

    def test_gtk_simple_mode_and_new_controls(self) -> None:
        try:
            import gi  # type: ignore[import-not-found]
            gi.require_version("Gtk", "4.0")
            gi.require_version("Adw", "1")
            from gi.repository import Adw, Gtk  # noqa: F401
        except (ImportError, ValueError):
            self.skipTest("GTK 4 bindings not available")
        if not Gtk.init_check():
            self.skipTest("GTK 4 display not available")

        from psylaunch_gtk.window import PsylaunchWindow

        os.environ.setdefault("GSK_RENDERER", "cairo")
        os.environ.setdefault("GDK_BACKEND", "x11")
        manifest = load_manifest(MOCK_DCOTE, platform="linux", environment="native", std_catalog_path=DEFAULT_STD_PATH)
        errors: list[BaseException] = []

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "mock_dcote.pak").write_bytes(b"mock")
            runner = GameAdapterRunner(
                manifest.adapter["command"],
                manifest_dir=MOCK_DCOTE,
                platform="linux",
                environment="native",
                timeout_ms=10000,
            )
            session = RuntimeSession(manifest, data_dir, game_dir, adapter_runner=runner)

            app = Adw.Application(application_id="io.github.coreydwillis.PsylaunchMockTest")

            def _on_activate(_app: Adw.Application) -> None:
                try:
                    win = PsylaunchWindow(app, session, runner, "dark")
                    win.present()
                    tree = win.build_verified_ui_tree()
                    self.assertIn("graphics", [t["id"] for t in tree["tabs"]])
                    # Navigate to hidden-when-simple tab, then enable simple_mode
                    win.show_page("graphics")
                    self.assertEqual(win.stack.get_visible_child_name(), "graphics")
                    session.set_simple_mode(True)
                    win._refresh_all()
                    # Active hidden tab must redirect away from graphics
                    self.assertNotEqual(win.stack.get_visible_child_name(), "graphics")
                    # Hidden tabs must be hidden in nav rows
                    self.assertFalse(win._nav_rows["graphics"].get_visible())
                    self.assertFalse(win._nav_rows["cheats"].get_visible())
                    self.assertFalse(win._nav_rows["mods"].get_visible())
                    # Search must exclude hidden tab controls
                    win.search_entry.set_text("Invulnerable")
                    win._on_search_changed(win.search_entry)
                    first_row = win.search_results_list.get_first_child()
                    self.assertIsNotNone(first_row)
                    self.assertFalse(first_row.get_sensitive())
                    # Controller diagram widget updates when prompt_icons changes and supports Nintendo
                    from psylaunch_core import ControllerState

                    self.assertEqual(manifest.supported_controller_types, ("xbox", "playstation", "nintendo"))
                    session.set_value("prompt_icons", "playstation")
                    win._refresh_all()
                    session.set_value("prompt_icons", "nintendo")
                    win._refresh_all()
                    win.inject_controller_state(
                        ControllerState(connected=True, buttons=frozenset(), style="nintendo", device_name="Switch Pro"),
                        now_ms=100,
                        is_focused=True,
                    )
                    self.assertIn(manifest.ui_strings["ui.controller.detected_nintendo"], win._controller_hints_label.get_label())
                    cdiag = manifest.controls_by_id["controller_diagram"]
                    self.assertEqual(session.resolve_diagram_layout(cdiag), "nintendo")
                    session.set_value("rebind_table", {"reload": {"keyboard": "R", "gamepad": "GamepadL2"}})
                    win._refresh_all()
                    self.assertIn("Reload", session.resolve_diagram_callouts(cdiag).get("L2", ""))
                    # Confirm info_row, subtitle_preview, and exact visible tabOrder sequences
                    tabs_by_id = {t["id"]: t for t in tree["tabs"]}
                    ctrl_types = {c["type"] for s in tabs_by_id["accessibility"]["sections"] for c in s["controls"]}
                    self.assertIn("subtitle_preview", ctrl_types)
                    pad_types = {c["type"] for s in tabs_by_id["controller"]["sections"] for c in s["controls"]}
                    self.assertIn("info_row", pad_types)
                    controller_orders = [
                        c["tabOrder"]
                        for s in tabs_by_id["controller"]["sections"]
                        for c in s["controls"]
                        if c["visible"]
                    ]
                    self.assertEqual(controller_orders, list(range(12)))
                    mods_orders = [
                        c["tabOrder"]
                        for s in tabs_by_id["mods"]["sections"]
                        for c in s["controls"]
                        if c["visible"]
                    ]
                    self.assertEqual(mods_orders, [0, 1])
                    win.close()
                except BaseException as exc:  # pragma: no cover - surfaced below
                    errors.append(exc)
                finally:
                    app.quit()

            app.connect("activate", _on_activate)
            app.run(None)

        if errors:
            raise errors[0]

    def test_linter_validates_discovery_snapshots_and_registry(self) -> None:
        import shutil

        with tempfile.TemporaryDirectory() as td:
            mdir = Path(td) / "game"
            shutil.copytree(Path(__file__).resolve().parents[3] / "demo-game", mdir)
            mpath = mdir / "launcher.json"
            spath = mdir / "strings.json"
            strings_doc = json.loads(spath.read_text(encoding="utf-8"))
            strings_doc["strings"]["runtime.native"] = "Native"
            strings_doc["strings"]["runtime.proton"] = "Proton"
            strings_doc["strings"]["snapshots.saves"] = "Saved Games"
            strings_doc["strings"]["test.control"] = "Test Control"
            spath.write_text(json.dumps(strings_doc), encoding="utf-8")

            base = json.loads(mpath.read_text(encoding="utf-8"))

            # Valid #79 additions pass
            base["capabilities"]["installer"]["scanRemovableMedia"] = True
            base["capabilities"]["installer"]["requiredBytes"] = 1024
            base["capabilities"]["installer"]["runtimes"] = [
                {"id": "native", "labelKey": "runtime.native"},
                {"id": "proton", "labelKey": "runtime.proton", "platforms": ["linux"], "platformReason": "Proton is Linux-only"},
            ]
            base["capabilities"]["installer"]["locators"] = [
                {
                    "source": "native",
                    "paths": ["$REMOVABLE/Demo"],
                    "maxDepth": 2,
                    "skipDirs": ["node_modules"],
                    "allowRemovable": True,
                },
                {
                    "source": "native",
                    "registry": [
                        {"hive": "HKLM", "key": "SOFTWARE\\Example", "value": "Dir", "kind": "path", "view": "registry32"},
                    ],
                },
            ]
            base["capabilities"]["snapshots"] = {
                "enabled": True,
                "maxSnapshots": 5,
                "includeLauncherSettings": True,
                "targets": [
                    {"id": "saves", "labelKey": "snapshots.saves", "base": "saved_games", "path": "DemoSaves", "optional": True},
                ],
            }
            mpath.write_text(json.dumps(base), encoding="utf-8")
            errs, _diffs, _name = lint_manifest.lint_game_dir(mdir)
            self.assertEqual(errs, [])

            # Invalid: secret bound to driver: registry, bad ini.base, missing platformReason, unsafe snapshot path
            bad = json.loads(json.dumps(base))
            bad["capabilities"]["installer"]["runtimes"][1].pop("platformReason", None)
            bad["capabilities"]["snapshots"]["targets"][0]["path"] = "../escape"
            bad["tabs"][0]["sections"][0]["controls"].append({
                "id": "bad_secret_reg",
                "type": "secret",
                "titleKey": "test.control",
                "bind": {"driver": "registry", "hive": "HKCU", "key": "Software\\Demo", "value": "Token", "valueType": "string"},
            })
            bad["tabs"][0]["sections"][0]["controls"].append({
                "id": "bad_ini_base",
                "type": "text",
                "titleKey": "test.control",
                "default": "",
                "bind": {"driver": "ini", "base": "invalid_base", "file": "cfg.ini", "section": "A", "key": "B", "format": "string"},
            })
            mpath.write_text(json.dumps(bad), encoding="utf-8")
            errs_bad, _diffs, _name = lint_manifest.lint_game_dir(mdir)
            joined = "\n".join(errs_bad)
            self.assertIn("platformReason", joined)
            self.assertIn("registry", joined)
            self.assertIn("base", joined)
            self.assertIn("..", joined)


if __name__ == "__main__":
    unittest.main()
