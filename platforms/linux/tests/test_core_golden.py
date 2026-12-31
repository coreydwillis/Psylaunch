"""Gate 3 golden contract tests for platforms/linux/psylaunch_core."""
from __future__ import annotations

import json
import os
import sys
import tempfile
import time
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
DEMO_DIR = ROOT / "demo-game"
GOLDEN_DIR = ROOT / "tests" / "golden"
sys.path.insert(0, str(ROOT / "platforms" / "linux"))

from psylaunch_core import (  # noqa: E402
    AdapterError,
    GameAdapterRunner,
    IniDriver,
    JsonStoreDriver,
    ManifestError,
    RuntimeSession,
    apply_migrations,
    load_manifest,
    redact_text,
    resolve_safe_path,
    search_settings,
)


def _load_golden(name: str) -> dict:
    return json.loads((GOLDEN_DIR / name).read_text(encoding="utf-8"))


class LinuxCoreGoldenTests(unittest.TestCase):
    def test_migrations_and_secret_exclusion(self) -> None:
        fixture = _load_golden("migrations.json")
        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        for case in fixture["cases"]:
            with self.subTest(case=case["id"]):
                if case["mode"] == "demo_manifest":
                    got = apply_migrations(
                        case["input"],
                        int(manifest.settings_schema["version"]),
                        list(manifest.settings_schema.get("migrations") or []),
                    )
                    self.assertEqual(got, case["expected"])
                elif case["mode"] == "inline_migrations":
                    got = apply_migrations(case["input"], case["targetVersion"], case["migrations"])
                    self.assertEqual(got, case["expected"])
                elif case["mode"] == "demo_persistence":
                    with tempfile.TemporaryDirectory() as td:
                        data_dir = Path(td) / "data"
                        game_dir = Path(td) / "game"
                        data_dir.mkdir()
                        game_dir.mkdir()
                        session = RuntimeSession(manifest, data_dir, game_dir)
                        for cid, val in case["setValues"].items():
                            session.set_value(cid, val)
                        session.json_store.set(case["ephemeralKey"], case["ephemeralValue"], ephemeral=True)
                        session.json_store.save()
                        raw = (data_dir / "settings.json").read_text(encoding="utf-8")
                        self.assertEqual(json.loads(raw), case["expectedPersisted"])
                        for forbidden in case["forbiddenSubstrings"]:
                            self.assertNotIn(forbidden, raw)
                        self.assertEqual(session.get_value("access_token"), case["setValues"]["access_token"])
                        self.assertEqual(session.json_store.get(case["ephemeralKey"]), case["ephemeralValue"])

    def test_ini_driver_formats_comments_endings_and_mtime_reload(self) -> None:
        fixture = _load_golden("ini_driver.json")
        with tempfile.TemporaryDirectory() as td:
            ini_lf = Path(td) / "lf.ini"
            ini_lf.write_bytes(fixture["initialLf"].encode("utf-8"))
            drv_lf = IniDriver(ini_lf)
            drv_lf.set_typed("Display", "VSync", False, fmt="bool_01")
            drv_lf.save()
            self.assertEqual(ini_lf.read_bytes().decode("utf-8"), fixture["expectedAfterVsyncFalseLf"])

            ini_crlf = Path(td) / "crlf.ini"
            ini_crlf.write_bytes(fixture["initialCrlf"].encode("utf-8"))
            drv_crlf = IniDriver(ini_crlf)
            drv_crlf.set_typed("Display", "VSync", False, fmt="bool_01")
            drv_crlf.save()
            self.assertEqual(ini_crlf.read_bytes().decode("utf-8"), fixture["expectedAfterVsyncFalseCrlf"])

            # Insert into existing section
            ins_ex = fixture["insertExistingSection"]
            ini_ex = Path(td) / "ex.ini"
            ini_ex.write_bytes(fixture["initialLf"].encode("utf-8"))
            drv_ex = IniDriver(ini_ex)
            drv_ex.set_typed(ins_ex["section"], ins_ex["key"], ins_ex["value"], fmt=ins_ex["format"])
            drv_ex.save()
            self.assertEqual(ini_ex.read_bytes().decode("utf-8"), ins_ex["expectedLf"])

            # Insert into new section
            ins_new = fixture["insertNewSection"]
            ini_new = Path(td) / "new.ini"
            ini_new.write_bytes(fixture["initialLf"].encode("utf-8"))
            drv_new = IniDriver(ini_new)
            drv_new.set_typed(ins_new["section"], ins_new["key"], ins_new["value"], fmt=ins_new["format"])
            drv_new.save()
            self.assertEqual(ini_new.read_bytes().decode("utf-8"), ins_new["expectedLf"])

            # All 6 value formats and read aliases
            fmt_path = Path(td) / "fmt.ini"
            drv_fmt = IniDriver(fmt_path)
            for idx, fc in enumerate(fixture["formatCases"]):
                scale = float(fc.get("scale", 1.0))
                key = f"K{idx}"
                drv_fmt.set_typed("Types", key, fc["value"], fmt=fc["format"], scale=scale)
                self.assertEqual(drv_fmt.get_raw("Types", key), fc["raw"])
                for alias in fc["readAliases"]:
                    drv_fmt.set_raw("Types", key, alias)
                    self.assertEqual(drv_fmt.get_typed("Types", key, fmt=fc["format"], scale=scale), fc["value"])

            # External edit reload via mtime change
            self.assertFalse(drv_lf.reload_if_modified())
            updated = fixture["expectedAfterVsyncFalseLf"].replace("FovPercent=100", "FovPercent=120")
            future_ns = ini_lf.stat().st_mtime_ns + 2_000_000_000
            ini_lf.write_bytes(updated.encode("utf-8"))
            os.utime(ini_lf, ns=(future_ns, future_ns))
            self.assertTrue(drv_lf.reload_if_modified())
            self.assertEqual(drv_lf.get_typed("Camera", "FovPercent", fmt="int"), 120)

    def test_settings_search_golden(self) -> None:
        fixture = _load_golden("settings_search.json")
        for case in fixture["cases"]:
            with self.subTest(query=case["query"], platform=case["platform"]):
                manifest = load_manifest(DEMO_DIR, platform=case["platform"], environment=case["environment"])
                hits = search_settings(manifest, case["query"])
                actual = [
                    {
                        "tabId": h.tab_id,
                        "sectionId": h.section_id,
                        "controlId": h.control_id,
                        "title": h.title,
                    }
                    for h in hits
                ]
                self.assertEqual(actual, case["expected"])

    def test_visibility_predicates_restore_defaults_and_launch_plan(self) -> None:
        fixture = _load_golden("launch_plan_and_defaults.json")
        for plat, exp in fixture["platformVisibility"].items():
            with self.subTest(platform=plat):
                manifest = load_manifest(DEMO_DIR, platform=plat, environment="native")
                self.assertEqual([t.id for t in manifest.tabs], exp["tabs"])
                screen = [c.id for c in manifest.tabs[0].sections[0].controls]
                self.assertEqual(screen, exp["screenControls"])
                win_mode = [o.value for o in manifest.controls_by_id["window_mode"].choices]
                self.assertEqual(win_mode, exp["windowModeChoices"])

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
            session = RuntimeSession(manifest, data_dir, game_dir)

            pred = fixture["enabledPredicate"]
            session.set_value(pred["setting"], True)
            self.assertEqual(session.is_control_enabled(manifest.controls_by_id[pred["target"]]), pred["whenTrue"])
            session.set_value(pred["setting"], False)
            self.assertEqual(session.is_control_enabled(manifest.controls_by_id[pred["target"]]), pred["whenFalse"])

            rd = fixture["restoreDefaults"]
            for cid, val in rd["mutations"].items():
                session.set_value(cid, val)
            self.assertTrue(session.restore_tab_defaults(rd["tabId"]))
            for cid, expected in rd["expectedAfterRestore"].items():
                self.assertEqual(session.get_value(cid), expected)

            for cid, val in rd["disabledTabMutation"].items():
                session.set_value(cid, val)
            self.assertFalse(session.restore_tab_defaults(rd["disabledTabId"]))
            for cid, expected in rd["disabledTabExpected"].items():
                self.assertEqual(session.get_value(cid), expected)

            lp = fixture["launchPlan"]
            runner = GameAdapterRunner(manifest.adapter["command"], DEMO_DIR, platform="linux", environment="native")
            for cid, val in lp["settingsWhenTrue"].items():
                session.set_value(cid, val)
            plan_true = session.assemble_launch_plan(runner)
            self.assertEqual(plan_true.args, lp["expectedArgsWhenTrue"])
            self.assertEqual(plan_true.env, lp["expectedEnvWhenTrue"])

            for cid, val in lp["settingsWhenFalse"].items():
                session.set_value(cid, val)
            plan_false = session.assemble_launch_plan(runner)
            self.assertEqual(plan_false.args, lp["expectedArgsWhenFalse"])
            self.assertEqual(plan_false.env, lp["expectedEnvWhenFalse"])

    def test_adapter_hooks_streaming_timeout_and_redaction(self) -> None:
        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        runner = GameAdapterRunner(manifest.adapter["command"], DEMO_DIR, platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            data_dir = td
            det = runner.invoke("detect_game", data_dir=data_dir)
            self.assertTrue(det.ok)
            self.assertGreaterEqual(len(det.result["candidates"]), 1)

            ver = runner.invoke("verify_edition", game_dir=td, data_dir=data_dir)
            self.assertTrue(ver.ok)
            self.assertEqual(ver.result["status"], "unsupported")

            progress_steps: list[tuple[float, str]] = []
            done = runner.stream_prepare_install(
                data_dir=data_dir,
                on_progress=lambda frac, msg, step: progress_steps.append((frac, step)),
            )
            self.assertTrue(done.ok)
            self.assertEqual(progress_steps, [(0.25, "check"), (0.75, "prepare"), (1.0, "finish")])

            secret = "top-secret-abc123"
            sec_res = runner.invoke(
                "on_setting_changed",
                data_dir=data_dir,
                payload={"settingKey": "session.accessToken", "value": secret},
                secrets=[secret],
            )
            self.assertTrue(sec_res.ok)
            self.assertNotIn(secret, json.dumps(sec_res.result))
            self.assertEqual(redact_text(f"err={secret}", [secret]), "err=[REDACTED]")

            # Slow script timeout check
            slow = Path(td) / "slow_adapter.py"
            slow.write_text("import time\ntime.sleep(5)\n", encoding="utf-8")
            slow_runner = GameAdapterRunner([sys.executable, str(slow)], Path(td), timeout_ms=250)
            with self.assertRaises(AdapterError):
                slow_runner.invoke("detect_game", data_dir=data_dir)

    def test_safe_path_rejects_traversal(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            for bad in ("../secret.json", "/etc/passwd", "sub\\file.json", "C:/foo.json"):
                with self.assertRaises(ManifestError):
                    resolve_safe_path(root, bad, "test")


if __name__ == "__main__":
    unittest.main()
