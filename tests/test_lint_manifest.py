"""Unit tests for Gate 1 offline manifest linter (tools/lint_manifest.py)."""
from __future__ import annotations

import copy
import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import lint_manifest  # noqa: E402

DEMO_DIR = ROOT / "demo-game"


def _copy_demo(tmp: Path) -> Path:
    dest = tmp / "game"
    dest.mkdir()
    for name in ("launcher.json", "strings.json", "strings.de.json", "strings.ja.json", "hosting-options.json", "psylaunch.lock.json"):
        (dest / name).write_text((DEMO_DIR / name).read_text(encoding="utf-8"), encoding="utf-8")
    return dest


class LintManifestTests(unittest.TestCase):
    def test_demo_game_passes(self) -> None:
        errors, diffs, name = lint_manifest.lint_game_dir(DEMO_DIR)
        self.assertEqual(errors, [])
        self.assertEqual(name, "Skyline Sample")
        self.assertGreaterEqual(len(diffs), 4)

    def test_platform_docs_generation_matches_committed_file(self) -> None:
        errors, diffs, name = lint_manifest.lint_game_dir(DEMO_DIR)
        self.assertEqual(errors, [])
        rendered = lint_manifest.render_platform_docs(name, diffs)
        committed = (DEMO_DIR / "PLATFORMS.md").read_text(encoding="utf-8")
        self.assertEqual(rendered, committed)
        self.assertNotIn("\u2014", rendered)

    def test_missing_string_key_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            s = json.loads((game / "strings.json").read_text(encoding="utf-8"))
            del s["strings"]["control.profile_name.title"]
            (game / "strings.json").write_text(json.dumps(s), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("control.profile_name.title" in e for e in errors), errors)

    def test_inline_raw_string_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["tabs"][0]["title"] = "Inline Hardcoded Title"
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("inline copy field 'title'" in e for e in errors), errors)

    def test_out_of_bounds_slider_default_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][0]["sections"][0]["controls"]:
                if ctrl["id"] == "frame_rate_cap":
                    ctrl["default"] = 500
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("outside [30, 180]" in e for e in errors), errors)

    def test_unknown_std_control_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["tabs"][0]["sections"][0]["controls"].append({"id": "bad", "use": "std.display.does_not_exist"})
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("unknown std.* control" in e for e in errors), errors)

    def test_overriding_std_type_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][0]["sections"][0]["controls"]:
                if ctrl["id"] == "vsync":
                    ctrl["type"] = "slider"
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("cannot override type" in e for e in errors), errors)

    def test_missing_platform_reason_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][0]["sections"][0]["controls"]:
                if ctrl["id"] == "gamescope_mode":
                    del ctrl["platformReason"]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("platformReason" in e for e in errors), errors)

    def test_broken_enabled_when_ref_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["tabs"][1]["sections"][0]["controls"][1]["enabledWhen"] = {"setting": "ghost_setting", "equals": True}
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("unknown setting 'ghost_setting'" in e for e in errors), errors)

    def test_secret_bound_to_ini_or_persistent_json_fails(self) -> None:
        for bad_bind in (
            {"driver": "ini", "file": "game.ini", "section": "Auth", "key": "Token"},
            {"driver": "launcher_json", "key": "session.token"},
        ):
            with self.subTest(bind=bad_bind), tempfile.TemporaryDirectory() as td:
                game = _copy_demo(Path(td))
                m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
                for ctrl in m["tabs"][1]["sections"][0]["controls"]:
                    if ctrl["id"] == "access_token":
                        ctrl["bind"] = copy.deepcopy(bad_bind)
                (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
                errors, _, _ = lint_manifest.lint_game_dir(game)
                self.assertTrue(any("secret control cannot bind" in e for e in errors), errors)

    def test_broken_migration_chain_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["settingsSchema"]["version"] = 3
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("ends at v2, expected v3" in e for e in errors), errors)

    def test_bad_lockfile_sha256_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            lock = json.loads((game / "psylaunch.lock.json").read_text(encoding="utf-8"))
            lock["sha256"] = "not-a-sha256"
            (game / "psylaunch.lock.json").write_text(json.dumps(lock), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("sha256" in e for e in errors), errors)

    def test_secret_bound_to_launch_plan_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][1]["sections"][0]["controls"]:
                if ctrl["id"] == "access_token":
                    ctrl["bind"] = {"driver": "launch_plan", "envVar": "SECRET_TOKEN"}
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("launch_plan" in e for e in errors), errors)

    def test_path_traversal_file_refs_fail(self) -> None:
        for field, bad_path in (
            ("stringsFile", "../outside.json"),
            ("stringsFile", "/etc/passwd"),
            ("hostingOptionsFile", "../hosting.json"),
        ):
            with self.subTest(field=field, bad_path=bad_path), tempfile.TemporaryDirectory() as td:
                game = _copy_demo(Path(td))
                m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
                m[field] = bad_path
                (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
                errors, _, _ = lint_manifest.lint_game_dir(game)
                self.assertTrue(any("safe relative path" in e for e in errors), errors)

    def test_invalid_json_reports_lint_error(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            (game / "launcher.json").write_text("{broken json", encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("failed to load JSON" in e for e in errors), errors)

    def test_choice_without_choices_or_dynamic_source_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["tabs"][0]["sections"][0]["controls"].append(
                {
                    "id": "empty_choice",
                    "type": "choice",
                    "titleKey": "control.profile_name.title",
                    "bind": {"driver": "launcher_json", "key": "display.emptyChoice"},
                }
            )
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("requires non-empty choices or a dynamicSource" in e for e in errors), errors)

    def test_invalid_default_types_fail(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][0]["sections"][0]["controls"]:
                if ctrl["id"] == "vsync":
                    ctrl["default"] = {"bad": True}
            for ctrl in m["tabs"][1]["sections"][0]["controls"]:
                if ctrl["id"] == "subtitle_color":
                    ctrl["default"] = "not-a-color"
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("toggle default must be a boolean" in e for e in errors), errors)
            self.assertTrue(any("color default must be a #RRGGBB" in e for e in errors), errors)

    def test_missing_v1_migration_path_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["settingsSchema"] = {
                "version": 3,
                "storeFile": "settings.json",
                "migrations": [
                    {
                        "fromVersion": 2,
                        "toVersion": 3,
                        "operations": [{"op": "setDefault", "key": "a.b", "value": 1}],
                    }
                ],
            }
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("starting at version 1" in e for e in errors), errors)

    def test_hosting_rule_default_not_in_choices_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            h = json.loads((game / "hosting-options.json").read_text(encoding="utf-8"))
            for rule in h["rules"]:
                if rule["key"] == "round_seconds":
                    rule["default"] = 120
            (game / "hosting-options.json").write_text(json.dumps(h), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("not in choices" in e for e in errors), errors)

    def test_hosting_rule_invalid_mode_defaults_values_fail(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            h = json.loads((game / "hosting-options.json").read_text(encoding="utf-8"))
            mode_id = h["modes"][0]["id"]
            h["rules"].append(
                {
                    "key": "bad_choice_rule",
                    "labelKey": h["rules"][0]["labelKey"],
                    "type": "choice",
                    "default": "a",
                    "choices": [
                        {"value": "a", "labelKey": h["rules"][0]["labelKey"]},
                        {"value": "b", "labelKey": h["rules"][0]["labelKey"]},
                    ],
                    "modeDefaults": {mode_id: "not-a-choice"},
                }
            )
            h["rules"].append(
                {
                    "key": "bad_num_rule",
                    "labelKey": h["rules"][0]["labelKey"],
                    "type": "number",
                    "min": 1,
                    "max": 10,
                    "default": 5,
                    "modeDefaults": {mode_id: 99},
                }
            )
            h["rules"].append(
                {
                    "key": "bad_toggle_rule",
                    "labelKey": h["rules"][0]["labelKey"],
                    "type": "toggle",
                    "default": True,
                    "modeDefaults": {mode_id: "yes"},
                }
            )
            (game / "hosting-options.json").write_text(json.dumps(h), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("bad_choice_rule" in e or ("modeDefaults" in e and "not in choices" in e) for e in errors), errors)
            self.assertTrue(any("modeDefaults" in e and "outside [1, 10]" in e for e in errors), errors)
            self.assertTrue(any("modeDefaults" in e and "toggle default must be a boolean" in e for e in errors), errors)

    def test_valid_locators_and_problem_report_log_files_pass(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["installer"]["gogGameIds"] = ["1207658930"]
            m["capabilities"]["installer"]["installDirNames"] = ["SkylineSample"]
            m["capabilities"]["installer"]["locators"] = [
                {"source": "gog", "platforms": ["windows"], "paths": ["$DRIVE_C/GOG Games/SkylineSample"]},
                {"source": "heroic", "platforms": ["linux", "macos"], "paths": ["$GAMES/Heroic/SkylineSample"]},
            ]
            m["capabilities"]["problemReport"]["logFiles"] = ["launcher.log", "logs/graphics.log"]
            m["capabilities"]["problemReport"]["maxLogLines"] = 500
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertEqual(errors, [])

    def test_traversal_in_locators_and_log_files_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["installer"]["installDirNames"] = ["../escape"]
            m["capabilities"]["installer"]["locators"] = [
                {"source": "native", "paths": ["~/Games/../secret"]}
            ]
            m["capabilities"]["problemReport"]["logFiles"] = ["../etc/passwd"]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("installDirNames" in e for e in errors), errors)
            self.assertTrue(any("locators[0].paths[0]" in e for e in errors), errors)
            self.assertTrue(any("problemReport.logFiles[0]" in e for e in errors), errors)

    def test_undeclared_launch_mode_row_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["home"]["rows"].append(
                {
                    "id": "bad_launch",
                    "kind": "action",
                    "titleKey": "ui.home.menu.play",
                    "action": {"kind": "launch_mode", "target": "undeclared_mode"},
                }
            )
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("undeclared mode" in e for e in errors), errors)

    def test_open_link_requires_https_product_link(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["product"]["links"]["insecure"] = "http://example.com"
            m["tabs"][0]["sections"][0]["controls"].append(
                {
                    "id": "bad_link_missing",
                    "type": "action_row",
                    "titleKey": "control.verify_files.title",
                    "builtinAction": "open_link",
                    "linkKey": "missing_key",
                }
            )
            m["tabs"][0]["sections"][0]["controls"].append(
                {
                    "id": "bad_link_http",
                    "type": "action_row",
                    "titleKey": "control.verify_files.title",
                    "builtinAction": "open_link",
                    "linkKey": "insecure",
                }
            )
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("missing_key" in e and "https://" in e for e in errors), errors)
            self.assertTrue(any("insecure" in e and "https://" in e for e in errors), errors)

    def test_subtitle_preview_validates_string_keys_and_control_refs(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["tabs"][1]["sections"][0]["controls"].append(
                {
                    "id": "bad_preview",
                    "type": "subtitle_preview",
                    "titleKey": "control.profile_name.title",
                    "subtitlePreview": {
                        "speakerKey": "missing.speaker",
                        "sampleKey": "missing.sample",
                        "enabledControlId": "ghost_subtitles",
                    },
                }
            )
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("missing.speaker" in e for e in errors), errors)
            self.assertTrue(any("missing.sample" in e for e in errors), errors)
            self.assertTrue(any("ghost_subtitles" in e for e in errors), errors)

    def test_hosting_mode_defaults_and_world_visible_when_validation(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            h = json.loads((game / "hosting-options.json").read_text(encoding="utf-8"))
            h["modes"][0]["worldVisibleWhen"] = {"rule": "ghost_rule", "equals": True}
            h["rules"][0]["modeDefaults"] = {"ghost_mode": False}
            (game / "hosting-options.json").write_text(json.dumps(h), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("ghost_rule" in e for e in errors), errors)
            self.assertTrue(any("ghost_mode" in e for e in errors), errors)

    def test_bind_by_platform_rejects_secret_persistent_binding(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for ctrl in m["tabs"][1]["sections"][0]["controls"]:
                if ctrl["id"] == "access_token":
                    del ctrl["bind"]
                    ctrl["bindByPlatform"] = {
                        "windows": {"driver": "ini", "file": "game.ini", "section": "Auth", "key": "Token"},
                        "linux": {"driver": "adapter", "settingKey": "session.accessToken", "storage": "memory"},
                    }
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("bindByPlatform.windows" in e and "secret control cannot bind" in e for e in errors), errors)

    def test_controller_capability_and_diagram_validation(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"] = {
                "enabled": True,
                "supportedTypes": ["xbox", "nintendo"],
                "defaultLayout": "nintendo",
                "nintendoConfirmStyle": "east",
                "recomp": {"xbox": "xinput", "nintendo": "sdl_gamepad"},
            }
            controls = m["tabs"][0]["sections"][0]["controls"]
            controls.append(
                {
                    "id": "nintendo_only_note",
                    "type": "toggle",
                    "titleKey": "control.profile_name.title",
                    "default": True,
                    "visibleWhen": {"capability": "controller_nintendo", "equals": True},
                    "bind": {"driver": "launcher_json", "key": "controller.ninFlag"},
                }
            )
            rebind_id = ""
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "rebind_table":
                            rebind_id = ctrl["id"]
                        if ctrl.get("type") == "controller_diagram":
                            ctrl["supportedTypes"] = ["xbox", "nintendo"]
                            if rebind_id:
                                ctrl["rebindControlId"] = rebind_id
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertEqual(errors, [], errors)

        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"] = {
                "enabled": True,
                "supportedTypes": ["xbox", "sega"],
                "defaultLayout": "sega",
                "recomp": {"xbox": "xinput", "sega": "bad_backend"},
            }
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "controller_diagram":
                            ctrl["rebindControlId"] = "vsync"
                            ctrl["supportedTypes"] = ["playstation"]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("sega" in e for e in errors), errors)
            self.assertTrue(any("rebind_table" in e or "rebindControlId" in e for e in errors), errors)
            self.assertTrue(any("playstation" in e for e in errors), errors)

    def test_controller_omitted_supported_types_rejects_nintendo_layout(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"] = {
                "enabled": True,
                "defaultLayout": "nintendo",
                "recomp": {"nintendo": "sdl_gamepad"},
            }
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "controller_diagram":
                            ctrl["supportedTypes"] = ["xbox", "nintendo"]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("defaultLayout" in e and "nintendo" in e for e in errors), errors)
            self.assertTrue(any("recomp.nintendo" in e for e in errors), errors)
            self.assertTrue(any("supportedTypes" in e and "nintendo" in e for e in errors), errors)

    def test_controller_diagram_slot_controls_and_extra_hints_validation(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            s = json.loads((game / "strings.json").read_text(encoding="utf-8"))
            s["strings"]["hint.touchpad"] = "Touchpad: {left} / {right}"
            (game / "strings.json").write_text(json.dumps(s), encoding="utf-8")
            m["tabs"][1]["sections"][0]["controls"].append(
                {
                    "id": "tp_left",
                    "use": "std.controls.controller_touchpad_left",
                    "bind": {"driver": "launcher_json", "key": "controller.tpLeft"},
                }
            )
            m["tabs"][1]["sections"][0]["controls"].append(
                {
                    "id": "tp_right",
                    "use": "std.controls.controller_touchpad_right",
                    "bind": {"driver": "launcher_json", "key": "controller.tpRight"},
                }
            )
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "controller_diagram":
                            ctrl.pop("type", None)
                            ctrl["use"] = "std.controls.controller_diagram"
                            ctrl["slotControls"] = {"GamepadL2": "tp_left", "GamepadR2": "tp_right"}
                            ctrl["extraHints"] = [
                                {
                                    "templateKey": "hint.touchpad",
                                    "layouts": ["playstation"],
                                    "visibleWhen": {"setting": "tp_left", "notEquals": "none"},
                                    "vars": {"left": "tp_left", "right": "tp_right"},
                                }
                            ]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertEqual(errors, [], errors)

        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "controller_diagram":
                            ctrl["slotControls"] = {
                                "GamepadFake": "prompt_icons",
                                "GamepadL1": "vsync",
                                "GamepadR1": "missing_ctrl",
                            }
                            ctrl["extraHints"] = [
                                {
                                    "templateKey": "missing.hint.key",
                                    "layouts": ["playstation", "playstation", "atari"],
                                    "vars": {"left": "ghost_var"},
                                }
                            ]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("GamepadFake" in e for e in errors), errors)
            self.assertTrue(any("choice or segmented" in e for e in errors), errors)
            self.assertTrue(any("missing_ctrl" in e for e in errors), errors)
            self.assertTrue(any("missing.hint.key" in e for e in errors), errors)
            self.assertTrue(any("duplicate controller type" in e for e in errors), errors)
            self.assertTrue(any("atari" in e for e in errors), errors)
            self.assertTrue(any("ghost_var" in e for e in errors), errors)

    def test_mods_capability_and_ordered_list_flags(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["mods"] = {
                "enabled": True,
                "supportsLoadOrder": True,
                "modsDir": "mods",
                "allowZipImport": True,
                "suspendInMultiplayer": True,
                "maxZipBytes": 64 * 1024 * 1024,
            }
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "ordered_list":
                            ctrl["detailsPane"] = True
                            ctrl["showConflicts"] = True
                            ctrl["allowZipDrop"] = True
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertEqual(errors, [], errors)

        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["mods"] = {
                "enabled": True,
                "supportsLoadOrder": True,
                "modsDir": "../escape",
                "allowZipImport": False,
                "suspendInMultiplayer": "yes",
                "maxZipBytes": 123,
            }
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("id") == "vsync":
                            ctrl["detailsPane"] = True
                        if ctrl.get("type") == "ordered_list":
                            ctrl["allowZipDrop"] = True
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("modsDir" in e for e in errors), errors)
            self.assertTrue(any("suspendInMultiplayer" in e for e in errors), errors)
            self.assertTrue(any("maxZipBytes" in e for e in errors), errors)
            self.assertTrue(any("only supported on ordered_list" in e for e in errors), errors)
            self.assertTrue(any("requires capabilities.mods.allowZipImport" in e for e in errors), errors)

    def test_wave3d2_controller_and_multiplayer_lint(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["multiplayer"] = {
                "enabled": True,
                "uiMode": "combined",
                "psynetGameId": "demo",
                "protocolVersion": 1,
                "lanDiscovery": {
                    "port": 27779,
                    "prefix": "DEMOLAN1",
                    "format": "version_first",
                    "ttlSeconds": 6.0,
                },
                "preJoinProbe": True,
                "hostProbe": {
                    "requestHex": "deadbeef",
                    "responsePrefixHex": "cafe",
                    "timeoutMs": 1200,
                },
                "checkHostPort": True,
            }
            m["capabilities"]["controller"] = {
                "enabled": True,
                "injectSdlGamecontrollerConfig": True,
                "sdlSwapAbxySetting": "vsync",
            }
            for tab in m["tabs"]:
                if tab.get("kind") == "hosting":
                    tab["kind"] = "multiplayer"
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            hosting = json.loads((game / "hosting-options.json").read_text(encoding="utf-8"))
            hosting.setdefault("sessionFields", {})["showLanAddress"] = True
            (game / "hosting-options.json").write_text(json.dumps(hosting), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertEqual(errors, [], errors)

        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["multiplayer"] = {
                "enabled": True,
                "uiMode": "combined",
                "lanDiscovery": {
                    "port": 70000,
                    "prefix": "bad prefix!",
                    "format": "bad_fmt",
                    "ttlSeconds": 0.2,
                },
                "preJoinProbe": "yes",
                "hostProbe": {
                    "requestHex": "zz",
                    "responsePrefixHex": "012",
                    "timeoutMs": 50,
                },
                "checkHostPort": "nope",
            }
            m["capabilities"]["controller"] = {
                "enabled": True,
                "injectSdlGamecontrollerConfig": "yes",
                "sdlSwapAbxySetting": "does_not_exist",
            }
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("lanDiscovery.port" in e for e in errors), errors)
            self.assertTrue(any("lanDiscovery.prefix" in e for e in errors), errors)
            self.assertTrue(any("lanDiscovery.format" in e for e in errors), errors)
            self.assertTrue(any("lanDiscovery.ttlSeconds" in e for e in errors), errors)
            self.assertTrue(any("preJoinProbe" in e for e in errors), errors)
            self.assertTrue(any("hostProbe.requestHex" in e for e in errors), errors)
            self.assertTrue(any("hostProbe.responsePrefixHex" in e for e in errors), errors)
            self.assertTrue(any("hostProbe.timeoutMs" in e for e in errors), errors)
            self.assertTrue(any("checkHostPort" in e for e in errors), errors)
            self.assertTrue(any("injectSdlGamecontrollerConfig" in e for e in errors), errors)
            self.assertTrue(any("sdlSwapAbxySetting" in e for e in errors), errors)

        with tempfile.TemporaryDirectory() as td:
            game = _copy_demo(Path(td))
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"] = {
                "enabled": True,
                "injectSdlGamecontrollerConfig": True,
                "sdlSwapAbxySetting": "fov",
            }
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            errors, _, _ = lint_manifest.lint_game_dir(game)
            self.assertTrue(any("must reference a toggle control" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
