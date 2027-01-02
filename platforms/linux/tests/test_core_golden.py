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

    def test_strict_store_migrations_and_reload_flag(self) -> None:
        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            # Auto-persist v1 migration immediately on load
            store = root / "settings.json"
            store.write_text(json.dumps({"schemaVersion": 1, "display.fpsCap": 144}), encoding="utf-8")
            migs = list(manifest.settings_schema.get("migrations") or [])
            drv = JsonStoreDriver(store, target_version=2, migrations=migs)
            persisted = json.loads(store.read_text(encoding="utf-8"))
            self.assertEqual(persisted["schemaVersion"], 2)
            self.assertEqual(persisted["display.frameRateCap"], 144)
            self.assertEqual(drv.get("display.showFps"), False)

            # Reject newer schemaVersion
            future = root / "future.json"
            future.write_text(json.dumps({"schemaVersion": 99}), encoding="utf-8")
            with self.assertRaises(ManifestError):
                JsonStoreDriver(future, target_version=2, migrations=migs)

            # Reject malformed JSON without overwriting file
            bad = root / "bad.json"
            bad.write_text("{bad", encoding="utf-8")
            with self.assertRaises(ManifestError):
                JsonStoreDriver(bad, target_version=2, migrations=migs)
            self.assertEqual(bad.read_text(encoding="utf-8"), "{bad")

            # Honor reloadOnExternalEdit: false
            m_dir = root / "manifest"
            m_dir.mkdir()
            (m_dir / "strings.json").write_text(
                json.dumps({"strings": {"t": "Tab", "s": "Sec", "c": "Ctrl"}}), encoding="utf-8"
            )
            (m_dir / "launcher.json").write_text(
                json.dumps(
                    {
                        "schemaVersion": 1,
                        "stringsFile": "strings.json",
                        "tabs": [
                            {
                                "id": "main",
                                "titleKey": "t",
                                "kind": "settings",
                                "sections": [
                                    {
                                        "id": "sec",
                                        "titleKey": "s",
                                        "controls": [
                                            {
                                                "id": "fov",
                                                "type": "slider",
                                                "titleKey": "c",
                                                "default": 90,
                                                "bind": {
                                                    "driver": "ini",
                                                    "file": "game.ini",
                                                    "section": "Camera",
                                                    "key": "Fov",
                                                    "format": "int",
                                                    "reloadOnExternalEdit": False,
                                                },
                                            }
                                        ],
                                    }
                                ],
                            }
                        ],
                    }
                ),
                encoding="utf-8",
            )
            no_reload_manifest = load_manifest(m_dir, platform="linux", environment="native")
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            ini_path = game_dir / "game.ini"
            ini_path.write_text("[Camera]\nFov=95\n", encoding="utf-8")
            sess = RuntimeSession(no_reload_manifest, data_dir, game_dir)
            self.assertEqual(sess.get_value("fov"), 95)
            sess.set_value("fov", 110, save=False)
            future_ns = ini_path.stat().st_mtime_ns + 3_000_000_000
            ini_path.write_text("[Camera]\nFov=70\n", encoding="utf-8")
            os.utime(ini_path, ns=(future_ns, future_ns))
            self.assertFalse(sess.reload_external_edits())
            self.assertEqual(sess.get_value("fov"), 110)

            # Boolean vs integer predicate strictness
            from psylaunch_core.manifest import evaluate_predicate

            self.assertFalse(
                evaluate_predicate({"setting": "flag", "equals": 1}, lambda _: True, lambda _: False)
            )
            self.assertTrue(
                evaluate_predicate({"setting": "flag", "notEquals": 1}, lambda _: True, lambda _: False)
            )
            self.assertFalse(
                evaluate_predicate({"setting": "flag", "in": [1, 2]}, lambda _: True, lambda _: False)
            )

    def test_ini_inline_comments(self) -> None:
        fixture = _load_golden("ini_driver.json")
        ic = fixture["inlineComment"]
        with tempfile.TemporaryDirectory() as td:
            ini_path = Path(td) / "inline.ini"
            ini_path.write_bytes(ic["initial"].encode("utf-8"))
            drv = IniDriver(ini_path)
            self.assertEqual(drv.get_raw("Display", "VSync"), "1")
            self.assertEqual(drv.get_raw("Display", "SubtitleColor"), "#FFAA00")
            drv.set_typed("Display", "VSync", False, fmt="bool_01")
            drv.save()
            self.assertEqual(ini_path.read_bytes().decode("utf-8"), ic["expectedAfterVsyncFalse"])

    def test_adapter_redaction_and_sigterm_ignore_timeout(self) -> None:
        secret = "ultra-secret-xyz987"
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            leaky = root / "leaky.py"
            leaky.write_text(
                "import json, sys\n"
                "hook = sys.argv[sys.argv.index('--json') + 1]\n"
                f"s = {secret!r}\n"
                "if hook == 'prepare_install':\n"
                "    print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'step': 'tok-' + s, 'message': 'msg-' + s}), flush=True)\n"
                "    print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'prepared': True}}), flush=True)\n"
                "elif hook == 'build_launch_plan':\n"
                "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'preflightWarnings': ['warn-' + s]}}), flush=True)\n",
                encoding="utf-8",
            )
            runner = GameAdapterRunner([sys.executable, str(leaky)], root)
            seen_steps: list[str] = []
            seen_msgs: list[str] = []
            done = runner.stream_prepare_install(
                data_dir=td,
                secrets=[secret],
                on_progress=lambda _f, m, st: (seen_msgs.append(m), seen_steps.append(st)),
            )
            self.assertTrue(done.ok)
            self.assertEqual(seen_steps, ["tok-[REDACTED]"])
            self.assertEqual(seen_msgs, ["msg-[REDACTED]"])

            lp_res = runner.invoke("build_launch_plan", data_dir=td, secrets=[secret])
            self.assertTrue(lp_res.ok)
            self.assertEqual(lp_res.result["preflightWarnings"], ["warn-[REDACTED]"])

            stubborn = root / "stubborn.py"
            stubborn.write_text(
                "import signal, time\nsignal.signal(signal.SIGTERM, signal.SIG_IGN)\ntime.sleep(5)\n",
                encoding="utf-8",
            )
            stubborn_runner = GameAdapterRunner([sys.executable, str(stubborn)], root, timeout_ms=250)
            with self.assertRaises(AdapterError):
                stubborn_runner.invoke("detect_game", data_dir=td)

            # Reject non-object JSON response and non-boolean ok field
            bad_arr = root / "bad_arr.py"
            bad_arr.write_text("print('[]')\n", encoding="utf-8")
            with self.assertRaises(AdapterError):
                GameAdapterRunner([sys.executable, str(bad_arr)], root).invoke("detect_game", data_dir=td)

            bad_ok = root / "bad_ok.py"
            bad_ok.write_text("import json\nprint(json.dumps({'protocolVersion': 1, 'ok': 'false'}))\n", encoding="utf-8")
            with self.assertRaises(AdapterError):
                GameAdapterRunner([sys.executable, str(bad_ok)], root).invoke("detect_game", data_dir=td)

            # Verify adapter-bound secret invokes on_setting_changed without persisting secret
            manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
            rec_path = root / "recorded.json"
            rec_script = root / "recorder.py"
            rec_script.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                f"open({str(rec_path)!r}, 'w', encoding='utf-8').write(json.dumps(req['payload']))\n"
                "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'applied': True, 'message': 'ok', 'needsRestart': False}}))\n",
                encoding="utf-8",
            )
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            sess = RuntimeSession(manifest, data_dir, game_dir)
            rec_runner = GameAdapterRunner([sys.executable, str(rec_script)], root)
            sess.set_value("access_token", secret, adapter_runner=rec_runner)
            recorded = json.loads(rec_path.read_text(encoding="utf-8"))
            self.assertEqual(recorded["settingKey"], "session.accessToken")
            self.assertEqual(recorded["value"], secret)
            self.assertEqual(
                recorded["controller"],
                {"connected": False, "family": "none", "deviceName": "", "activePromptStyle": "xbox"},
            )
            self.assertFalse((data_dir / "settings.json").exists())

            # Verify INI int truncation
            from psylaunch_core.drivers import format_ini_value

            self.assertEqual(format_ini_value(95.9, "int"), "95")

    def test_safe_path_rejects_traversal(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            for bad in ("../secret.json", "/etc/passwd", "sub\\file.json", "C:/foo.json"):
                with self.assertRaises(ManifestError):
                    resolve_safe_path(root, bad, "test")
            outside = root.parent / f"{root.name}-outside.ini"
            outside.write_text("secret=1\n", encoding="utf-8")
            link = root / "escape.ini"
            try:
                os.symlink(outside, link)
                with self.assertRaises(ManifestError):
                    resolve_safe_path(root, "escape.ini", "test")
            finally:
                if link.is_symlink():
                    link.unlink()
                if outside.exists():
                    outside.unlink()

    def test_launch_context_secrets_and_update_check_throttle(self) -> None:
        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        runner = GameAdapterRunner(manifest.adapter["command"], DEMO_DIR, platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            session = RuntimeSession(manifest, data_dir, game_dir)

            secret = "super-secret-token-xyz"
            session.set_value("access_token", secret)
            session.set_hosting_mode("coop")
            session.set_hosting_rule("friendly_fire", True)
            session.set_hosting_rule("lap_count", 7)

            p_def = session.assemble_launch_plan(runner, launch_mode="default")
            self.assertNotIn("--join", p_def.args)
            self.assertNotIn("--host", p_def.args)

            p_join = session.assemble_launch_plan(runner, launch_mode="multiplayer_join", invite={"code": "INV-42"})
            self.assertIn("--join", p_join.args)
            self.assertIn("INV-42", p_join.args)

            p_host = session.assemble_launch_plan(runner, launch_mode="multiplayer_host")
            self.assertIn("--host", p_host.args)
            self.assertIn("--mode", p_host.args)
            self.assertIn("coop", p_host.args)
            self.assertIn("--rule-friendly_fire=True", p_host.args)
            self.assertFalse(any(a.startswith("--rule-lap_count=") for a in p_host.args))
            self.assertEqual(p_host.env.get("SKYLINE_HAS_SECRET"), "1")
            self.assertEqual(p_host.preflight_warnings, ["Friendly fire is enabled for this session."])
            self.assertNotIn(secret, json.dumps(p_host.args))
            self.assertNotIn(secret, json.dumps(p_host.env))

            from psylaunch_core import generate_problem_report

            report = generate_problem_report(
                manifest,
                data_dir=data_dir,
                game_dir=game_dir,
                edition_status="supported",
                edition_label="Verified",
                settings=session.all_settings_snapshot(include_secrets=False),
                extra_secrets=session.collect_secret_values(),
            )
            self.assertNotIn(secret, report)

            st = session.launcher_state
            self.assertTrue(st.check_updates_on_start)
            self.assertTrue(st.should_auto_check_updates())
            st.set_last_update_check_utc()
            self.assertFalse(st.should_auto_check_updates())
            session.set_value("check_updates_on_start", False)
            self.assertFalse(session.get_value("check_updates_on_start"))
            self.assertFalse(st.should_auto_check_updates(now_utc=time.time() + 100000))

            leaky_plan = root / "leaky_plan.py"
            leaky_plan.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                "s = req['payload']['secrets']['access_token']\n"
                "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [s], 'cwd': '.', 'env': {}, 'preflightWarnings': []}}))\n",
                encoding="utf-8",
            )
            leaky_runner = GameAdapterRunner([sys.executable, str(leaky_plan)], root)
            with self.assertRaises(RuntimeError):
                session.assemble_launch_plan(leaky_runner)

    def test_display_modes_and_controller_prompts(self) -> None:
        from psylaunch_core import MonitorInfo, build_display_mode_choices

        # Ultrawide + two monitors (selects primary)
        uw = [
            MonitorInfo(width=1920, height=1080, scale_factor=1.0, is_primary=False),
            MonitorInfo(width=3440, height=1440, scale_factor=1.0, is_primary=True, modes=((1920, 1080), (3440, 1440))),
        ]
        uw_vals = [c.value for c in build_display_mode_choices(uw)]
        self.assertEqual(uw_vals, ["auto", "3440x1440", "1920x1080"])

        # 150% scaling: 1280x720 logical -> 1920x1080 physical
        scaled = [MonitorInfo(width=1280, height=720, scale_factor=1.5, is_primary=True)]
        scaled_vals = [c.value for c in build_display_mode_choices(scaled)]
        self.assertIn("1920x1080", scaled_vals)
        self.assertNotIn("3840x2160", scaled_vals)

        # Steam Deck + gamescope
        deck_vals = [c.value for c in build_display_mode_choices([], environment="steam_deck", gamescope_size=(1280, 800))]
        self.assertEqual(deck_vals, ["auto", "1280x800"])

        # No display
        self.assertEqual([c.value for c in build_display_mode_choices([])], ["auto"])

        # Saved unavailable resolution preserved without overwriting + manifest controllerPrompts with labelKey & platform filtering
        with tempfile.TemporaryDirectory() as td:
            import shutil

            root = Path(td)
            m_dir = root / "game_manifest"
            shutil.copytree(DEMO_DIR, m_dir)
            lj = json.loads((m_dir / "launcher.json").read_text(encoding="utf-8"))
            lj["capabilities"]["controllerPrompts"] = [
                {"value": "xbox", "labelKey": "opt.prompts.xbox"},
                {"value": "playstation", "labelKey": "opt.prompts.ps", "platforms": ["linux", "macos"]},
                {"value": "win_only", "labelKey": "opt.prompts.win", "platforms": ["windows"]},
            ]
            (m_dir / "launcher.json").write_text(json.dumps(lj), encoding="utf-8")
            sj = json.loads((m_dir / "strings.json").read_text(encoding="utf-8"))
            sj["strings"]["opt.prompts.xbox"] = "Xbox Prompts"
            sj["strings"]["opt.prompts.ps"] = "PlayStation Prompts"
            sj["strings"]["opt.prompts.win"] = "Windows Only"
            (m_dir / "strings.json").write_text(json.dumps(sj), encoding="utf-8")

            manifest = load_manifest(m_dir, platform="linux", environment="native")
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            session = RuntimeSession(manifest, data_dir, game_dir)
            session.set_value("resolution", "3440x1440")
            session.enable_system_dynamic_choices(monitors=[MonitorInfo(width=1920, height=1080, scale_factor=1.0, is_primary=True)])
            res_choices = session.resolve_choices(manifest.controls_by_id["resolution"])
            self.assertEqual(session.get_value("resolution"), "3440x1440")
            self.assertEqual(res_choices[-1].value, "3440x1440")
            self.assertIn("unavailable on this display", res_choices[-1].label)

            from psylaunch_core import ChoiceOption, ControlSpec

            prompt_ctrl = ControlSpec(
                id="prompt_icons",
                type="choice",
                title="Prompts",
                subtitle="",
                choices=(ChoiceOption(value="auto", label="Automatic"),),
                unit="",
                button_label="",
                placeholder="",
                picker_mode="",
                default="auto",
                min_value=None,
                max_value=None,
                step=None,
                dynamic_source="controller_prompts",
                bind=None,
                visible_when=None,
                enabled_when=None,
                builtin_action=None,
                action_id=None,
                keywords=(),
            )
            prompts = session.resolve_choices(prompt_ctrl)
            self.assertEqual([(c.value, c.label) for c in prompts], [("auto", "Automatic"), ("xbox", "Xbox Prompts"), ("playstation", "PlayStation Prompts")])

    def test_psynet_files_and_product_theme(self) -> None:
        from datetime import datetime, timezone
        import os
        import shutil
        import stat
        from psylaunch_core import PsyNetFiles, delete_psynet_session, read_psynet_session, read_psynet_status, write_psynet_session

        golden_dir = ROOT / "tests" / "golden"
        now = datetime(2027, 1, 1, 5, 1, 0, tzinfo=timezone.utc)
        valid_session = json.loads((golden_dir / "psynet_session_valid.json").read_text(encoding="utf-8"))
        old_session = json.loads((golden_dir / "psynet_session_old.json").read_text(encoding="utf-8"))
        valid_status = json.loads((golden_dir / "psynet_status_valid.json").read_text(encoding="utf-8"))
        incomplete_status = json.loads((golden_dir / "psynet_status_incomplete.json").read_text(encoding="utf-8"))
        unknown_ver_status = json.loads((golden_dir / "psynet_status_unknown_version.json").read_text(encoding="utf-8"))

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            data_dir.mkdir()
            written = write_psynet_session(data_dir, valid_session, now_utc=now)
            self.assertEqual(stat.S_IMODE(os.stat(written).st_mode), 0o600)
            loaded = read_psynet_session(data_dir, now_utc=now)
            self.assertIsNotNone(loaded)
            self.assertEqual(loaded["gameId"], "skyline")
            self.assertEqual(loaded["role"], "host")
            self.assertTrue(delete_psynet_session(data_dir))
            self.assertFalse(delete_psynet_session(data_dir))

            with_has_pw = dict(valid_session)
            with_has_pw["room"] = {"name": "Room", "hasPassword": True}
            write_psynet_session(data_dir, with_has_pw, now_utc=now)
            loaded_pw = read_psynet_session(data_dir, now_utc=now)
            self.assertIsNotNone(loaded_pw)
            self.assertTrue(loaded_pw["room"]["hasPassword"])

            (data_dir / PsyNetFiles.SESSION_FILENAME).write_text(json.dumps(old_session), encoding="utf-8")
            self.assertIsNone(read_psynet_session(data_dir, now_utc=now))

            bad_pw = dict(valid_session)
            bad_pw["room"] = {"name": "Room", "password": "secret"}
            with self.assertRaises(ValueError):
                write_psynet_session(data_dir, bad_pw, now_utc=now)
            (data_dir / PsyNetFiles.SESSION_FILENAME).write_text(json.dumps(bad_pw), encoding="utf-8")
            self.assertIsNone(read_psynet_session(data_dir, now_utc=now))

            (data_dir / PsyNetFiles.SESSION_FILENAME).write_text("{" + (" " * PsyNetFiles.MAX_BYTES) + "}", encoding="utf-8")
            self.assertIsNone(read_psynet_session(data_dir, now_utc=now))

            (data_dir / PsyNetFiles.STATUS_FILENAME).write_text(json.dumps(valid_status), encoding="utf-8")
            st = read_psynet_status(data_dir, now_utc=now)
            self.assertIsNotNone(st)
            self.assertEqual(st["state"], "hosting")
            self.assertIsNone(read_psynet_status(data_dir, now_utc=datetime(2027, 1, 1, 5, 3, 0, tzinfo=timezone.utc)))

            for bad in (incomplete_status, unknown_ver_status):
                (data_dir / PsyNetFiles.STATUS_FILENAME).write_text(json.dumps(bad), encoding="utf-8")
                self.assertIsNone(read_psynet_status(data_dir, now_utc=now))

            # Verify product.theme manifest parsing
            game_dir = Path(td) / "themed"
            shutil.copytree(DEMO_DIR, game_dir)
            launcher_path = game_dir / "launcher.json"
            launcher = json.loads(launcher_path.read_text(encoding="utf-8"))
            launcher["product"]["theme"] = {
                "accent": "#2563eb",
                "heroStart": "#1b2838",
                "heroEnd": "#0f172a",
                "pillBackground": "#431407",
                "pillForeground": "#ffedd5",
            }
            launcher_path.write_text(json.dumps(launcher, indent=2), encoding="utf-8")
            themed = load_manifest(game_dir, platform="linux", environment="native")
            self.assertEqual(themed.product_theme["accent"], "#2563eb")
            self.assertEqual(themed.product_theme["pillForeground"], "#ffedd5")

    def test_i18n_locale_fallback_and_search(self) -> None:
        from psylaunch_core import LauncherState, search_settings

        ja = load_manifest(DEMO_DIR, platform="linux", environment="native", locale="ja")
        self.assertEqual(ja.locale, "ja")
        self.assertEqual(ja.home.launch_title, "起動")
        self.assertEqual(ja.ui_strings["ui.nav.back"], "戻る")

        # de-AT should fall back to de
        de_at = load_manifest(DEMO_DIR, platform="linux", environment="native", locale="de-AT")
        self.assertEqual(de_at.locale, "de")
        self.assertEqual(de_at.home.launch_title, "Starten")
        self.assertEqual(de_at.ui_strings["ui.nav.back"], "Zurück")

        # Default-language keywords ("dark mode") still match Appearance in Japanese
        hits_en_kw = search_settings(ja, "dark mode")
        self.assertTrue(any(h.control_id == "appearance" for h in hits_en_kw))
        hits_ja = search_settings(ja, "外観")
        self.assertTrue(any(h.control_id == "appearance" for h in hits_ja))

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            sess = RuntimeSession(ja, data_dir, game_dir)
            lang_choices = sess.resolve_choices(ja.controls_by_id["language"])
            self.assertEqual([c.value for c in lang_choices], ["auto", "en", "de", "ja"])
            self.assertEqual(lang_choices[-1].label, "日本語")
            sess.set_value("language", "ja")
            self.assertEqual(sess.get_value("language"), "ja")
            self.assertEqual(LauncherState(data_dir).language, "ja")

    def test_canonical_input_names_and_rebind_conflicts(self) -> None:
        from psylaunch_core import (
            RebindActionSpec,
            RebindPresetSpec,
            apply_binding,
            apply_preset,
            clear_binding,
            default_bindings_map,
            from_gamepad_button,
            from_gdk_key,
            from_gdk_mouse_button,
            from_gdk_scroll,
            normalize_bindings_map,
        )

        self.assertEqual(from_gdk_key(keycode=25, name="w"), "KeyW")  # evdev 17
        self.assertEqual(from_gdk_key(keycode=65, name="space"), "Space")  # evdev 57
        self.assertEqual(from_gdk_mouse_button(1), "MouseLeft")
        self.assertEqual(from_gdk_scroll(0.0, -1.0), "WheelUp")
        self.assertEqual(from_gamepad_button("south"), "GamepadSouth")

        actions = (
            RebindActionSpec(id="jump", label="Jump", group="movement", allowed_devices=("keyboard", "mouse", "gamepad"), default_bindings={"keyboard": "Space", "gamepad": "GamepadSouth"}, allow_empty=True),
            RebindActionSpec(id="crouch", label="Crouch", group="movement", allowed_devices=("keyboard", "mouse", "gamepad"), default_bindings={"keyboard": "ControlLeft"}, allow_empty=False),
            RebindActionSpec(id="fire", label="Fire", group="combat", allowed_devices=("keyboard", "mouse"), default_bindings={"keyboard": "MouseLeft"}, allow_empty=True),
        )
        cur = normalize_bindings_map({}, actions)
        # Same group + same slot swaps
        cur, swapped, err = apply_binding(cur, actions, "crouch", "Space")
        self.assertIsNone(err)
        self.assertEqual(swapped, "jump")
        self.assertEqual(cur["crouch"]["keyboard"], "Space")
        self.assertEqual(cur["jump"]["keyboard"], "ControlLeft")

        # Different group ("combat" vs "movement") does NOT swap
        cur, swapped2, err2 = apply_binding(cur, actions, "fire", "Space")
        self.assertIsNone(err2)
        self.assertIsNone(swapped2)
        self.assertEqual(cur["fire"]["keyboard"], "Space")
        self.assertEqual(cur["crouch"]["keyboard"], "Space")

        # Disallowed device ("gamepad" on "fire") rejected
        cur, _, err3 = apply_binding(cur, actions, "fire", "GamepadEast")
        self.assertEqual(err3, "disallowed")

        # allow_empty=False blocks clearing crouch, allows clearing jump
        cur = clear_binding(cur, actions, "crouch", "keyboard")
        self.assertEqual(cur["crouch"]["keyboard"], "Space")
        cur = clear_binding(cur, actions, "jump", "keyboard")
        self.assertNotIn("keyboard", cur["jump"])

        preset = RebindPresetSpec(id="alt", label="Alt", bindings={"jump": {"keyboard": "KeyW", "gamepad": "GamepadNorth"}})
        applied = apply_preset(actions, preset)
        self.assertEqual(applied["jump"], {"keyboard": "KeyW", "gamepad": "GamepadNorth"})
        defs = default_bindings_map(actions)
        self.assertEqual(defs["jump"]["keyboard"], "Space")

        # Legacy values normalize to canonical names
        legacy = normalize_bindings_map({"jump": {"keyboard": "e", "gamepad": "PadA"}, "crouch": "lctrl"}, actions)
        self.assertEqual(legacy["jump"]["keyboard"], "KeyE")
        self.assertEqual(legacy["jump"]["gamepad"], "GamepadSouth")
        self.assertEqual(legacy["crouch"]["keyboard"], "ControlLeft")

        # core/input_names.json must be honored by all three cores
        from psylaunch_core.input_names import device_for_input, display_label, to_canonical

        reg = json.loads((ROOT / "core" / "input_names.json").read_text(encoding="utf-8"))
        swift_src = (ROOT / "platforms" / "macos" / "Sources" / "PsylaunchCore" / "InputNames.swift").read_text(encoding="utf-8")
        cs_src = (ROOT / "platforms" / "windows" / "Core" / "InputNames.cs").read_text(encoding="utf-8")
        for dev, names in reg["devices"].items():
            for name in names:
                self.assertEqual(device_for_input(name), dev, name)
                self.assertEqual(to_canonical(name), name, name)
                self.assertTrue(display_label(name), name)
                if not (name.startswith("Key") or name.startswith("Digit") or (name.startswith("F") and name[1:].isdigit())):
                    self.assertIn(f'"{name}"', swift_src)
                    self.assertIn(f'"{name}"', cs_src)

    def test_controller_nav_processor(self) -> None:
        from psylaunch_core import ControllerNavProcessor, ControllerState, is_steam_gamepad_ui

        nav = ControllerNavProcessor()
        # Ignored when disconnected, unfocused, game running, or capturing
        self.assertEqual(nav.poll(ControllerState(connected=False, buttons=frozenset({"a"})), 0), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"a"})), 10, is_focused=False), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"a"})), 20, is_game_running=True), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"a"})), 30, is_capturing_binding=True), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset()), 50), [])

        # Edge detection + dominant-axis stick filter + repeat
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"a"})), 100), ["select"])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"a"})), 130), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, lx=0.3, ly=0.8), 200), ["move_down"])
        self.assertEqual(nav.poll(ControllerState(connected=True, lx=0.3, ly=0.8), 400), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, lx=0.3, ly=0.8), 600), ["move_down"])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset({"lb", "start"})), 700), ["page_prev", "launch"])

        self.assertTrue(is_steam_gamepad_ui({"SteamDeck": "1"}))
        self.assertFalse(is_steam_gamepad_ui({}))

        from psylaunch_core.controller_nav import detect_controller_style

        self.assertEqual(detect_controller_style("Sony DualSense Wireless Controller"), "playstation")
        self.assertEqual(detect_controller_style("Generic Pad", vendor_id=0x054C), "playstation")
        self.assertEqual(detect_controller_style("Xbox Wireless Controller"), "xbox")
        self.assertEqual(detect_controller_style("Nintendo Switch Pro Controller"), "nintendo")
        self.assertEqual(detect_controller_style("Joy-Con (L/R)"), "nintendo")
        self.assertEqual(detect_controller_style("Generic Pad", vendor_id=0x057E), "nintendo")
        self.assertEqual(detect_controller_style("Xbox Pro Controller"), "xbox")

        # Nintendo East-confirm (default) vs South-confirm
        nin_nav = ControllerNavProcessor()
        self.assertEqual(
            nin_nav.poll(ControllerState(connected=True, buttons=frozenset({"b"}), style="nintendo"), 100, nintendo_confirm_east=True),
            ["select"],
        )
        self.assertEqual(
            nin_nav.poll(ControllerState(connected=True, buttons=frozenset({"a"}), style="nintendo"), 150, nintendo_confirm_east=True),
            ["back"],
        )
        nin_south = ControllerNavProcessor()
        self.assertEqual(
            nin_south.poll(ControllerState(connected=True, buttons=frozenset({"a"}), style="nintendo"), 100, nintendo_confirm_east=False),
            ["select"],
        )
        self.assertEqual(
            nin_south.poll(ControllerState(connected=True, buttons=frozenset({"b"}), style="nintendo"), 150, nintendo_confirm_east=False),
            ["back"],
        )

        # Style-specific labels and Nintendo aliases
        from psylaunch_core.input_names import display_label, from_gamepad_button

        self.assertEqual(display_label("GamepadEast", style="nintendo"), "A")
        self.assertEqual(display_label("GamepadSouth", style="nintendo"), "B")
        self.assertEqual(display_label("GamepadNorth", style="nintendo"), "X")
        self.assertEqual(display_label("GamepadWest", style="nintendo"), "Y")
        self.assertEqual(display_label("GamepadL2", style="nintendo"), "ZL")
        self.assertEqual(display_label("GamepadR2", style="nintendo"), "ZR")
        self.assertEqual(display_label("GamepadSelect", style="nintendo"), "Minus (-)")
        self.assertEqual(display_label("GamepadStart", style="nintendo"), "Plus (+)")
        self.assertEqual(display_label("GamepadSouth", style="playstation"), "Cross")
        self.assertEqual(display_label("GamepadEast", style="xbox"), "B")
        self.assertEqual(from_gamepad_button("nintendo_a"), "GamepadEast")
        self.assertEqual(from_gamepad_button("nintendo_b"), "GamepadSouth")
        self.assertEqual(from_gamepad_button("nintendo_x"), "GamepadNorth")
        self.assertEqual(from_gamepad_button("nintendo_y"), "GamepadWest")
        self.assertEqual(from_gamepad_button("zl"), "GamepadL2")
        self.assertEqual(from_gamepad_button("zr"), "GamepadR2")
        self.assertEqual(from_gamepad_button("padplus"), "GamepadStart")
        self.assertEqual(from_gamepad_button("padminus"), "GamepadSelect")

        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        diag = manifest.controls_by_id.get("controller_diagram")
        self.assertIsNotNone(diag)
        self.assertEqual(diag.type, "controller_diagram")
        self.assertEqual(diag.callouts.get("L2"), "Focus / Aim")

        # capabilities.controller auto prompt_icons, unbound controller_status, and live diagram callout sync
        with tempfile.TemporaryDirectory() as td:
            import shutil

            game = Path(td) / "game_manifest"
            shutil.copytree(ROOT / "tests" / "fixtures" / "mock-dcote", game)
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            m["capabilities"]["controller"]["supportedTypes"] = ["xbox", "nintendo"]
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl["id"] == "controller_status":
                            ctrl.pop("bind", None)
                            ctrl.pop("default", None)
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            cm = load_manifest(game, platform="linux", environment="native")
            self.assertEqual(cm.supported_controller_types, ("xbox", "nintendo"))
            self.assertTrue(cm.capability_enabled("controller_xbox"))
            self.assertTrue(cm.capability_enabled("controller_nintendo"))
            self.assertFalse(cm.capability_enabled("controller_playstation"))
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            cs = RuntimeSession(cm, data_dir, game_dir)
            prompt_opts = [o.value for o in cs.resolve_choices(cm.controls_by_id["prompt_icons"])]
            self.assertEqual(prompt_opts, ["auto", "xbox", "nintendo"])
            self.assertEqual(cs.get_value("controller_status"), cm.ui_strings["ui.controller.detected_none"])
            self.assertTrue(cs.set_detected_controller(True, "nintendo", "Switch Pro"))
            self.assertEqual(cs.get_value("controller_status"), "Switch Pro")
            self.assertTrue(cs.set_detected_controller(True, "playstation", "DualSense"))
            self.assertIn("not enabled", cs.get_value("controller_status"))
            cdiag = cm.controls_by_id["controller_diagram"]
            callouts_before = cs.resolve_diagram_callouts(cdiag)
            self.assertIn("Aim", callouts_before.get("L2", ""))
            self.assertIn("Move", callouts_before.get("LeftStick", ""))
            cs.set_value("rebind_table", {"reload": {"keyboard": "R", "gamepad": "GamepadL2"}})
            callouts_after = cs.resolve_diagram_callouts(cdiag)
            self.assertIn("Reload", callouts_after.get("L2", ""))
            cs.restore_tab_defaults("mouse_keyboard") if cm.tab_by_id("mouse_keyboard") else None
            self.assertIn("Aim", cs.resolve_diagram_callouts(cdiag).get("L2", ""))

        # Wireless Controller detection (excluding xbox/microsoft)
        from psylaunch_core.controller_nav import detect_controller_style

        self.assertEqual(detect_controller_style("Wireless Controller"), "playstation")
        self.assertEqual(detect_controller_style("wireless controller bt"), "playstation")
        self.assertEqual(detect_controller_style("Wireless Controller (Xbox)"), "xbox")
        self.assertEqual(detect_controller_style("Microsoft Wireless Controller"), "xbox")

        # slotControls callout resolution and extraHints filtering/substitution
        with tempfile.TemporaryDirectory() as td:
            import shutil

            game = Path(td) / "game_slots"
            shutil.copytree(ROOT / "tests" / "fixtures" / "mock-dcote", game)
            m = json.loads((game / "launcher.json").read_text(encoding="utf-8"))
            s = json.loads((game / "strings.json").read_text(encoding="utf-8"))
            s["strings"]["hint.touchpad"] = "Touchpad: {left} / {right}"
            (game / "strings.json").write_text(json.dumps(s), encoding="utf-8")
            m["tabs"][0]["sections"][0]["controls"].extend([
                {
                    "id": "tp_mode",
                    "use": "std.controls.controller_touchpad_mode",
                    "default": "buttons",
                    "bind": {"driver": "launcher_json", "key": "controller.tpMode"},
                },
                {
                    "id": "tp_left",
                    "use": "std.controls.controller_touchpad_left",
                    "bind": {"driver": "launcher_json", "key": "controller.tpLeft"},
                },
                {
                    "id": "tp_right",
                    "use": "std.controls.controller_touchpad_right",
                    "bind": {"driver": "launcher_json", "key": "controller.tpRight"},
                },
            ])
            for tab in m["tabs"]:
                for sec in tab.get("sections") or ():
                    for ctrl in sec["controls"]:
                        if ctrl.get("type") == "controller_diagram" or ctrl.get("use") == "std.controls.controller_diagram":
                            ctrl["slotControls"] = {
                                "GamepadL2": "tp_left",
                                "GamepadL3": "tp_right",
                                "GamepadSouth": "tp_left",
                                "GamepadDpadUp": "tp_right",
                            }
                            ctrl["extraHints"] = [
                                {
                                    "templateKey": "hint.touchpad",
                                    "layouts": ["playstation"],
                                    "visibleWhen": {"setting": "tp_mode", "equals": "buttons"},
                                    "vars": {"left": "tp_left", "right": "tp_right"},
                                }
                            ]
            (game / "launcher.json").write_text(json.dumps(m), encoding="utf-8")
            sm = load_manifest(game, platform="linux", environment="native")
            data_dir = Path(td) / "sdata"
            game_dir = Path(td) / "sgame"
            data_dir.mkdir()
            game_dir.mkdir()
            ss = RuntimeSession(sm, data_dir, game_dir)
            sdiag = sm.controls_by_id["controller_diagram"]
            sc = ss.resolve_diagram_callouts(sdiag)
            self.assertEqual(sc.get("L2"), "Back / Share")
            self.assertIn("Move", sc.get("LeftStick", ""))
            self.assertIn("Start / Options", sc.get("LeftStick", ""))
            self.assertIn("Back / Share", sc.get("Face", ""))
            self.assertIn("Start / Options", sc.get("Dpad", ""))
            self.assertEqual(ss.resolve_diagram_extra_hints(sdiag, "playstation"), ["Touchpad: Back / Share / Start / Options"])
            self.assertEqual(ss.resolve_diagram_extra_hints(sdiag, "xbox"), [])
            ss.set_value("tp_mode", "cursor")
            self.assertEqual(ss.resolve_diagram_extra_hints(sdiag, "playstation"), [])
            ss.set_value("tp_mode", "buttons")
            ss.set_value("tp_left", "north")
            self.assertEqual(ss.resolve_diagram_extra_hints(sdiag, "playstation"), ["Touchpad: Y / Triangle / Start / Options"])

    def test_psynet_protocol_and_client(self) -> None:
        import socket
        import threading
        from psylaunch_core import (
            PsyNetClient,
            discover_psynet_server,
            error_key_for_code,
            parse_lobby_packet,
            parse_psynet_invite,
            parse_server_packet,
        )

        golden = json.loads((ROOT / "tests" / "golden" / "psynet_protocol.json").read_text(encoding="utf-8"))
        for item in golden["valid_lobbies"]:
            lobby = parse_lobby_packet(item["packet"])
            self.assertIsNotNone(lobby, item["packet"])
            exp = item["expected"]
            self.assertEqual(lobby.code, exp["code"])
            self.assertEqual(lobby.host_ip, exp["host_ip"])
            self.assertEqual(lobby.port, exp["port"])
            self.assertEqual(lobby.players, exp["players"])
            self.assertEqual(lobby.max_players, exp["max_players"])
            self.assertEqual(lobby.mode, exp["mode"])
            self.assertEqual(lobby.level, exp["level"])
            self.assertEqual(lobby.host_name, exp["host_name"])
            self.assertEqual(lobby.has_password, exp["has_password"])
            self.assertEqual(lobby.server_name, exp["server_name"])
            self.assertEqual(lobby.version, exp["version"])
            self.assertEqual(lobby.ping_ms, exp["ping_ms"])

        for raw in golden["invalid_packets"]:
            self.assertEqual(parse_server_packet(raw)["kind"], "INVALID", raw)

        for item in golden["error_packets"]:
            parsed = parse_server_packet(item["packet"])
            self.assertEqual(parsed["kind"], item["kind"])
            if "min_version" in item:
                self.assertEqual(parsed["min_version"], item["min_version"])

        for item in golden["valid_invites"]:
            inv = parse_psynet_invite(item["raw"], allowed_schemes=["braintumbler"])
            self.assertIsNotNone(inv, item["raw"])
            self.assertEqual(inv.code, item["code"])
            self.assertEqual(inv.host, item["host"])
            self.assertEqual(inv.port, item["port"])
            self.assertEqual(inv.fingerprint, item["fingerprint"])
            self.assertEqual(inv.scheme, item["scheme"])
            self.assertEqual(inv.server, item["server"])

        for raw in golden["invalid_invites"]:
            self.assertIsNone(parse_psynet_invite(raw, allowed_schemes=["braintumbler"]), raw)
        self.assertIsNone(parse_psynet_invite("A" * 513))
        self.assertEqual(error_key_for_code("rate_limit"), "ui.psynet.rate_limit")

        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td)
            caps = {
                "multiplayer": {
                    "enabled": True,
                    "uiMode": "launcher_room_browser",
                    "psynetGameId": "demo",
                    "defaultServer": "relay.example.com:27779",
                    "serverEnvVar": "DEMO_RELAY",
                }
            }
            ep_default = discover_psynet_server(caps, data_dir=data_dir, env={})
            self.assertIsNotNone(ep_default)
            self.assertEqual(ep_default.source, "default")
            self.assertFalse(ep_default.is_custom)

            (data_dir / "psynet.txt").write_text("# comment\n127.0.0.1:27780\n", encoding="utf-8")
            ep_file = discover_psynet_server(caps, data_dir=data_dir, env={})
            self.assertEqual(ep_file.source, "file")
            self.assertEqual(ep_file.formatted, "127.0.0.1:27780")
            self.assertTrue(ep_file.is_custom)

            ep_env = discover_psynet_server(caps, data_dir=data_dir, env={"DEMO_RELAY": "[::1]:27781"})
            self.assertEqual(ep_env.source, "env")
            self.assertEqual(ep_env.formatted, "[::1]:27781")
            self.assertTrue(ep_env.is_custom)

            (data_dir / "psynet.txt").unlink()
            caps["multiplayer"]["serverListUrl"] = "https://example.com/psynet.txt"
            ep_url = discover_psynet_server(caps, data_dir=data_dir, env={}, fetch_url=lambda _u: "192.0.2.5:27782\n")
            self.assertIsNotNone(ep_url)
            self.assertEqual(ep_url.source, "url")
            self.assertEqual(ep_url.formatted, "192.0.2.5:27782")
            self.assertTrue(ep_url.is_custom)

            disabled_caps = {"multiplayer": {"enabled": False, "serverListUrl": "https://example.com/psynet.txt"}}
            self.assertIsNone(discover_psynet_server(disabled_caps, data_dir=data_dir, env={}, fetch_url=lambda _u: (_ for _ in ()).throw(AssertionError("should not fetch"))))

        # Mock UDP server verifying challenge-response + missing-room retry
        srv = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        srv.bind(("127.0.0.1", 0))
        srv_port = srv.getsockname()[1]

        def serve_mock() -> None:
            attempt = 0
            while attempt < 2:
                data, addr = srv.recvfrom(1024)
                msg = data.decode("utf-8")
                if msg == "PSYRELAY1|LIST3|demo":
                    srv.sendto(b"PSYRELAY1|LIST_CHALLENGE|12345-67890", addr)
                elif msg == "PSYRELAY1|LIST3|demo|12345-67890":
                    attempt += 1
                    srv.sendto(b"PSYRELAY1|LOBBY|ROOM1|198.51.100.1|27777|1|4|coop|lv1|Host1|0|Srv|1|10", addr)
                    if attempt == 1:
                        # Simulate 1 dropped room so client retries once
                        srv.sendto(b"PSYRELAY1|LIST_END|2", addr)
                    else:
                        srv.sendto(b"PSYRELAY1|LOBBY|ROOM2|198.51.100.2|27777|2|4|vs|lv2|Host2|1|Srv|2|20", addr)
                        srv.sendto(b"PSYRELAY1|LIST_END|2", addr)

        t = threading.Thread(target=serve_mock, daemon=True)
        t.start()
        try:
            res = PsyNetClient.list_lobbies("127.0.0.1", srv_port, "demo", timeout_seconds=1.5, protocol_version=1)
            self.assertTrue(res.ok)
            self.assertTrue(res.retried)
            self.assertEqual([r.code for r in res.lobbies], ["ROOM1", "ROOM2"])
            self.assertEqual([r.is_compatible for r in res.lobbies], [True, False])
            self.assertEqual(res.expected_count, 2)
        finally:
            srv.close()

    def test_join_ipc_and_discord_framing(self) -> None:
        import socket
        import threading
        from psylaunch_core import (
            DISCORD_OP_FRAME,
            DISCORD_OP_HANDSHAKE,
            DiscordJoinListener,
            PsyNetEndpoint,
            PsyNetFiles,
            build_join_launch_invite,
            build_join_session_payload,
            decode_discord_frame,
            encode_discord_frame,
            extract_invite_arg,
            invite_uses_custom_server,
            parse_discord_activity_join,
        )

        inv = extract_invite_arg(["--foo", "braintumbler://198.51.100.9:27779/JOIN99#FP123"], allowed_schemes=["braintumbler"])
        self.assertIsNotNone(inv)
        self.assertEqual(inv.code, "JOIN99")
        self.assertEqual(inv.fingerprint, "FP123")
        self.assertTrue(invite_uses_custom_server(inv, PsyNetEndpoint("127.0.0.1", 27779, "default", False)))
        self.assertFalse(invite_uses_custom_server(inv, PsyNetEndpoint("198.51.100.9", 27779, "default", False)))

        payload = build_join_session_payload(inv, protocol_version=2)
        self.assertIsNotNone(PsyNetFiles.validate_session(payload))
        bad_fp = dict(payload, room={"code": "JOIN99", "fingerprint": "bad fp!"})
        self.assertIsNone(PsyNetFiles.validate_session(bad_fp))
        self.assertEqual(payload["role"], "join")
        self.assertEqual(payload["room"]["fingerprint"], "FP123")
        launch_inv = build_join_launch_invite(inv)
        self.assertEqual(launch_inv["code"], "JOIN99")

        frame = encode_discord_frame(
            DISCORD_OP_FRAME,
            {"cmd": "DISPATCH", "evt": "ACTIVITY_JOIN", "data": {"secret": "ABCD@127.0.0.1:27779"}},
        )
        op, obj, consumed = decode_discord_frame(frame)
        self.assertEqual(op, DISCORD_OP_FRAME)
        self.assertEqual(consumed, len(frame))
        parsed_inv = parse_discord_activity_join(obj)
        self.assertIsNotNone(parsed_inv)
        self.assertEqual(parsed_inv.code, "ABCD")

        with tempfile.TemporaryDirectory() as td:
            sock_path = str(Path(td) / "discord-ipc-0")
            srv = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            srv.bind(sock_path)
            srv.listen(1)
            received: list[str] = []
            got_event = threading.Event()

            def serve() -> None:
                conn, _ = srv.accept()
                with conn:
                    hs_data = conn.recv(4096)
                    hs_op, hs_obj, _ = decode_discord_frame(hs_data)
                    if hs_op == DISCORD_OP_HANDSHAKE and hs_obj.get("client_id") == "123456789":
                        conn.sendall(encode_discord_frame(DISCORD_OP_FRAME, {"cmd": "DISPATCH", "evt": "READY"}))
                        sub_data = conn.recv(4096)
                        _, sub_obj, _ = decode_discord_frame(sub_data)
                        if sub_obj.get("cmd") == "SUBSCRIBE" and sub_obj.get("evt") == "ACTIVITY_JOIN":
                            conn.sendall(
                                encode_discord_frame(
                                    DISCORD_OP_FRAME,
                                    {
                                        "cmd": "DISPATCH",
                                        "evt": "ACTIVITY_JOIN",
                                        "data": {"secret": "braintumbler://127.0.0.1:27779/DISC1#F1"},
                                    },
                                )
                            )

            t = threading.Thread(target=serve, daemon=True)
            t.start()
            listener = DiscordJoinListener(
                "123456789",
                lambda i: (received.append(i.code), got_event.set()),
                allowed_schemes=["braintumbler"],
                ipc_paths=[sock_path],
            )
            listener.start()
            try:
                self.assertTrue(got_event.wait(timeout=3.0))
                self.assertEqual(received, ["DISC1"])
            finally:
                listener.stop()
                srv.close()

    def test_hosting_io_and_player_count(self) -> None:
        from psylaunch_core import (
            HOSTING_SETUP_MAX_BYTES,
            PsyNetLobby,
            compute_players_online,
            export_hosting_setup,
            format_players_online,
            import_hosting_setup,
        )

        manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            session = RuntimeSession(manifest, Path(td) / "data", Path(td) / "game")
            session.set_hosting_room_name("Campfire", save=False)
            session.set_hosting_visibility("friends", save=False)
            session.set_hosting_port(28000, save=False)
            session.set_hosting_save_slot("slot2", save=True)
            session.set_hosting_room_code("CODE99")
            session.set_hosting_password("s3cr3tPw!")

            # Password & room code must not be in settings.json, but must be in secret map
            settings_raw = (Path(td) / "data" / "settings.json").read_text(encoding="utf-8")
            self.assertNotIn("s3cr3tPw!", settings_raw)
            self.assertNotIn("CODE99", settings_raw)
            secrets = session.collect_secret_map()
            self.assertEqual(secrets.get("hosting_password"), "s3cr3tPw!")
            self.assertEqual(secrets.get("hosting_room_code"), "CODE99")

            ctx = session.build_hosting_context()
            self.assertIsNotNone(ctx)
            scrubbed = export_hosting_setup(manifest, ctx, include_secrets=False, room_code="CODE99", password="s3cr3tPw!")
            self.assertNotIn("password", scrubbed)
            self.assertNotIn("roomCode", scrubbed)
            with_sec = export_hosting_setup(manifest, ctx, include_secrets=True, room_code="CODE99", password="s3cr3tPw!")
            self.assertEqual(with_sec["password"], "s3cr3tPw!")
            self.assertEqual(with_sec["roomCode"], "CODE99")

            # Import skips invalid fields and rejects >64 KiB
            scrubbed["port"] = 99999
            scrubbed["visibility"] = "public_invalid"
            imp = import_hosting_setup(manifest, json.dumps(scrubbed).encode("utf-8"))
            self.assertTrue(imp.ok)
            self.assertEqual(imp.room_name, "Campfire")
            self.assertIn("port", imp.skipped_fields)
            self.assertIn("visibility", imp.skipped_fields)
            self.assertFalse(import_hosting_setup(manifest, b" " * (HOSTING_SETUP_MAX_BYTES + 1)).ok)

        lobbies = [
            PsyNetLobby("A", "127.0.0.1", 27777, 2, 4, "coop", "lv1", "H1", False, "S1", 1),
            PsyNetLobby("B", "127.0.0.1", 27778, 3, 4, "coop", "lv2", "H2", True, "S2", 1),
        ]
        self.assertEqual(compute_players_online(lobbies), 5)
        self.assertIn("5", format_players_online(manifest, 5))

    def test_room_browser_and_local_rooms(self) -> None:
        from psylaunch_core import PsyNetLobby, merge_lobbies, parse_local_rooms, sample_browser_lobbies

        raw = [
            {"code": "LAN1\n", "hostIp": "192.168.1.50", "port": 27777, "players": 2, "maxPlayers": 4, "hostName": "Alice\x07", "version": 2},
            {"code": "LAN2", "hostIp": "192.168.1.51", "port": 27778, "players": 1, "maxPlayers": 4, "hostName": "Bob", "version": 1},
            {"code": "BAD", "hostIp": "192.168.1.52", "port": 99999},
        ]
        parsed = parse_local_rooms(raw, protocol_version=2)
        self.assertEqual(len(parsed), 2)
        self.assertEqual(parsed[0].code, "LAN1")
        self.assertEqual(parsed[0].host_name, "Alice")
        self.assertTrue(parsed[0].is_compatible)
        self.assertFalse(parsed[1].is_compatible)

        relay = [PsyNetLobby("LAN1", "192.168.1.50", 27777, 2, 4, "coop", "lv1", "Alice", False, "Relay", 2)]
        merged = merge_lobbies(relay, parsed)
        self.assertEqual(len(merged), 2)
        self.assertEqual(len(sample_browser_lobbies(2)), 2)

    def test_wave1_audit_regressions(self) -> None:
        import shutil
        import socket
        import threading
        import time
        from psylaunch_core import (
            GameAdapterRunner,
            IniDriver,
            PsyNetClient,
            inspect_gog_installer,
            parse_local_rooms,
        )
        from psylaunch_core.input_names import to_canonical
        from psylaunch_core.installer import _parse_lutris_yaml_paths, has_file_markers

        # 1. InputNames leftshift/rightcontrol/leftalt aliases
        self.assertEqual(to_canonical("LeftShift"), "ShiftLeft")
        self.assertEqual(to_canonical("RightControl"), "ControlRight")
        self.assertEqual(to_canonical("LeftAlt"), "AltLeft")

        # 2. parse_local_rooms sets is_lan=True and falls back to protocolVersion
        rooms = parse_local_rooms(
            [{"code": "LN9", "hostIp": "192.168.1.9", "port": 27777, "players": 1, "maxPlayers": 4, "protocolVersion": 2}],
            protocol_version=2,
        )
        self.assertEqual(len(rooms), 1)
        self.assertTrue(rooms[0].is_lan)
        self.assertEqual(rooms[0].version, 2)
        self.assertTrue(rooms[0].is_compatible)

        # 3. Out-of-order LIST_END followed by late LOBBY packet
        srv = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        srv.bind(("127.0.0.1", 0))
        srv_port = srv.getsockname()[1]

        def serve_ooo() -> None:
            for _ in range(2):
                data, addr = srv.recvfrom(1024)
                msg = data.decode("utf-8")
                if msg == "PSYRELAY1|LIST3|demo":
                    srv.sendto(b"PSYRELAY1|LIST_CHALLENGE|99999-11111", addr)
                elif msg == "PSYRELAY1|LIST3|demo|99999-11111":
                    srv.sendto(b"PSYRELAY1|LIST_END|1", addr)
                    time.sleep(0.02)
                    srv.sendto(b"PSYRELAY1|LOBBY|ORD1|198.51.100.5|27777|1|4|coop|10_AIR_FILLED_TUNNELS|Host|0|US|2|15", addr)

        t = threading.Thread(target=serve_ooo, daemon=True)
        t.start()
        try:
            res = PsyNetClient.list_lobbies("127.0.0.1", srv_port, "demo", timeout_seconds=1.5, protocol_version=2)
        finally:
            t.join(timeout=2.0)
            srv.close()
        self.assertTrue(res.ok)
        self.assertEqual([l.code for l in res.lobbies], ["ORD1"])
        self.assertEqual(res.lobbies[0].level, "10_AIR_FILLED_TUNNELS")

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)

            # 4. IniDriver strips UTF-8 BOM
            ini_path = root / "bom.ini"
            ini_path.write_bytes(b"\xef\xbb\xbf[Display]\nWidth=1280\n")
            ini = IniDriver(ini_path)
            self.assertEqual(ini.get_raw("Display", "Width"), "1280")

            # 5. GOG installer picks descending (newest) setup exe
            gog_dir = root / "gog"
            gog_dir.mkdir()
            (gog_dir / "setup_skyline_sample_1.0.exe").write_bytes(b"")
            (gog_dir / "setup_skyline_sample_2.0.exe").write_bytes(b"")
            (gog_dir / "setup_skyline_sample_2.0-1.bin").write_bytes(b"")
            base_manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
            info = inspect_gog_installer(gog_dir, base_manifest)
            self.assertTrue(info.found)
            self.assertEqual(info.installer_exe.name, "setup_skyline_sample_2.0.exe")

            # 6. Case-insensitive file markers on Linux
            gdir = root / "casegame"
            gdir.mkdir()
            (gdir / "SKYLINE_DATA.PAK").write_bytes(b"x")
            ok_markers, missing = has_file_markers(gdir, base_manifest)
            self.assertTrue(ok_markers)
            self.assertEqual(missing, ())

            # 7. Lutris YAML exe: appends both parent and grandparent
            yml_path = root / "lutris.yml"
            exe_file = root / "pfx" / "drive_c" / "Game" / "bin" / "game.exe"
            exe_file.parent.mkdir(parents=True)
            exe_file.write_bytes(b"")
            yml_path.write_text(f"game:\n  exe: {exe_file}\n", encoding="utf-8")
            lpaths = _parse_lutris_yaml_paths(yml_path)
            self.assertIn(exe_file.parent, lpaths)
            self.assertIn(exe_file.parent.parent, lpaths)

            # 8. argTemplate shell splitting, short-secret leak check, and adapter set_value rollback
            copy_dir = root / "demo_copy"
            shutil.copytree(DEMO_DIR, copy_dir)
            lp = copy_dir / "launcher.json"
            doc = json.loads(lp.read_text(encoding="utf-8"))
            doc["tabs"][0]["sections"][0]["controls"].extend([
                {
                    "id": "w1_multi_arg",
                    "type": "text",
                    "titleKey": "tab.display",
                    "default": "1280x720",
                    "bind": {"driver": "launch_plan", "argTemplate": "--res {value} --about"},
                },
                {
                    "id": "w1_short_secret",
                    "type": "secret",
                    "titleKey": "tab.display",
                    "default": "",
                    "bind": {"driver": "launch_plan", "env": "W1_PIN"},
                },
                {
                    "id": "w1_adapter_json",
                    "type": "text",
                    "titleKey": "tab.display",
                    "default": "orig",
                    "bind": {"driver": "adapter", "storage": "launcher_json", "settingKey": "w1_adp"},
                },
            ])
            lp.write_text(json.dumps(doc), encoding="utf-8")
            m2 = load_manifest(copy_dir, platform="linux", environment="native")
            sess = RuntimeSession(m2, root / "data", root / "game")
            sess.set_value("w1_multi_arg", "1920x1080")
            sess.set_value("w1_short_secret", "ab")
            plan = sess.assemble_launch_plan()
            self.assertIn("--res", plan.args)
            self.assertIn("1920x1080", plan.args)
            self.assertIn("--about", plan.args)

            sess.set_value("w1_adapter_json", "before")
            failing = GameAdapterRunner(["nonexistent_psylaunch_adapter_bin_xyz"], copy_dir, "linux", "native")
            with self.assertRaises(Exception):
                sess.set_value("w1_adapter_json", "after", adapter_runner=failing)
            self.assertEqual(sess.get_value("w1_adapter_json"), "before")

    def test_psynet_terminal_replies_udp(self) -> None:
        import socket
        import threading
        from psylaunch_core import PsyNetClient

        for reply, expected_code, expected_key in (
            ("ROOM_CLOSED", "room_closed", "ui.psynet.room_closed"),
            ("INVALID_ROOM", "invalid_room", "ui.psynet.invalid_room"),
            ("BLOCKED_NAME", "blocked_name", "ui.psynet.blocked_name"),
        ):
            for post_challenge in (False, True):
                srv = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                srv.bind(("127.0.0.1", 0))
                srv_port = srv.getsockname()[1]

                def serve(reply_kind: str = reply, after_challenge: bool = post_challenge, s: socket.socket = srv) -> None:
                    while True:
                        data, addr = s.recvfrom(1024)
                        msg = data.decode("utf-8")
                        if msg == "PSYRELAY1|LIST3|demo":
                            if after_challenge:
                                s.sendto(b"PSYRELAY1|LIST_CHALLENGE|22222-33333", addr)
                            else:
                                s.sendto(f"PSYRELAY1|{reply_kind}".encode("utf-8"), addr)
                                return
                        elif msg == "PSYRELAY1|LIST3|demo|22222-33333":
                            s.sendto(f"PSYRELAY1|{reply_kind}".encode("utf-8"), addr)
                            return

                t = threading.Thread(target=serve, daemon=True)
                t.start()
                try:
                    res = PsyNetClient.list_lobbies("127.0.0.1", srv_port, "demo", timeout_seconds=1.5, protocol_version=2)
                finally:
                    t.join(timeout=2.0)
                    srv.close()
                self.assertFalse(res.ok)
                self.assertEqual(res.error_code, expected_code)
                self.assertEqual(res.error_string_key, expected_key)

    def test_wave1_psynet_contracts_and_secret_env(self) -> None:
        from datetime import datetime, timezone
        from psylaunch_core import GameAdapterRunner, PsyNetEndpoint, PsyNetFiles, format_psynet_status

        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native", std_catalog_path=ROOT / "core" / "std_controls.json")
        now = datetime(2027, 1, 1, 5, 0, 0, tzinfo=timezone.utc)
        now_unix = int(now.timestamp())
        ep = PsyNetEndpoint(host="127.0.0.1", port=27779, source="default", is_custom=False)

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            sess = RuntimeSession(manifest, data_dir, game_dir)
            sess.set_hosting_room_name("Co-op Test")
            sess.set_hosting_visibility("anyone")
            sess.set_hosting_port(27780)
            sess.set_hosting_save_slot("slot_2")

            host_payload = sess.build_launch_session_payload("multiplayer_host", endpoint=ep, now_utc=now)
            self.assertIsNotNone(host_payload)
            assert host_payload is not None
            self.assertTrue(host_payload["room"]["public"])
            self.assertEqual(host_payload["createdAtUnix"], now_unix)
            self.assertEqual(host_payload["ttlSeconds"], PsyNetFiles.SESSION_TTL_SECONDS)
            self.assertEqual(host_payload["hosting"]["visibility"], "anyone")
            self.assertEqual(host_payload["hosting"]["port"], 27780)
            self.assertEqual(host_payload["hosting"]["saveSlot"], "slot_2")
            self.assertIsNotNone(PsyNetFiles.validate_session(host_payload, max_age_seconds=300, now_utc=now))

            for vis in ("friends", "local"):
                sess.set_hosting_visibility(vis)
                vp = sess.build_launch_session_payload("multiplayer_host", endpoint=ep, now_utc=now)
                assert vp is not None
                self.assertFalse(vp["room"]["public"])
                self.assertEqual(vp["hosting"]["visibility"], vis)

            menu_payload = sess.build_launch_session_payload("multiplayer_menu", endpoint=ep, now_utc=now)
            assert menu_payload is not None
            self.assertEqual(menu_payload["role"], "menu")
            self.assertNotIn("server", menu_payload)
            self.assertNotIn("room", menu_payload)
            self.assertIsNotNone(PsyNetFiles.validate_session(menu_payload, max_age_seconds=300, now_utc=now))

            norm = PsyNetFiles.validate_status(
                {
                    "schemaVersion": 1,
                    "game_id": "skyline_demo",
                    "state": "connected",
                    "room_code": "ROOM9",
                    "players": 0,
                    "max_players": 0,
                    "error_code": "",
                    "updated_at_unix": now_unix,
                },
                max_age_seconds=60,
                now_utc=now,
            )
            self.assertIsNotNone(norm)
            assert norm is not None
            self.assertEqual(norm["gameId"], "skyline_demo")
            self.assertEqual(norm["roomCode"], "ROOM9")
            self.assertEqual(norm["maxPlayers"], 0)
            self.assertEqual(norm["updatedAtUnix"], now_unix)

            self.assertIsNone(
                PsyNetFiles.validate_status(
                    {"schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": -1, "updatedAtUnix": now_unix},
                    now_utc=now,
                )
            )
            self.assertIsNone(
                PsyNetFiles.validate_status(
                    {"schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": 0, "updated_at_unix": now_unix - 120},
                    max_age_seconds=60,
                    now_utc=now,
                )
            )
            self.assertIsNone(
                PsyNetFiles.validate_status(
                    {"schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": 0, "token": "x", "updatedAtUnix": now_unix},
                    now_utc=now,
                )
            )

            ui = manifest.ui_strings
            self.assertIn("Connecting", format_psynet_status({"state": "connecting"}, ui))
            self.assertIn("ABCD", format_psynet_status({"state": "hosting", "roomCode": "ABCD", "players": 1, "maxPlayers": 4}, ui))
            self.assertIn("ABCD", format_psynet_status({"state": "in_room", "roomCode": "ABCD", "players": 2, "maxPlayers": 4}, ui))
            self.assertIn("2/4", format_psynet_status({"state": "connected", "players": 2, "maxPlayers": 4}, ui))
            self.assertIn("timeout", format_psynet_status({"state": "error", "errorCode": "timeout"}, ui))
            self.assertIn("failed", format_psynet_status({"state": "failed"}, ui))
            self.assertEqual(format_psynet_status({"state": "idle"}, ui), "")
            self.assertEqual(format_psynet_status({"state": "disconnected"}, ui), "")
            self.assertEqual(format_psynet_status(None, ui), "")

            sess.set_value("access_token", "top-secret-wave1")
            sec_script = root / "sec_env.py"
            sec_script.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                "s = req['payload']['secrets']['access_token']\n"
                "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'secretEnv': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))\n",
                encoding="utf-8",
            )
            plan = sess.assemble_launch_plan(GameAdapterRunner([sys.executable, str(sec_script)], root))
            self.assertEqual(plan.secret_env.get("GAME_TOKEN"), "top-secret-wave1")
            self.assertNotIn("GAME_TOKEN", plan.env)

            leak_env = root / "leak_env.py"
            leak_env.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                "s = req['payload']['secrets']['access_token']\n"
                "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))\n",
                encoding="utf-8",
            )
            with self.assertRaises(RuntimeError):
                sess.assemble_launch_plan(GameAdapterRunner([sys.executable, str(leak_env)], root))

    def test_join_browser_and_prep_completion(self) -> None:
        import json
        import shutil
        import sys
        import threading
        import time
        from psylaunch_core import (
            GameAdapterRunner,
            PreparationCoordinator,
            PreparationResult,
            PsyNetLobby,
            RuntimeSession,
            build_ui_tree,
            discover_psynet_server,
            filter_browser_lobbies,
            load_manifest,
            resolve_preparation_completion,
            sample_browser_lobbies,
        )

        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            game_dir = root / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"ok")

            caps = {
                "multiplayer": {
                    "enabled": True,
                    "serverEnvVar": "TEST_PSYNET_ENV",
                    "serverListUrl": "https://example.invalid/psynet.txt",
                    "defaultServer": "127.0.0.1:27779",
                }
            }
            (data_dir / "psynet.txt").write_text("203.0.113.10:27781\n", encoding="utf-8")
            ep_env = discover_psynet_server(
                caps,
                data_dir=data_dir,
                env={"TEST_PSYNET_ENV": "198.51.100.1:27780"},
                fetch_url=lambda _u: "203.0.113.20:27782",
                server_override="198.51.100.2:27783",
            )
            self.assertEqual((ep_env.host, ep_env.port, ep_env.source), ("198.51.100.1", 27780, "env"))
            ep_ov = discover_psynet_server(
                caps,
                data_dir=data_dir,
                env={},
                fetch_url=lambda _u: "203.0.113.20:27782",
                server_override="198.51.100.2:27783",
            )
            self.assertEqual((ep_ov.host, ep_ov.port, ep_ov.source, ep_ov.is_custom), ("198.51.100.2", 27783, "override", True))
            ep_file = discover_psynet_server(
                caps,
                data_dir=data_dir,
                env={},
                fetch_url=lambda _u: "203.0.113.20:27782",
                server_override="bad server",
            )
            self.assertEqual((ep_file.host, ep_file.port, ep_file.source), ("203.0.113.10", 27781, "file"))
            (data_dir / "psynet.txt").unlink()
            ep_url = discover_psynet_server(caps, data_dir=data_dir, env={}, fetch_url=lambda _u: "203.0.113.20:27782")
            self.assertEqual((ep_url.host, ep_url.port, ep_url.source), ("203.0.113.20", 27782, "url"))
            ep_def = discover_psynet_server(caps, data_dir=data_dir, env={}, fetch_url=lambda _u: None)
            self.assertEqual((ep_def.host, ep_def.port, ep_def.source), ("127.0.0.1", 27779, "default"))

            manifest = load_manifest(DEMO_DIR, platform="linux", environment="native")
            sess = RuntimeSession(manifest, data_dir, game_dir)
            self.assertEqual(sess.get_psynet_server_override(), "")
            self.assertTrue(sess.set_psynet_server_override("198.51.100.7:27780", save=True))
            self.assertEqual(sess.get_psynet_server_override(), "198.51.100.7:27780")
            self.assertFalse(sess.set_psynet_server_override("bad server", save=True))
            self.assertEqual(sess.get_psynet_server_override(), "198.51.100.7:27780")
            reloaded = RuntimeSession(manifest, data_dir, game_dir)
            self.assertEqual(reloaded.get_psynet_server_override(), "198.51.100.7:27780")
            sess_payload = reloaded.build_launch_session_payload("multiplayer_host")
            self.assertIsNotNone(sess_payload)
            self.assertEqual(sess_payload["server"], {"host": "198.51.100.7", "port": 27780})
            self.assertTrue(reloaded.set_psynet_server_override("[::1]:27779", save=True))
            self.assertEqual(reloaded.get_psynet_server_override(), "[::1]:27779")
            self.assertTrue(reloaded.set_psynet_server_override("", save=True))
            self.assertEqual(reloaded.get_psynet_server_override(), "")

            samples = sample_browser_lobbies(1)
            self.assertEqual(len(samples), 2)
            self.assertEqual(len([l for l in samples if not l.is_lan]), 1)
            self.assertEqual(len([l for l in samples if l.is_lan]), 1)
            self.assertEqual(len(filter_browser_lobbies(samples, "all")), 2)
            self.assertEqual([l.is_lan for l in filter_browser_lobbies(samples, "online")], [False])
            self.assertEqual([l.is_lan for l in filter_browser_lobbies(samples, "local")], [True])

            mock_dcote_dir = ROOT / "tests" / "fixtures" / "mock-dcote"
            dc_manifest = load_manifest(mock_dcote_dir, platform="linux", environment="native")
            dc_sess = RuntimeSession(dc_manifest, root / "dc_data", root / "dc_game")
            (root / "dc_data").mkdir()
            (root / "dc_game").mkdir()
            dc_sess.set_psynet_server_override("198.51.100.9:27788", save=True)
            tree = build_ui_tree(dc_sess)
            join_page = next(p for p in tree["tabs"] if p["id"] == "multiplayer_join")
            ctrls = {c["id"]: c for s in join_page["sections"] for c in s["controls"]}
            self.assertEqual(ctrls["browser_filter"]["type"], "segmented")
            self.assertEqual([c["value"] for c in ctrls["browser_filter"]["choices"]], ["all", "online", "local"])
            self.assertEqual(ctrls["browser_server"]["type"], "text")
            self.assertEqual(ctrls["browser_server"]["value"], "198.51.100.9:27788")

            self.assertTrue(manifest.preparation_supports_cancel())
            self.assertTrue(manifest.preparation_supports_hide())
            custom_dir = root / "custom_manifest"
            shutil.copytree(DEMO_DIR, custom_dir)
            m_doc = json.loads((custom_dir / "launcher.json").read_text(encoding="utf-8"))
            m_doc.setdefault("capabilities", {})["installer"] = {"enabled": True, "supportsCancel": False, "supportsHide": False}
            m_doc["capabilities"]["recomp"] = {"enabled": True, "supportsCancel": True, "supportsHide": False}
            (custom_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            cm = load_manifest(custom_dir, platform="linux", environment="native")
            self.assertFalse(cm.preparation_supports_cancel("prepare_install"))
            self.assertFalse(cm.preparation_supports_hide("prepare_install"))
            self.assertTrue(cm.preparation_supports_cancel("prepare_recomp"))
            self.assertFalse(cm.preparation_supports_hide("prepare_recomp"))

            stub = root / "prep_nocancel.py"
            stub.write_text(
                "import json, sys, time\n"
                "sys.stdin.read()\n"
                "print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'message': 'half', 'step': 'Step'}), flush=True)\n"
                "time.sleep(0.15)\n"
                "print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'message': 'Done'}}), flush=True)\n",
                encoding="utf-8",
            )
            coord = PreparationCoordinator(data_dir, game_dir, allow_cancel=False)
            timer = threading.Timer(0.05, coord.cancel)
            timer.start()
            prep_res = coord.run(GameAdapterRunner([sys.executable, str(stub)], root))
            timer.join(timeout=2.0)
            self.assertTrue(prep_res.ok)
            self.assertFalse(prep_res.canceled)

            valid_dir = root / "installed_valid"
            valid_dir.mkdir()
            (valid_dir / "skyline_data.pak").write_bytes(b"ok")
            bad_dir = root / "installed_bad"
            bad_dir.mkdir()
            c_ok = resolve_preparation_completion(
                PreparationResult(ok=True, result={"gameDir": str(valid_dir), "message": "  Ready!  ", "refreshSettings": True}),
                manifest,
            )
            self.assertEqual(c_ok.validated_game_dir, str(valid_dir.resolve()))
            self.assertFalse(c_ok.invalid_game_dir)
            self.assertEqual(c_ok.message, "Ready!")
            self.assertTrue(c_ok.refresh_settings)
            c_fb = resolve_preparation_completion(
                PreparationResult(ok=True, result={"installedGameDir": str(valid_dir)}),
                manifest,
            )
            self.assertEqual(c_fb.validated_game_dir, str(valid_dir.resolve()))
            c_bad = resolve_preparation_completion(
                PreparationResult(ok=True, result={"gameDir": str(bad_dir)}),
                manifest,
            )
            self.assertEqual(c_bad.validated_game_dir, "")
            self.assertTrue(c_bad.invalid_game_dir)
            c_ctrl = resolve_preparation_completion(
                PreparationResult(ok=True, result={"gameDir": str(valid_dir) + "\n"}),
                manifest,
            )
            self.assertEqual(c_ctrl.validated_game_dir, "")
            self.assertTrue(c_ctrl.invalid_game_dir)
            c_ws = resolve_preparation_completion(
                PreparationResult(ok=True, result={"gameDir": "   "}),
                manifest,
            )
            self.assertEqual(c_ws.validated_game_dir, "")
            self.assertTrue(c_ws.invalid_game_dir)

    def test_logging_prerelease_default_and_github_auth(self) -> None:
        from psylaunch_core import (
            LauncherLogger,
            ReleaseAsset,
            ReleaseUpdate,
            check_for_updates,
            default_update_channel,
            generate_problem_report,
            is_github_api_url,
            resolve_github_token,
            verify_and_download_asset,
        )
        from psylaunch_core.updater import _TrustedRedirectHandler
        import hashlib
        import shutil
        import urllib.request

        std_path = ROOT / "core" / "std_controls.json"
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            data_dir = root / "data"
            data_dir.mkdir()

            logger = LauncherLogger(data_dir, max_bytes=1024, extra_secrets=["ghp_supersecret123"])
            for idx in range(25):
                logger.info(f"tick {idx}: " + ("x" * 60))
            logger.info("startup token=ghp_supersecret123")
            self.assertTrue((data_dir / "launcher.log").is_file())
            self.assertTrue((data_dir / "launcher.log.1").is_file())
            combined = (data_dir / "launcher.log").read_text(encoding="utf-8") + (data_dir / "launcher.log.1").read_text(encoding="utf-8")
            self.assertNotIn("ghp_supersecret123", combined)
            self.assertIn("startup ", combined)

            logger.log_crash("unhandled", "RuntimeError: boom ghp_supersecret123")
            crash_text = (data_dir / "crash.log").read_text(encoding="utf-8")
            self.assertIn("unhandled", crash_text)
            self.assertNotIn("ghp_supersecret123", crash_text)

            manifest = load_manifest(DEMO_DIR, platform="linux", environment="native", std_catalog_path=std_path)
            session = RuntimeSession(manifest, data_dir=data_dir, game_dir=root / "game")
            report = generate_problem_report(
                manifest,
                data_dir=data_dir,
                game_dir=root / "game",
                edition_status="supported",
                edition_label="Supported",
                settings=session.all_settings_snapshot(include_secrets=False),
            )
            self.assertIn("launcher.log", report)
            self.assertIn("crash.log", report)
            self.assertNotIn("ghp_supersecret123", report)

            self.assertEqual(default_update_channel("0.1.0-alpha.1"), "prerelease")
            self.assertEqual(default_update_channel("0.2.0-beta.2"), "prerelease")
            self.assertEqual(default_update_channel("1.0.0-rc.1"), "prerelease")
            self.assertEqual(default_update_channel("1.0.0"), "stable")

            pre_dir = root / "pre_manifest"
            shutil.copytree(DEMO_DIR, pre_dir)
            m_path = pre_dir / "launcher.json"
            m_obj = json.loads(m_path.read_text(encoding="utf-8"))
            m_obj["product"]["version"] = "0.1.0-alpha.1"
            for tab in m_obj.get("tabs", []):
                if tab.get("id") == "launcher":
                    tab["restoreDefaults"] = True
            m_path.write_text(json.dumps(m_obj, indent=2), encoding="utf-8")
            pre_manifest = load_manifest(pre_dir, platform="linux", environment="native", std_catalog_path=std_path)
            pre_data = root / "pre_data"
            pre_session = RuntimeSession(pre_manifest, data_dir=pre_data, game_dir=root / "pre_game")
            self.assertEqual(pre_session.launcher_state.update_channel, "prerelease")
            pre_session.set_value("update_channel", "stable")
            reloaded = RuntimeSession(pre_manifest, data_dir=pre_data, game_dir=root / "pre_game")
            self.assertEqual(reloaded.launcher_state.update_channel, "stable")
            reloaded.restore_tab_defaults("launcher")
            self.assertEqual(reloaded.launcher_state.update_channel, "prerelease")

            self.assertTrue(is_github_api_url("https://api.github.com/repos/a/b/releases"))
            self.assertFalse(is_github_api_url("https://api.github.com:8443/repos/a/b/releases"))
            self.assertFalse(is_github_api_url("https://objects.githubusercontent.com/file"))
            self.assertEqual(
                resolve_github_token(env={"PSYLAUNCH_GITHUB_TOKEN": "tok_psy", "GH_TOKEN": "tok_gh"}, gh_token_runner=lambda: "tok_cli"),
                "tok_psy",
            )
            self.assertEqual(
                resolve_github_token(env={"GITHUB_TOKEN": "tok_ghb"}, gh_token_runner=lambda: "tok_cli"),
                "tok_ghb",
            )
            self.assertEqual(resolve_github_token(env={}, gh_token_runner=lambda: "tok_cli"), "tok_cli")
            self.assertIsNone(resolve_github_token(env={}, gh_token_runner=lambda: (_ for _ in ()).throw(RuntimeError("no gh"))))

            seen_headers: list[dict[str, str]] = []

            def fake_api_fetch(url: str, headers: dict[str, str]) -> tuple[bytes, str]:
                seen_headers.append(dict(headers))
                return (b"[]", url)

            check_for_updates("coreydwillis/Psylaunch", "v0.1.0", fetcher=fake_api_fetch, env={"GH_TOKEN": "tok_test"})
            self.assertEqual(seen_headers[0].get("Authorization"), "Bearer tok_test")

            seen_dl_headers: list[dict[str, str]] = []

            def fake_dl_fetch(url: str, headers: dict[str, str]) -> tuple[bytes, str]:
                seen_dl_headers.append(dict(headers))
                return (b"hello", url)

            dl_out = root / "dl.bin"
            digest = hashlib.sha256(b"hello").hexdigest()
            verify_and_download_asset(
                ReleaseUpdate(tag="v0.2.0", title="0.2.0", notes="", html_url="https://github.com/coreydwillis/Psylaunch/releases/tag/v0.2.0"),
                ReleaseAsset(name="app.bin", url="https://objects.githubusercontent.com/a/app.bin", sha256=digest),
                dl_out,
                fetcher=fake_dl_fetch,
            )
            self.assertNotIn("Authorization", seen_dl_headers[0])

            handler = _TrustedRedirectHandler()
            req = urllib.request.Request(
                "https://api.github.com/repos/a/b/releases/assets/1",
                headers={"Authorization": "Bearer tok_test"},
            )
            redir = handler.redirect_request(req, None, 302, "Found", {}, "https://objects.githubusercontent.com/asset.zip")
            self.assertIsNotNone(redir)
            self.assertFalse(redir.has_header("Authorization"))

    def test_gyro_imu_radial_and_modal_cancel(self) -> None:
        import struct
        from psylaunch_core.controller_nav import (
            ControllerNavProcessor,
            ControllerState,
            GyroMotionProcessor,
            RadialWheelSelector,
            parse_nintendo_imu,
            parse_sony_imu,
        )

        # 1. Gyro resting-bias re-learning and deadzone
        gyro = GyroMotionProcessor()
        for _ in range(4):
            gyro.update(18.0 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        self.assertFalse(gyro.bias_ready)

        gyro.update(5.4 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        gyro.update(5.4 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        self.assertTrue(gyro.bias_ready)
        self.assertAlmostEqual(gyro.bias_dps[0], 5.4, places=3)

        for _ in range(10):
            gyro.update(-3.2 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        self.assertLess(gyro.bias_dps[0], 0.0)
        self.assertGreater(gyro.bias_dps[0], -3.5)

        gyro.reset()
        for _ in range(3):
            gyro.update(0.0, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        gyro.take_aim_delta()
        for _ in range(20):
            gyro.update(10.0 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        self.assertAlmostEqual(gyro.bias_dps[0], 0.0, places=3)

        gyro.reset()
        for _ in range(3):
            gyro.update(0.0, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        gyro.take_aim_delta()
        for _ in range(5):
            gyro.update(0.65 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        yaw, pitch = gyro.take_aim_delta()
        self.assertEqual(yaw, 0.0)
        self.assertEqual(pitch, 0.0)
        for _ in range(5):
            gyro.update(1.5 * GyroMotionProcessor.COUNTS_PER_DPS, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02)
        yaw2, pitch2 = gyro.take_aim_delta()
        self.assertEqual(yaw2, 0.0)
        self.assertGreater(pitch2, 0.12)

        # 2. Sony (DS4 USB/BT, DualSense USB/BT) and Switch Pro 0x30 IMU parsers
        def _pack_triplet(buf: bytearray, off: int, x: int, y: int, z: int) -> None:
            struct.pack_into("<hhh", buf, off, x, y, z)

        ds4_usb = bytearray(64)
        ds4_usb[0] = 0x01
        _pack_triplet(ds4_usb, 13, 10, -20, 30)
        _pack_triplet(ds4_usb, 19, 100, -200, 300)
        self.assertEqual(parse_sony_imu(ds4_usb, is_dualsense=False, is_bt=False), ((10, -20, 30), (100, -200, 300)))

        ds4_bt = bytearray(78)
        ds4_bt[0] = 0x11
        _pack_triplet(ds4_bt, 15, 11, -21, 31)
        _pack_triplet(ds4_bt, 21, 101, -201, 301)
        self.assertEqual(parse_sony_imu(ds4_bt, is_dualsense=False, is_bt=True), ((11, -21, 31), (101, -201, 301)))

        ds_usb = bytearray(64)
        ds_usb[0] = 0x01
        _pack_triplet(ds_usb, 16, 12, -22, 32)
        _pack_triplet(ds_usb, 22, 102, -202, 302)
        self.assertEqual(parse_sony_imu(ds_usb, is_dualsense=True, is_bt=False), ((12, -22, 32), (102, -202, 302)))

        ds_bt = bytearray(78)
        ds_bt[0] = 0x31
        _pack_triplet(ds_bt, 17, 13, -23, 33)
        _pack_triplet(ds_bt, 23, 103, -203, 303)
        self.assertEqual(parse_sony_imu(ds_bt, is_dualsense=True, is_bt=True), ((13, -23, 33), (103, -203, 303)))

        sw_30 = bytearray(49)
        sw_30[0] = 0x30
        _pack_triplet(sw_30, 13, 200, -300, 400)
        _pack_triplet(sw_30, 19, -14, 24, -34)
        self.assertEqual(parse_nintendo_imu(sw_30), ((-14, 24, -34), (200, -300, 400)))

        # 3. ControllerNavProcessor select->back, is_cancel_input, sync_held_buttons
        nav = ControllerNavProcessor()
        st_sel = ControllerState(connected=True, buttons=frozenset({"select"}), style="xbox")
        self.assertEqual(nav.poll(st_sel, now_ms=100), ["back"])
        self.assertTrue(ControllerNavProcessor.is_cancel_input("GamepadEast", style="xbox"))
        self.assertTrue(ControllerNavProcessor.is_cancel_input("GamepadSelect", style="playstation"))
        self.assertFalse(ControllerNavProcessor.is_cancel_input("GamepadSouth", style="xbox"))
        self.assertTrue(ControllerNavProcessor.is_cancel_input("GamepadSouth", style="nintendo", nintendo_confirm_east=True))
        self.assertFalse(ControllerNavProcessor.is_cancel_input("GamepadEast", style="nintendo", nintendo_confirm_east=True))
        self.assertTrue(ControllerNavProcessor.is_cancel_input("GamepadEast", style="nintendo", nintendo_confirm_east=False))

        nav.reset()
        held_b = ControllerState(connected=True, buttons=frozenset({"b"}), style="xbox")
        nav.sync_held_buttons(held_b)
        self.assertEqual(nav.poll(held_b, now_ms=200), [])
        self.assertEqual(nav.poll(ControllerState(connected=True, buttons=frozenset(), style="xbox"), now_ms=250), [])
        self.assertEqual(nav.poll(held_b, now_ms=300), ["back"])

        # 4. RadialWheelSelector deadzone, 8 slots, hold->point->release
        wheel = RadialWheelSelector(slot_count=8, deadzone=0.5)
        self.assertEqual(RadialWheelSelector.slot_for_stick(0.2, 0.2), -1)
        dirs = [(0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1)]
        for expected, (rx, ry) in enumerate(dirs):
            self.assertEqual(RadialWheelSelector.slot_for_stick(rx, ry), expected)
        self.assertEqual(wheel.update(True, 0.0, 0.0), -1)
        self.assertEqual(wheel.update(True, 1.0, 1.0), -1)
        self.assertEqual(wheel.update(False, 0.0, 0.0), 1)
        self.assertEqual(wheel.update(False, 0.0, 0.0), -1)

        # 5. Custom radialWheel tokens loaded from theme_tokens.json
        with tempfile.TemporaryDirectory() as td:
            custom_game = Path(td) / "demo"
            import shutil

            shutil.copytree(DEMO_DIR, custom_game)
            (custom_game / "theme_tokens.json").write_text(
                json.dumps(
                    {
                        "radialWheel": {
                            "slotCount": 6,
                            "selectedBorder": "#4da3ff",
                            "deadzone": 0.4,
                        }
                    }
                ),
                encoding="utf-8",
            )
            cm = load_manifest(custom_game, platform="linux", environment="native")
            self.assertEqual(cm.radial_wheel_theme.slot_count, 6)
            self.assertEqual(cm.radial_wheel_theme.selected_border, "#4DA3FF")
            self.assertAlmostEqual(cm.radial_wheel_theme.deadzone, 0.4, places=3)
            tw = RadialWheelSelector.from_theme(cm.radial_wheel_theme)
            self.assertEqual(tw.slot_count, 6)
            self.assertAlmostEqual(tw.deadzone, 0.4, places=3)

    def test_discovery_onboarding_recovery_registry_legacy_and_snapshots(self) -> None:
        import shutil
        import threading
        from psylaunch_core import (
            InstallerCanceledError,
            RegistryConfigDriver,
            SearchEnvironment,
            create_snapshot,
            delete_snapshot,
            discover_game_installs,
            discover_gog_installers,
            display_game_path,
            extract_gog_installer,
            find_extractor_tool,
            has_file_markers,
            list_snapshots,
            restore_snapshot,
            verify_game_edition,
        )

        with tempfile.TemporaryDirectory() as td:
            base = Path(td)
            home = base / "home"
            home.mkdir()

            # 1. Portal host-path display (direct + nested subdir)
            portal_root = Path("/run/user/1000/doc/abc123/MyGame")
            portal_sub = portal_root / "sub/dir"

            def _fake_xattr(p: Path, attr: str) -> bytes:
                if attr == "user.document-portal.host-path" and str(p) == str(portal_root):
                    return b"/home/tester/Games/MyGame\x00"
                raise OSError("missing xattr")

            self.assertEqual(display_game_path(portal_root, xattr_fn=_fake_xattr), "/home/tester/Games/MyGame")
            self.assertEqual(display_game_path(portal_sub, xattr_fn=_fake_xattr), "/home/tester/Games/MyGame/sub/dir")

            # 2. Expanded discovery: glob, maxDepth, skipDirs, $REMOVABLE, registry locators, built-in Steam/GOG labels, case-insensitive markers
            manifest_dir = base / "manifest"
            shutil.copytree(DEMO_DIR, manifest_dir)
            raw_m = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            inst_game_rem = base / "sd" / "DeckGame"
            inst_game_rem.mkdir(parents=True)
            (inst_game_rem / "DATA").mkdir()
            (inst_game_rem / "DATA" / "CORE.PAK").write_bytes(b"case-ok")
            inst_skip = base / "scan" / "node_modules" / "SkipGame"
            inst_skip.mkdir(parents=True)
            (inst_skip / "data").mkdir()
            (inst_skip / "data" / "core.pak").write_bytes(b"skip")
            inst_deep = base / "scan" / "bucket-1" / "DeepGame"
            inst_deep.mkdir(parents=True)
            (inst_deep / "data").mkdir()
            (inst_deep / "data" / "core.pak").write_bytes(b"deep")
            inst_steam = base / "reg" / "SteamCopy"
            inst_steam.mkdir(parents=True)
            (inst_steam / "data").mkdir()
            (inst_steam / "data" / "core.pak").write_bytes(b"steam")
            inst_gog = base / "reg" / "GogCopy"
            inst_gog.mkdir(parents=True)
            (inst_gog / "data").mkdir()
            (inst_gog / "data" / "core.pak").write_bytes(b"gog")
            inst_custom_reg = base / "reg" / "CustomCopy"
            inst_custom_reg.mkdir(parents=True)
            (inst_custom_reg / "data").mkdir()
            (inst_custom_reg / "data" / "core.pak").write_bytes(b"custom")
            (inst_custom_reg / "game.exe").write_bytes(b"exe")

            raw_m["capabilities"]["installer"] = {
                "enabled": True,
                "fileMarkers": ["data/core.pak"],
                "steamAppId": "424242",
                "gogGameIds": ["987654"],
                "gogInstallerPrefix": "setup_demo_",
                "requiredBytes": 50000,
                "scanRemovableMedia": True,
                "runtimes": [
                    {"id": "native", "labelKey": "ui.nav.home"},
                    {"id": "proton", "labelKey": "ui.nav.home"},
                ],
                "locators": [
                    {
                        "source": "native",
                        "paths": [f"{base / 'scan' / 'bucket-*'}", "$REMOVABLE/DeckGame"],
                        "maxDepth": 1,
                        "skipDirs": ["node_modules"],
                        "allowRemovable": True,
                    },
                    {
                        "source": "native",
                        "registry": [
                            {"hive": "HKLM", "key": "SOFTWARE\\Example\\Demo", "value": "Dir", "kind": "path", "view": "registry32"},
                            {"hive": "HKLM", "key": "DemoApp.exe", "kind": "app_paths", "stripFilename": True},
                        ],
                    },
                ],
            }
            raw_m["capabilities"]["snapshots"] = {
                "enabled": True,
                "maxSnapshots": 2,
                "includeLauncherSettings": True,
                "targets": [
                    {"id": "saves", "labelKey": "ui.snapshots.title", "base": "saved_games", "path": "DemoSaves", "optional": True},
                    {"id": "cfg", "labelKey": "ui.snapshots.title", "base": "documents", "path": "demo.ini", "optional": True},
                ],
            }
            raw_m["adapter"] = {"enabled": False}
            (manifest_dir / "launcher.json").write_text(json.dumps(raw_m), encoding="utf-8")
            m = load_manifest(manifest_dir, platform="linux", environment="native")
            self.assertEqual([str(r.value) for r in m.installer_runtimes], ["native", "proton"])

            env = SearchEnvironment(
                home_dir=home,
                platform="linux",
                removable_roots=[base / "sd"],
                registry_values={
                    "HKLM\\SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App 424242\\InstallLocation": str(inst_steam),
                    "HKLM\\SOFTWARE\\GOG.com\\Games\\987654\\path": str(inst_gog),
                    "HKLM\\SOFTWARE\\WOW6432Node\\Example\\Demo\\Dir": str(inst_custom_reg),
                    "HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\DemoApp.exe\\(Default)": f"\"{inst_custom_reg / 'game.exe'}\"",
                },
            )
            found = discover_game_installs(m, env)
            by_path = {str(c.path): c.source for c in found}
            self.assertIn(str(inst_game_rem.resolve()), by_path)
            self.assertIn(str(inst_deep.resolve()), by_path)
            self.assertNotIn(str(inst_skip.resolve()), by_path)
            self.assertEqual(by_path.get(str(inst_steam.resolve())), "steam")
            self.assertEqual(by_path.get(str(inst_gog.resolve())), "gog")
            self.assertIn(str(inst_custom_reg.resolve()), by_path)

            ed = verify_game_edition(inst_game_rem, m)
            self.assertTrue(ed.ready)

            # 3. GOG auto-discovery, bundled tool lookup, low disk space, and cancel
            dl_sub = home / "Downloads" / "gog_pack"
            dl_sub.mkdir(parents=True)
            gog_exe = dl_sub / "setup_demo_1.0.exe"
            gog_exe.write_bytes(b"fake-gog")
            (home / "Desktop").mkdir(parents=True)
            (home / "Documents").mkdir(parents=True)
            installers = discover_gog_installers(m, SearchEnvironment(home_dir=home))
            self.assertEqual(len(installers), 1)
            self.assertEqual(installers[0].installer_exe, gog_exe.resolve())

            app_dir = base / "app"
            tool_bin = app_dir / "tools" / "innoextract"
            tool_bin.parent.mkdir(parents=True)
            tool_bin.write_text("#!/bin/sh\n", encoding="utf-8")
            os.chmod(tool_bin, 0o755)
            found_tool = find_extractor_tool("innoextract", app_dir=app_dir, which_fn=lambda _n: "/usr/bin/innoextract")
            self.assertEqual(found_tool, str(tool_bin))

            with self.assertRaises(RuntimeError):
                extract_gog_installer(
                    gog_exe,
                    m,
                    dest_dir=base / "out_low",
                    free_bytes_fn=lambda _p: 1024,
                    app_dir=app_dir,
                    run_cmd=lambda _cmd: (0, "", ""),
                )

            cancel_ev = threading.Event()
            cancel_ev.set()
            with self.assertRaises(InstallerCanceledError):
                extract_gog_installer(
                    gog_exe,
                    m,
                    dest_dir=base / "out_cancel",
                    cancel_event=cancel_ev,
                    free_bytes_fn=lambda _p: 10**9,
                    app_dir=app_dir,
                    run_cmd=lambda _cmd: (0, "", ""),
                )
            self.assertFalse((base / "out_cancel").exists())

            # 4. JsonStoreDriver corruption recovery vs default strict throw vs future schemaVersion
            bad_json = base / "bad.json"
            bad_json.write_text("{not json", encoding="utf-8")
            with self.assertRaises(ManifestError):
                JsonStoreDriver(bad_json, target_version=1, recover_corrupt=False)
            rec = JsonStoreDriver(bad_json, target_version=1, recover_corrupt=True)
            self.assertTrue(rec.recovered_from_corruption)
            self.assertIsNotNone(rec.corrupt_backup_path)
            self.assertTrue(rec.corrupt_backup_path.is_file())
            self.assertEqual(rec.data, {"schemaVersion": 1})

            future_json = base / "future.json"
            future_json.write_text(json.dumps({"schemaVersion": 99, "settings": {}}), encoding="utf-8")
            with self.assertRaises(ManifestError):
                JsonStoreDriver(future_json, target_version=1, recover_corrupt=True)

            if hasattr(os, "geteuid") and os.geteuid() != 0:
                unreadable_json = base / "unreadable.json"
                unreadable_json.write_text(json.dumps({"schemaVersion": 1, "keep": True}), encoding="utf-8")
                os.chmod(unreadable_json, 0)
                try:
                    with self.assertRaises(OSError):
                        JsonStoreDriver(unreadable_json, target_version=1, recover_corrupt=True)
                finally:
                    os.chmod(unreadable_json, 0o600)
                self.assertEqual(json.loads(unreadable_json.read_text(encoding="utf-8")), {"schemaVersion": 1, "keep": True})
                self.assertEqual(list(base.glob("unreadable.json.corrupt-*")), [])

            # 4b. In-tree symlinked marker and SHA-256 fingerprint files must be rejected
            import hashlib
            sym_game = base / "sym_game"
            sym_game.mkdir()
            real_bin = sym_game / "real.bin"
            real_bin.write_bytes(b"exe")
            sym_marker = sym_game / "GAME.DAT"
            sym_marker.symlink_to(real_bin)
            h_exe = hashlib.sha256(b"exe").hexdigest()
            raw_sym = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_sym["capabilities"]["installer"]["fileMarkers"] = ["GAME.DAT"]
            raw_sym["capabilities"]["installer"]["editions"] = [
                {"id": "sym_ed", "labelKey": "ui.nav.home", "status": "supported", "sha256": {"GAME.DAT": h_exe}}
            ]
            sym_m_dir = base / "sym_manifest"
            shutil.copytree(manifest_dir, sym_m_dir)
            (sym_m_dir / "launcher.json").write_text(json.dumps(raw_sym), encoding="utf-8")
            m_sym = load_manifest(sym_m_dir, platform="linux", environment="native")
            ok_sym, _ = has_file_markers(sym_game, m_sym)
            self.assertFalse(ok_sym)
            self.assertFalse(verify_game_edition(sym_game, m_sym).ready)
            raw_sym["capabilities"]["installer"]["fileMarkers"] = ["real.bin"]
            (sym_m_dir / "launcher.json").write_text(json.dumps(raw_sym), encoding="utf-8")
            m_sym_fp = load_manifest(sym_m_dir, platform="linux", environment="native")
            ed_sym_fp = verify_game_edition(sym_game, m_sym_fp)
            self.assertEqual(ed_sym_fp.status, "unknown")
            self.assertIsNone(ed_sym_fp.edition_id)

            # 5. RegistryConfigDriver, expanded INI bases, LauncherState source preservation, preferredRuntime in launch plan
            reg_path = base / "reg-store.json"
            reg_drv = RegistryConfigDriver(reg_path)
            reg_drv.set_typed("HKCU", "registry32", "Software\\Demo", "Flag", True, "bool_dword")
            reg_drv.set_typed("HKCU", "registry32", "Software\\Demo", "Count", 7, "dword")
            reg_drv.set_typed("HKCU", "registry32", "Software\\Demo", "Name", "Alice", "string")
            reg_drv.save()
            reg_drv2 = RegistryConfigDriver(reg_path)
            self.assertTrue(reg_drv2.get_typed("HKCU", "registry32", "Software\\Demo", "Flag", "bool_dword"))
            self.assertEqual(reg_drv2.get_typed("HKCU", "registry32", "Software\\Demo", "Count", "dword"), 7)
            self.assertEqual(reg_drv2.get_typed("HKCU", "registry32", "Software\\Demo", "Name", "string"), "Alice")
            with self.assertRaises(PermissionError):
                reg_drv2.set_typed("HKLM", "registry32", "Software\\Demo", "X", 1, "dword")

            data_dir = base / "data"
            data_dir.mkdir()
            docs_dir = base / "docs"
            saves_dir = base / "saves"
            docs_dir.mkdir()
            saves_dir.mkdir()
            (saves_dir / "DemoSaves").mkdir()
            (saves_dir / "DemoSaves" / "slot1.sav").write_bytes(b"save-v1")
            (docs_dir / "demo.ini").write_text("[User]\nName=V1\n", encoding="utf-8")

            raw_m2 = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_m2["tabs"].append({
                "id": "regtest",
                "kind": "settings",
                "titleKey": "ui.nav.home",
                "icon": "settings",
                "restoreDefaults": True,
                "sections": [{
                    "id": "regsec",
                    "titleKey": "ui.nav.home",
                    "controls": [
                        {
                            "id": "reg_flag",
                            "type": "toggle",
                            "titleKey": "ui.nav.home",
                            "default": False,
                            "bind": {"driver": "registry", "hive": "HKCU", "view": "registry32", "key": "Software\\Demo", "value": "Flag", "valueType": "bool_dword"},
                        },
                        {
                            "id": "doc_name",
                            "type": "text",
                            "titleKey": "ui.nav.home",
                            "default": "Default",
                            "bind": {"driver": "ini", "base": "documents", "file": "demo.ini", "section": "User", "key": "Name", "format": "string"},
                        },
                    ],
                }],
            })
            (manifest_dir / "launcher.json").write_text(json.dumps(raw_m2), encoding="utf-8")
            m2 = load_manifest(manifest_dir, platform="linux", environment="native")
            session = RuntimeSession(
                m2,
                data_dir,
                inst_steam,
                user_dirs={"documents": docs_dir, "saved_games": saves_dir},
                registry_store_path=data_dir / "registry-store.json",
            )
            session.launcher_state.add_known_install(str(inst_steam), source="steam", label="Steam Copy")
            session.set_game_dir(inst_steam)
            match_ki = next(x for x in session.launcher_state.known_installs if x["path"] == str(inst_steam.resolve()))
            self.assertEqual(match_ki["source"], "steam")
            self.assertEqual(match_ki["label"], "Steam Copy")
            session.set_value("reg_flag", True)
            self.assertTrue(session.get_value("reg_flag"))
            self.assertEqual(session.get_value("doc_name"), "V1")
            session.set_value("doc_name", "V2")
            self.assertEqual(session.get_value("doc_name"), "V2")
            session.restore_tab_defaults("regtest")
            self.assertFalse(session.get_value("reg_flag"))
            self.assertEqual(session.get_value("doc_name"), "Default")

            # 6. Snapshots: create, list, tamper rejection, restore (dir + single file), prune, delete
            snap1 = session.create_snapshot("first")
            time.sleep(0.05)
            (saves_dir / "DemoSaves" / "slot1.sav").write_bytes(b"save-v2")
            (docs_dir / "demo.ini").write_text("[User]\nName=Mutated\n", encoding="utf-8")
            snap2 = session.create_snapshot("second")
            time.sleep(0.05)
            snap3 = session.create_snapshot("third")
            snaps = session.list_snapshots()
            self.assertEqual(len(snaps), 2)
            self.assertNotIn(snap1.id, [s.id for s in snaps])
            self.assertEqual(snaps[0].id, snap3.id)

            # Restore snap2 brings back save-v2 and Name=Mutated
            (saves_dir / "DemoSaves" / "slot1.sav").write_bytes(b"save-v3")
            (docs_dir / "demo.ini").write_text("[User]\nName=After\n", encoding="utf-8")
            session.restore_snapshot(snap2.id)
            self.assertEqual((saves_dir / "DemoSaves" / "slot1.sav").read_bytes(), b"save-v2")
            self.assertEqual(session.get_value("doc_name"), "Mutated")

            # Tamper check
            saved_copy = data_dir / "snapshots" / snap2.id / "files" / "saves" / "slot1.sav"
            saved_copy.write_bytes(b"corrupted")
            with self.assertRaises(ManifestError):
                session.restore_snapshot(snap2.id)

            # Symlink tampering inside snapshot files dir and metadata file must be rejected
            s3_dir = data_dir / "snapshots" / snap3.id
            s3_saves = s3_dir / "files" / "saves"
            shutil.rmtree(s3_saves)
            s3_saves.symlink_to(saves_dir / "DemoSaves")
            with self.assertRaises(ManifestError):
                session.restore_snapshot(snap3.id)
            s3_saves.unlink()
            s3_meta_ext = base / "ext_snapshot.json"
            s3_meta = s3_dir / "snapshot.json"
            shutil.copy2(s3_meta, s3_meta_ext)
            s3_meta.unlink()
            s3_meta.symlink_to(s3_meta_ext)
            with self.assertRaises(ManifestError):
                session.restore_snapshot(snap3.id)

            # Traversal rejection + delete
            with self.assertRaises(ManifestError):
                restore_snapshot(data_dir, "../escape", session.resolve_base_dir)
            self.assertTrue(delete_snapshot(data_dir, snap3.id))
            self.assertEqual(len(list_snapshots(data_dir)), 1)

            # 7. One-time import_legacy_config hook (deferred until gameDir ready) + preferredRuntime payload
            adapter_py = base / "legacy_adapter.py"
            adapter_py.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                "hook = req.get('hook')\n"
                "if hook == 'import_legacy_config':\n"
                "    gr = bool((req.get('payload') or {}).get('gameReady'))\n"
                "    if not gr:\n"
                "        print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'deferUntilGameDir': True}}))\n"
                "    else:\n"
                "        print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'settings': {'reg_flag': True}, 'message': 'Legacy OK'}}))\n"
                "elif hook == 'build_launch_plan':\n"
                "    rt = (req.get('payload') or {}).get('runtime', '')\n"
                "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': '/bin/echo', 'args': [rt]}}))\n"
                "else:\n"
                "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {}}))\n",
                encoding="utf-8",
            )
            runner = GameAdapterRunner(
                [sys.executable, str(adapter_py)],
                manifest_dir=base,
                platform="linux",
                environment="native",
                supported_hooks=frozenset({"import_legacy_config", "build_launch_plan"}),
            )
            leg_data = base / "leg_data"
            leg_data.mkdir()
            empty_game = base / "empty_game"
            empty_game.mkdir()
            leg_sess = RuntimeSession(m2, leg_data, empty_game, adapter_runner=runner)
            self.assertFalse(leg_sess.launcher_state.legacy_config_imported)
            self.assertFalse(leg_sess.legacy_config_imported_this_session)
            leg_sess.set_game_dir(inst_steam)
            self.assertTrue(leg_sess.launcher_state.legacy_config_imported)
            self.assertTrue(leg_sess.legacy_config_imported_this_session)
            self.assertEqual(leg_sess.legacy_import_message, "Legacy OK")
            self.assertTrue(leg_sess.get_value("reg_flag"))
            leg_sess.set_value("reg_flag", False)
            self.assertFalse(leg_sess.import_legacy_config_if_needed())
            self.assertFalse(leg_sess.get_value("reg_flag"))
            leg_sess.launcher_state.set_preferred_runtime("proton")
            plan = leg_sess.assemble_launch_plan(runner)
            self.assertEqual(plan.args, ["proton"])

            # Disabled snapshots capability must reject create_snapshot
            raw_no_snap = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_no_snap["capabilities"]["snapshots"]["enabled"] = False
            no_snap_dir = base / "no_snap_manifest"
            shutil.copytree(manifest_dir, no_snap_dir)
            (no_snap_dir / "launcher.json").write_text(json.dumps(raw_no_snap), encoding="utf-8")
            m_no_snap = load_manifest(no_snap_dir, platform="linux", environment="native")
            with self.assertRaises(ManifestError):
                create_snapshot(m_no_snap, base / "no_snap_data", session.resolve_base_dir)

            sym_data = base / "sym_data"
            sym_data.mkdir()
            (sym_data / "snapshots").symlink_to(data_dir / "snapshots")
            self.assertEqual(list_snapshots(sym_data), [])
            with self.assertRaises(ManifestError):
                create_snapshot(m2, sym_data, session.resolve_base_dir)
            with self.assertRaises(ManifestError):
                delete_snapshot(sym_data, snap2.id)
            with self.assertRaises(ManifestError):
                restore_snapshot(sym_data, snap2.id, session.resolve_base_dir)

            # Unsafe target id must be rejected before staging
            raw_bad_tid = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_bad_tid["capabilities"]["snapshots"]["targets"] = [
                {"id": "../escape", "labelKey": "ui.snapshots.title", "base": "documents", "path": "demo.ini", "optional": True}
            ]
            bad_tid_dir = base / "bad_tid_manifest"
            shutil.copytree(manifest_dir, bad_tid_dir)
            (bad_tid_dir / "launcher.json").write_text(json.dumps(raw_bad_tid), encoding="utf-8")
            m_bad_tid = load_manifest(bad_tid_dir, platform="linux", environment="native")
            with self.assertRaises(ManifestError):
                create_snapshot(m_bad_tid, base / "bad_tid_data", session.resolve_base_dir)

            # HKLM legacy import failure must not abort startup or mark import complete
            raw_hklm = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_hklm["tabs"][-1]["sections"][0]["controls"][0]["bind"]["hive"] = "HKLM"
            hklm_dir = base / "hklm_manifest"
            shutil.copytree(manifest_dir, hklm_dir)
            (hklm_dir / "launcher.json").write_text(json.dumps(raw_hklm), encoding="utf-8")
            m_hklm = load_manifest(hklm_dir, platform="linux", environment="native")
            hklm_data = base / "hklm_data"
            hklm_data.mkdir()
            hklm_sess = RuntimeSession(m_hklm, hklm_data, inst_steam, adapter_runner=runner)
            self.assertFalse(hklm_sess.launcher_state.legacy_config_imported)
            self.assertFalse(hklm_sess.legacy_config_imported_this_session)

            # Unwritable INI file during legacy import must not abort startup or mark import complete
            if hasattr(os, "geteuid") and os.geteuid() != 0:
                ro_docs = base / "ro_docs"
                ro_docs.mkdir()
                ro_ini = ro_docs / "demo.ini"
                ro_ini.write_text("[User]\nName=Locked\n", encoding="utf-8")
                os.chmod(ro_ini, 0o444)
                os.chmod(ro_docs, 0o555)
                ro_adapter = base / "ro_ini_adapter.py"
                ro_adapter.write_text(
                    "import json, sys\n"
                    "req = json.loads(sys.stdin.read())\n"
                    "if req.get('hook') == 'import_legacy_config':\n"
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'settings': {'doc_name': 'Updated'}}}))\n"
                    "else:\n"
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {}}))\n",
                    encoding="utf-8",
                )
                ro_runner = GameAdapterRunner(
                    [sys.executable, str(ro_adapter)],
                    manifest_dir=base,
                    platform="linux",
                    environment="native",
                    supported_hooks=frozenset({"import_legacy_config"}),
                )
                ro_data = base / "ro_data"
                ro_data.mkdir()
                try:
                    ro_sess = RuntimeSession(
                        m2,
                        ro_data,
                        inst_steam,
                        user_dirs={"documents": ro_docs, "saved_games": saves_dir},
                        adapter_runner=ro_runner,
                    )
                    self.assertFalse(ro_sess.launcher_state.legacy_config_imported)
                    self.assertFalse(ro_sess.legacy_config_imported_this_session)
                finally:
                    os.chmod(ro_docs, 0o755)
                    os.chmod(ro_ini, 0o644)

    def test_mod_manager_and_staged_addon_installer(self) -> None:
        import shutil
        import zipfile
        from psylaunch_core import (
            ModPackageInfo,
            compute_mod_conflicts,
            discover_mods,
            import_mod_zip,
            install_staged_addon,
            is_multiplayer_launch_mode,
            is_safe_mod_thumbnail,
            is_unsafe_relative_path,
            list_installed_addons,
            merge_discovered_mods,
            recover_interrupted_addon,
            remove_staged_addon,
            restore_suspended_mods,
            suspend_mods_for_mp,
        )

        self.assertTrue(is_multiplayer_launch_mode("multiplayer_host"))
        self.assertTrue(is_multiplayer_launch_mode("multiplayer_join"))
        self.assertFalse(is_multiplayer_launch_mode("default"))

        with tempfile.TemporaryDirectory() as td:
            base = Path(td)
            manifest_dir = base / "manifest"
            shutil.copytree(DEMO_DIR, manifest_dir)
            raw_m = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
            raw_m["capabilities"]["mods"] = {
                "enabled": True,
                "supportsLoadOrder": True,
                "modsDir": "mods",
                "allowZipImport": True,
                "suspendInMultiplayer": True,
                "maxZipBytes": 2 * 1024 * 1024,
            }
            (manifest_dir / "launcher.json").write_text(json.dumps(raw_m), encoding="utf-8")
            m = load_manifest(manifest_dir, platform="linux", environment="native")

            game_dir = base / "game"
            data_dir = base / "data"
            game_dir.mkdir()
            data_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"orig")
            (game_dir / "cfg").mkdir()
            (game_dir / "cfg" / "base.ini").write_text("orig=1\n", encoding="utf-8")

            # Disabled allowZipImport rejects import
            raw_no_zip = json.loads(json.dumps(raw_m))
            raw_no_zip["capabilities"]["mods"]["allowZipImport"] = False
            no_zip_dir = base / "no_zip_manifest"
            shutil.copytree(manifest_dir, no_zip_dir)
            (no_zip_dir / "launcher.json").write_text(json.dumps(raw_no_zip), encoding="utf-8")
            m_no_zip = load_manifest(no_zip_dir, platform="linux", environment="native")

            # Create valid zip with single-root wrapper, mod.json, thumbnail, and payload
            good_zip = base / "good_mod.zip"
            with zipfile.ZipFile(good_zip, "w", compression=zipfile.ZIP_DEFLATED) as zf:
                zf.writestr("Wrapper/mod.json", json.dumps({
                    "id": "alpha",
                    "name": "Alpha Pack",
                    "version": "1.2.0",
                    "author": "Tester",
                    "description": "High-res textures",
                    "thumbnail": "thumb.png",
                }))
                zf.writestr("Wrapper/thumb.png", b"\x89PNG\r\n\x1a\n")
                zf.writestr("Wrapper/assets/tex.bin", b"A" * 64)
                zf.writestr("Wrapper/assets/shared.bin", b"alpha")

            with self.assertRaises(ManifestError):
                import_mod_zip(good_zip, game_dir, m_no_zip)

            # Low disk space rejected
            with self.assertRaises(ManifestError):
                import_mod_zip(good_zip, game_dir, m, available_bytes_override=10)

            imp = import_mod_zip(good_zip, game_dir, m, available_bytes_override=10_000_000)
            self.assertEqual(imp.mod.id, "alpha")
            self.assertEqual(imp.mod.name, "Alpha Pack")
            self.assertEqual(imp.mod.version, "1.2.0")
            merged = merge_discovered_mods(["keep-me", "alpha"], [imp.mod])
            self.assertEqual([x["id"] for x in merged], ["keep-me", "alpha"])
            self.assertTrue(merged[0]["enabled"])
            self.assertIsNotNone(imp.mod.thumbnail_path)
            self.assertTrue(is_safe_mod_thumbnail(imp.mod.thumbnail_path, game_dir, m))
            self.assertFalse(is_safe_mod_thumbnail(base / "outside.png", game_dir, m))

            # Duplicate install rejected
            with self.assertRaises(ManifestError):
                import_mod_zip(good_zip, game_dir, m, available_bytes_override=10_000_000)

            # Bad zips: traversal, reserved device name, encrypted, symlink, duplicate
            bad_trav = base / "trav.zip"
            with zipfile.ZipFile(bad_trav, "w") as zf:
                zf.writestr("../escape.txt", b"x")
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_trav, game_dir, m, available_bytes_override=10_000_000)

            bad_res = base / "res.zip"
            with zipfile.ZipFile(bad_res, "w") as zf:
                zf.writestr("CON.txt", b"x")
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_res, game_dir, m, available_bytes_override=10_000_000)

            bad_sym = base / "sym.zip"
            with zipfile.ZipFile(bad_sym, "w") as zf:
                zi = zipfile.ZipInfo("link.txt")
                zi.external_attr = (0o120777 << 16)
                zf.writestr(zi, b"/etc/passwd")
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_sym, game_dir, m, available_bytes_override=10_000_000)

            bad_dup = base / "dup.zip"
            with zipfile.ZipFile(bad_dup, "w") as zf:
                zf.writestr("a.bin", b"1")
                zf.writestr("A.bin", b"2")
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_dup, game_dir, m, available_bytes_override=10_000_000)

            bad_enc = base / "enc.zip"
            with zipfile.ZipFile(bad_enc, "w") as zf:
                zf.writestr("secret.bin", b"x")
            raw_enc = bytearray(bad_enc.read_bytes())
            raw_enc[6] |= 0x01
            cd_idx = raw_enc.index(b"PK\x01\x02")
            raw_enc[cd_idx + 8] |= 0x01
            bad_enc.write_bytes(bytes(raw_enc))
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_enc, game_dir, m, available_bytes_override=10_000_000)

            # Discover mods ignores symlinked mod directory and computes conflicts
            outside = base / "outside_mod"
            outside.mkdir()
            (outside / "x.bin").write_bytes(b"ext")
            (game_dir / "mods" / "symmod").symlink_to(outside)
            found = discover_mods(game_dir, m)
            self.assertEqual([x.id for x in found], ["alpha"])

            conflicts = compute_mod_conflicts([
                ModPackageInfo(id="alpha", name="Alpha", rel_files=("Assets/shared.bin", "only_a.bin"), enabled=True),
                ModPackageInfo(id="beta", name="Beta", rel_files=("assets/shared.bin", "only_b.bin"), enabled=True),
                ModPackageInfo(id="gamma", name="Gamma", rel_files=("assets/shared.bin",), enabled=False),
            ])
            self.assertEqual(conflicts["alpha"].winning_count, 1)
            self.assertEqual(conflicts["alpha"].overridden_count, 0)
            self.assertEqual(conflicts["beta"].overridden_count, 1)
            self.assertEqual(conflicts["beta"].overridden_by, {"assets/shared.bin": "alpha"})
            self.assertEqual(conflicts["gamma"].overridden_count, 0)

            # Unsafe modsDir rejected
            raw_bad_dir = json.loads(json.dumps(raw_m))
            raw_bad_dir["capabilities"]["mods"]["modsDir"] = "../escape"
            bad_dir_m = base / "bad_dir_manifest"
            shutil.copytree(manifest_dir, bad_dir_m)
            (bad_dir_m / "launcher.json").write_text(json.dumps(raw_bad_dir), encoding="utf-8")
            m_bad_dir = load_manifest(bad_dir_m, platform="linux", environment="native")
            with self.assertRaises(ManifestError):
                discover_mods(game_dir, m_bad_dir)

            # MP mod suspension and crash-safe restore
            session = RuntimeSession(m, data_dir, game_dir)
            session.set_value("mod_order", [
                {"id": "alpha", "name": "Alpha", "enabled": True},
                {"id": "beta", "name": "Beta", "enabled": False},
            ])
            susp = suspend_mods_for_mp(session)
            self.assertEqual(susp.suspended_count, 1)
            self.assertTrue((data_dir / "mp-mod-suspension.json").is_file())
            self.assertFalse(session.get_value("mod_order")[0]["enabled"])
            # Cannot restore while game is running
            r_busy = restore_suspended_mods(session, is_game_running=True)
            self.assertEqual(r_busy.restored_count, 0)
            self.assertTrue((data_dir / "mp-mod-suspension.json").is_file())
            # Restores and removes state file when idle
            r_ok = restore_suspended_mods(session, is_game_running=False)
            self.assertEqual(r_ok.restored_count, 1)
            self.assertFalse((data_dir / "mp-mod-suspension.json").exists())
            vals = session.get_value("mod_order")
            self.assertTrue(vals[0]["enabled"])
            self.assertFalse(vals[1]["enabled"])

            # Staged add-on installer: install, conflict, list, corrupt backup, remove, recovery
            src1 = base / "addon1"
            (src1 / "cfg").mkdir(parents=True)
            (src1 / "cfg" / "base.ini").write_text("modded=2\n", encoding="utf-8")
            (src1 / "newdir").mkdir()
            (src1 / "newdir" / "extra.dat").write_bytes(b"extra")

            with self.assertRaises(ManifestError):
                install_staged_addon("addon-1", "1.0", src1, game_dir, data_dir, available_bytes_override=1)

            res1 = install_staged_addon("addon-1", "1.0", src1, game_dir, data_dir, available_bytes_override=10_000_000)
            self.assertEqual(res1.file_count, 2)
            self.assertEqual((game_dir / "cfg" / "base.ini").read_text(encoding="utf-8"), "modded=2\n")
            self.assertEqual(len(list_installed_addons(data_dir)), 1)

            # Conflict rejected
            src2 = base / "addon2"
            (src2 / "CFG").mkdir(parents=True)
            (src2 / "CFG" / "BASE.INI").write_text("other=3\n", encoding="utf-8")
            with self.assertRaises(ManifestError):
                install_staged_addon("addon-2", "1.0", src2, game_dir, data_dir, available_bytes_override=10_000_000)

            # Corrupt backup rejects removal cleanly
            bak_ini = data_dir / "addons" / "installed" / "addon-1" / "backups" / "cfg" / "base.ini"
            orig_bak = bak_ini.read_bytes()
            bak_ini.write_bytes(b"tampered")
            with self.assertRaises(ManifestError):
                remove_staged_addon("addon-1", game_dir, data_dir)
            bak_ini.write_bytes(orig_bak)
            # Clear leftover removing journal before testing clean recovery
            jpath = data_dir / "addons" / "journal.json"
            self.assertTrue(jpath.is_file())
            rec_res = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_res)
            self.assertEqual((game_dir / "cfg" / "base.ini").read_text(encoding="utf-8"), "orig=1\n")
            self.assertFalse((game_dir / "newdir" / "extra.dat").exists())
            self.assertFalse(jpath.exists())
            self.assertEqual(list_installed_addons(data_dir), [])

            # Re-install, test strict fileCount mismatch rejection, then remove cleanly
            install_staged_addon("addon-1", "1.0", src1, game_dir, data_dir, available_bytes_override=10_000_000)
            meta_file = data_dir / "addons" / "installed" / "addon-1" / "manifest.json"
            mdoc = json.loads(meta_file.read_text(encoding="utf-8"))
            mdoc["fileCount"] = 99
            meta_file.write_text(json.dumps(mdoc), encoding="utf-8")
            with self.assertRaises(ManifestError):
                remove_staged_addon("addon-1", game_dir, data_dir)
            mdoc["fileCount"] = 2
            meta_file.write_text(json.dumps(mdoc), encoding="utf-8")
            rem = remove_staged_addon("addon-1", game_dir, data_dir)
            self.assertEqual(rem.recovered_count, 2)
            self.assertEqual((game_dir / "cfg" / "base.ini").read_text(encoding="utf-8"), "orig=1\n")

            # ZIP64 extra-field marker (0x0001) rejected even when 32-bit sizes are small
            bad_z64 = base / "zip64_extra.zip"
            with zipfile.ZipFile(bad_z64, "w") as zf:
                zi = zipfile.ZipInfo("tiny.bin")
                zi.extra = b"\x01\x00\x08\x00" + (b"\x00" * 8)
                zf.writestr(zi, b"ok")
            with self.assertRaises(ManifestError):
                import_mod_zip(bad_z64, game_dir, m, available_bytes_override=10_000_000)

            # showConflicts-only ordered_list on a non-mods tab/id/bind is suspended for MP
            raw_sc = json.loads(json.dumps(raw_m))
            for tab in raw_sc["tabs"]:
                if tab["id"] == "display":
                    tab["sections"][0]["controls"].append({
                        "id": "extra_order",
                        "type": "ordered_list",
                        "titleKey": "control.mod_order.title",
                        "bind": {"driver": "launcher_json", "key": "custom.extraOrder"},
                        "showConflicts": True,
                        "detailsPane": False,
                    })
                    break
            sc_dir = base / "sc_manifest"
            shutil.copytree(manifest_dir, sc_dir)
            (sc_dir / "launcher.json").write_text(json.dumps(raw_sc), encoding="utf-8")
            m_sc = load_manifest(sc_dir, platform="linux", environment="native")
            sc_data = base / "sc_data"
            sc_data.mkdir()
            sc_session = RuntimeSession(m_sc, sc_data, game_dir)
            sc_session.set_value("extra_order", [{"id": "x1", "name": "X1", "enabled": True}], save=True)
            sc_susp = suspend_mods_for_mp(sc_session)
            self.assertEqual(sc_susp.suspended_count, 1)
            self.assertIn("extra_order", sc_susp.control_ids)
            self.assertFalse(sc_session.get_value("extra_order")[0]["enabled"])
            sc_rest = restore_suspended_mods(sc_session, is_game_running=False)
            self.assertEqual(sc_rest.restored_count, 1)
            self.assertTrue(sc_session.get_value("extra_order")[0]["enabled"])

            # Rollback failure retains mp-mod-suspension.json for startup recovery
            class _FailSetSession:
                def __init__(self, inner: RuntimeSession) -> None:
                    self._inner = inner
                    self.manifest = inner.manifest
                    self.data_dir = inner.data_dir
                    self.game_dir = inner.game_dir

                def get_value(self, cid: str) -> Any:
                    return self._inner.get_value(cid)

                def set_value(self, cid: str, val: Any, save: bool = True) -> None:
                    raise OSError("simulated disk failure")

            rb_data = base / "rb_data"
            rb_data.mkdir()
            rb_session = RuntimeSession(m, rb_data, game_dir)
            rb_session.set_value("mod_order", [{"id": "alpha", "name": "Alpha", "enabled": True}], save=True)
            with self.assertRaises(OSError):
                suspend_mods_for_mp(_FailSetSession(rb_session))
            self.assertTrue((rb_data / "mp-mod-suspension.json").is_file())

            # phase="restored" journal clears cleanly even if addon_dir was already removed
            (data_dir / "addons").mkdir(parents=True, exist_ok=True)
            jpath.write_text(
                json.dumps({
                    "id": "gone-addon",
                    "version": "1.0",
                    "phase": "restored",
                    "fileCount": 1,
                    "totalBytes": 4,
                    "entries": [{
                        "relPath": "cfg/base.ini",
                        "existedBefore": True,
                        "originalSha256": "0" * 64,
                        "installedSha256": "1" * 64,
                        "size": 4,
                    }],
                }),
                encoding="utf-8",
            )
            rec_done = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_done)
            self.assertEqual(rec_done.recovered_count, 0)
            self.assertFalse(jpath.exists())

            # restore_suspended_mods fails and preserves state file when control or recorded mod entry is missing
            miss_data = base / "miss_data"
            miss_data.mkdir()
            miss_session = RuntimeSession(m, miss_data, game_dir)
            miss_session.set_value("mod_order", [{"id": "only", "name": "Only", "enabled": False}], save=True)
            mp_file = miss_data / "mp-mod-suspension.json"
            mp_file.write_text(json.dumps({"version": 1, "controls": {"mod_order": ["missing-id"]}}), encoding="utf-8")
            with self.assertRaises(ManifestError):
                restore_suspended_mods(miss_session, is_game_running=False)
            self.assertTrue(mp_file.is_file())
            mp_file.write_text(json.dumps({"version": 1, "controls": {"nonexistent_ctrl": ["a"]}}), encoding="utf-8")
            with self.assertRaises(ManifestError):
                restore_suspended_mods(miss_session, is_game_running=False)
            self.assertTrue(mp_file.is_file())

            # remove_staged_addon rejects externally modified destination file and preserves journal + addon_dir + file
            install_staged_addon("addon-1", "1.0", src1, game_dir, data_dir, available_bytes_override=10_000_000)
            dest_ini = game_dir / "cfg" / "base.ini"
            dest_ini.write_text("user-edited=9\n", encoding="utf-8")
            with self.assertRaises(ManifestError):
                remove_staged_addon("addon-1", game_dir, data_dir)
            self.assertEqual(dest_ini.read_text(encoding="utf-8"), "user-edited=9\n")
            self.assertTrue(jpath.is_file())
            self.assertTrue((data_dir / "addons" / "installed" / "addon-1").is_dir())
            # Restore expected installed content so recovery completes cleanly
            dest_ini.write_text("modded=2\n", encoding="utf-8")
            rec_ext = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_ext)
            self.assertEqual(dest_ini.read_text(encoding="utf-8"), "orig=1\n")
            self.assertFalse(jpath.exists())

            # phase="preparing" cleans orphaned addon_dir without modifying game_dir
            prep_dir = data_dir / "addons" / "installed" / "prep-orphan"
            prep_dir.mkdir(parents=True)
            (prep_dir / "partial.bak").write_bytes(b"tmp")
            jpath.write_text(
                json.dumps({
                    "id": "prep-orphan",
                    "version": "1.0",
                    "phase": "preparing",
                    "fileCount": 1,
                    "totalBytes": 4,
                    "entries": [{
                        "relPath": "cfg/base.ini",
                        "existedBefore": True,
                        "originalSha256": "0" * 64,
                        "installedSha256": "1" * 64,
                        "size": 4,
                    }],
                }),
                encoding="utf-8",
            )
            rec_prep = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_prep)
            self.assertEqual(rec_prep.recovered_count, 0)
            self.assertFalse(prep_dir.exists())
            self.assertFalse(jpath.exists())
            self.assertEqual(dest_ini.read_text(encoding="utf-8"), "orig=1\n")

            # NTFS alternate data stream colon rejected in every segment
            self.assertTrue(is_unsafe_relative_path("config.ini:payload"))
            self.assertTrue(is_unsafe_relative_path("sub/data.txt:stream"))

            # phase="committed" and phase="installing" with valid manifest keep addon_dir and game_dir intact
            install_staged_addon("addon-commit", "1.0", src1, game_dir, data_dir, available_bytes_override=10_000_000)
            commit_dir = data_dir / "addons" / "installed" / "addon-commit"
            commit_meta = json.loads((commit_dir / "manifest.json").read_text(encoding="utf-8"))
            commit_jdoc = dict(commit_meta)
            commit_jdoc["phase"] = "committed"
            jpath.write_text(json.dumps(commit_jdoc), encoding="utf-8")
            rec_c = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_c)
            self.assertEqual(rec_c.recovered_count, 0)
            self.assertTrue(commit_dir.is_dir())
            self.assertFalse(jpath.exists())
            self.assertEqual(dest_ini.read_text(encoding="utf-8"), "modded=2\n")

            inst_jdoc = dict(commit_meta)
            inst_jdoc["phase"] = "installing"
            jpath.write_text(json.dumps(inst_jdoc), encoding="utf-8")
            rec_i = recover_interrupted_addon(data_dir, game_dir)
            self.assertIsNotNone(rec_i)
            self.assertEqual(rec_i.recovered_count, 0)
            self.assertTrue(commit_dir.is_dir())
            self.assertFalse(jpath.exists())
            self.assertEqual(dest_ini.read_text(encoding="utf-8"), "modded=2\n")

            # list_installed_addons fails closed if addons/installed cannot be enumerated
            bad_data = base / "bad_inst_data"
            (bad_data / "addons").mkdir(parents=True)
            (bad_data / "addons" / "installed").write_text("not-a-dir", encoding="utf-8")
            with self.assertRaises(ManifestError):
                list_installed_addons(bad_data)

            # Non-hidden installed add-on dir missing manifest.json fails closed
            miss_meta_data = base / "miss_meta_data"
            (miss_meta_data / "addons" / "installed" / "orphan-no-manifest").mkdir(parents=True)
            with self.assertRaises(ManifestError):
                list_installed_addons(miss_meta_data)

    def test_wave3d2_controller_and_networking(self) -> None:
        import socket
        import threading
        from psylaunch_core import (
            LanBeaconScanner,
            PSYNET_MAX_ROOMS,
            PsyNetClient,
            build_sdl_gamecontroller_config,
            build_ui_tree,
            check_udp_port_available,
            choose_preferred_controller,
            error_key_for_code,
            is_steam_virtual_pad,
            merge_sdl_gamecontroller_config,
            parse_lan_beacon,
            parse_server_packet,
            probe_udp_host,
        )

        # 1. Controller helpers & SDL_GAMECONTROLLERCONFIG
        self.assertTrue(is_steam_virtual_pad("Steam Virtual Gamepad", 0x28DE))
        self.assertTrue(is_steam_virtual_pad("Generic Valve Pad", 0))
        self.assertFalse(is_steam_virtual_pad("DualSense Wireless Controller", 0x054C))
        self.assertEqual(choose_preferred_controller([]), ("none", ""))
        self.assertEqual(
            choose_preferred_controller([("Steam Virtual Gamepad", 0x28DE)]),
            ("xbox", "Steam Virtual Gamepad"),
        )
        self.assertEqual(
            choose_preferred_controller([("Steam Virtual Gamepad", 0x28DE), ("DualSense Wireless Controller", 0x054C)]),
            ("playstation", "DualSense Wireless Controller"),
        )
        self.assertEqual(
            choose_preferred_controller([("Steam Deck", 0x28DE), ("Pro Controller", 0x057E)]),
            ("nintendo", "Pro Controller"),
        )

        cfg_norm = build_sdl_gamecontroller_config(swap_abxy=False)
        cfg_swap = build_sdl_gamecontroller_config(swap_abxy=True)
        self.assertIn("a:b1,b:b0", cfg_norm)
        self.assertIn("b:b1,a:b0", cfg_swap)
        merged = merge_sdl_gamecontroller_config(
            "030000004C050000E60C000011010000,Custom DualSense,a:b1,b:b0,\n",
            cfg_norm,
        )
        lines = [ln for ln in merged.splitlines() if ln.strip()]
        ds_lines = [ln for ln in lines if ln.lower().startswith("030000004c050000e60c000011010000,")]
        self.assertEqual(len(ds_lines), 1)
        self.assertIn("Custom DualSense", ds_lines[0])
        self.assertEqual(len(lines), 5)

        # assemble_launch_plan injects & merges SDL_GAMECONTROLLERCONFIG respecting sdlSwapAbxySetting
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            game = root / "game"
            data = root / "data"
            m_dir = root / "manifest"
            for d in (game, data, m_dir):
                d.mkdir()
            for fname in ("launcher.json", "strings.json", "hosting-options.json"):
                (m_dir / fname).write_text((DEMO_DIR / fname).read_text(encoding="utf-8"), encoding="utf-8")
            m_doc = json.loads((m_dir / "launcher.json").read_text(encoding="utf-8"))
            m_doc["capabilities"]["controller"] = {
                "enabled": True,
                "injectSdlGamecontrollerConfig": True,
                "sdlSwapAbxySetting": "vsync",
            }
            (m_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            manifest = load_manifest(m_dir, platform="linux", environment="native")
            sess = RuntimeSession(manifest, data, game)
            sess.set_value("vsync", True, save=False)
            adapter_script = root / "sdl_adapter.py"
            adapter_script.write_text(
                "import json, sys\n"
                "req = json.loads(sys.stdin.read())\n"
                "if req['hook'] == 'build_launch_plan':\n"
                "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {\n"
                "        'executable': 'game.bin', 'args': [],\n"
                "        'env': {'SDL_GAMECONTROLLERCONFIG': '030000004c050000e60c000011010000,AdapterPad,a:b0,b:b1,'}\n"
                "    }}))\n"
                "else:\n"
                "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {}}))\n",
                encoding="utf-8",
            )
            runner = GameAdapterRunner([sys.executable, str(adapter_script)], root)
            plan = sess.assemble_launch_plan(runner)
            sdl_env = plan.env.get("SDL_GAMECONTROLLERCONFIG", "")
            self.assertIn("AdapterPad", sdl_env)
            self.assertIn("b:b1,a:b0", sdl_env)
            self.assertEqual(
                len([ln for ln in sdl_env.splitlines() if ln.lower().startswith("030000004c050000e60c000011010000,")]),
                1,
            )

            # showLanAddress + tab.kind == "multiplayer" UI tree check
            m_doc["tabs"][-1]["kind"] = "multiplayer"
            (m_dir / "launcher.json").write_text(json.dumps(m_doc), encoding="utf-8")
            h_doc = json.loads((m_dir / "hosting-options.json").read_text(encoding="utf-8"))
            h_doc.setdefault("sessionFields", {})["showLanAddress"] = True
            (m_dir / "hosting-options.json").write_text(json.dumps(h_doc), encoding="utf-8")
            m_mp = load_manifest(m_dir, platform="linux", environment="native")
            s_mp = RuntimeSession(m_mp, data, game)
            tree = build_ui_tree(s_mp, theme="light")
            mp_tab = tree["tabs"][-1]
            self.assertEqual(mp_tab["kind"], "multiplayer")
            self.assertEqual(mp_tab["sections"][0]["id"], "browser")
            all_ids = [c["id"] for sec in mp_tab["sections"] for c in sec["controls"]]
            self.assertIn("hosting_save_slot", all_ids)
            self.assertIn("hosting_lan_ip", all_ids)
            self.assertGreater(all_ids.index("hosting_lan_ip"), all_ids.index("hosting_save_slot"))
            lan_ctrl = next(c for sec in mp_tab["sections"] for c in sec["controls"] if c["id"] == "hosting_lan_ip")
            self.assertEqual(lan_ctrl["type"], "info_row")
            self.assertEqual(lan_ctrl["value"], "<LAN_IP>")
            vis_orders = [c["tabOrder"] for sec in mp_tab["sections"] for c in sec["controls"] if c["visible"]]
            hid_orders = [c["tabOrder"] for sec in mp_tab["sections"] for c in sec["controls"] if not c["visible"]]
            self.assertEqual(vis_orders, list(range(len(vis_orders))))
            self.assertTrue(all(o == -1 for o in hid_orders))

        # 2. Packet parsing and error codes
        self.assertEqual(error_key_for_code("not_found"), "ui.psynet.room_not_found")
        self.assertEqual(error_key_for_code("wrong_game"), "ui.psynet.wrong_game")

        pong_pkt = parse_server_packet("PSYRELAY1|PONG|3|7|Relay Alpha|Welcome")
        self.assertEqual(pong_pkt["kind"], "PONG")
        self.assertEqual(pong_pkt["public_rooms"], 3)
        self.assertEqual(pong_pkt["total_rooms"], 7)
        self.assertEqual(pong_pkt["server_name"], "Relay Alpha")
        self.assertEqual(pong_pkt["motd"], "Welcome")
        self.assertEqual(parse_server_packet("PSYRELAY1|PONG|1|2")["server_name"], "")
        self.assertEqual(parse_server_packet("PSYRELAY1|PONG|bad|2")["kind"], "INVALID")

        room_pkt = parse_server_packet("PSYRELAY1|ROOM|ABCD|demo|2|3|8|1|coop|HUB|Alice|My Room|42")
        self.assertEqual(room_pkt["kind"], "ROOM")
        self.assertEqual(room_pkt["game"], "demo")
        self.assertEqual(room_pkt["lobby"].code, "ABCD")
        self.assertEqual(room_pkt["lobby"].ping_ms, 42)
        self.assertTrue(room_pkt["lobby"].has_password)
        self.assertEqual(parse_server_packet("PSYRELAY1|ROOM|ABCD|demo|2|9|8|0|coop|HUB|Alice|My Room")["kind"], "INVALID")

        self.assertEqual(parse_server_packet("PSYRELAY1|NOTFOUND|ZZ-1")["kind"], "NOTFOUND")
        self.assertEqual(parse_server_packet("PSYRELAY1|UNSUPPORTED_GAME")["kind"], "UNSUPPORTED_GAME")

        # 3. UDP loopback mock for ping_server & lookup_room
        srv_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        srv_sock.bind(("127.0.0.1", 0))
        srv_port = int(srv_sock.getsockname()[1])
        srv_sock.settimeout(0.1)
        stop_ev = threading.Event()

        def _relay_loop() -> None:
            while not stop_ev.is_set():
                try:
                    data, addr = srv_sock.recvfrom(1024)
                except socket.timeout:
                    continue
                except OSError:
                    break
                parts = data.decode("utf-8", errors="replace").split("|")
                if len(parts) < 3 or parts[0] != "PSYRELAY1":
                    continue
                cmd, game_id = parts[1], parts[2]
                if cmd == "PING":
                    if game_id == "demo":
                        srv_sock.sendto(b"PSYRELAY1|PONG|2|5|Mock Relay|Hi", addr)
                    else:
                        srv_sock.sendto(f"PSYRELAY1|UNSUPPORTED_GAME|{game_id}".encode("utf-8"), addr)
                elif cmd == "LOOKUP3" and len(parts) >= 4:
                    code = parts[3]
                    if len(parts) == 4:
                        srv_sock.sendto(b"PSYRELAY1|LIST_CHALLENGE|123-456", addr)
                    elif code == "GOOD1":
                        srv_sock.sendto(b"PSYRELAY1|ROOM|GOOD1|demo|1|2|8|0|coop|HUB|Host|Nice|15", addr)
                    elif code == "WRONG1":
                        srv_sock.sendto(b"PSYRELAY1|ROOM|WRONG1|other|1|2|8|0|coop|HUB|Host|Other|15", addr)
                    elif code == "OLDVER":
                        srv_sock.sendto(b"PSYRELAY1|ROOM|OLDVER|demo|9|2|8|0|coop|HUB|Host|Old|15", addr)
                    else:
                        srv_sock.sendto(f"PSYRELAY1|NOTFOUND|{code}".encode("utf-8"), addr)

        srv_thread = threading.Thread(target=_relay_loop, daemon=True)
        srv_thread.start()
        try:
            p_ok = PsyNetClient.ping_server("127.0.0.1", srv_port, "demo", timeout_seconds=1.0)
            self.assertTrue(p_ok.ok)
            self.assertEqual(p_ok.public_rooms, 2)
            self.assertEqual(p_ok.server_name, "Mock Relay")

            p_bad = PsyNetClient.ping_server("127.0.0.1", srv_port, "nope", timeout_seconds=1.0)
            self.assertFalse(p_bad.ok)
            self.assertEqual(p_bad.error_code, "unsupported_game")

            l_ok = PsyNetClient.lookup_room("127.0.0.1", srv_port, "demo", "GOOD1", timeout_seconds=1.0, protocol_version=1)
            self.assertTrue(l_ok.ok)
            self.assertIsNotNone(l_ok.lobby)
            assert l_ok.lobby is not None
            self.assertTrue(l_ok.lobby.is_compatible)

            l_old = PsyNetClient.lookup_room("127.0.0.1", srv_port, "demo", "OLDVER", timeout_seconds=1.0, protocol_version=1)
            self.assertTrue(l_old.ok)
            self.assertIsNotNone(l_old.lobby)
            assert l_old.lobby is not None
            self.assertFalse(l_old.lobby.is_compatible)

            l_nf = PsyNetClient.lookup_room("127.0.0.1", srv_port, "demo", "MISS1", timeout_seconds=1.0, protocol_version=1)
            self.assertFalse(l_nf.ok)
            self.assertEqual(l_nf.error_code, "not_found")

            l_wg = PsyNetClient.lookup_room("127.0.0.1", srv_port, "demo", "WRONG1", timeout_seconds=1.0, protocol_version=1)
            self.assertFalse(l_wg.ok)
            self.assertEqual(l_wg.error_code, "wrong_game")

            # check_udp_port_available
            self.assertEqual(check_udp_port_available(0).error_code, "invalid_port")
            self.assertEqual(check_udp_port_available(70000).error_code, "invalid_port")
            busy = check_udp_port_available(srv_port, "127.0.0.1")
            self.assertFalse(busy.available)
            self.assertEqual(busy.error_code, "port_in_use")
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as tmp_s:
                tmp_s.bind(("127.0.0.1", 0))
                free_port = int(tmp_s.getsockname()[1])
            self.assertTrue(check_udp_port_available(free_port, "127.0.0.1").available)
        finally:
            stop_ev.set()
            srv_thread.join(timeout=1.0)
            srv_sock.close()

        # Timeout on unbound port
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as dead_s:
            dead_s.bind(("127.0.0.1", 0))
            dead_port = int(dead_s.getsockname()[1])
        self.assertEqual(PsyNetClient.ping_server("127.0.0.1", dead_port, "demo", timeout_seconds=0.15).error_code, "offline")

        # 4. probe_udp_host
        self.assertEqual(probe_udp_host("127.0.0.1", 12345, "zz").status_code, "invalid_address")
        self.assertFalse(probe_udp_host("127.0.0.1", dead_port, "deadbeef", timeout_ms=200).reachable)
        echo_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        echo_sock.bind(("127.0.0.1", 0))
        echo_port = int(echo_sock.getsockname()[1])
        echo_sock.settimeout(0.1)
        echo_stop = threading.Event()

        def _echo_loop() -> None:
            while not echo_stop.is_set():
                try:
                    data, addr = echo_sock.recvfrom(256)
                except socket.timeout:
                    continue
                except OSError:
                    break
                if data == b"\xde\xad\xbe\xef":
                    echo_sock.sendto(b"\xca\xfe\x01", addr)
                else:
                    echo_sock.sendto(b"\x00\x99", addr)

        echo_thread = threading.Thread(target=_echo_loop, daemon=True)
        echo_thread.start()
        try:
            pr_ok = probe_udp_host("127.0.0.1", echo_port, "deadbeef", "cafe", timeout_ms=500)
            self.assertTrue(pr_ok.reachable)
            self.assertEqual(pr_ok.status_code, "ok")
            pr_ref = probe_udp_host("127.0.0.1", echo_port, "0102", "cafe", timeout_ms=250)
            self.assertTrue(pr_ref.reachable)
            self.assertEqual(pr_ref.status_code, "refused")
        finally:
            echo_stop.set()
            echo_thread.join(timeout=1.0)
            echo_sock.close()

        # 5. parse_lan_beacon & LanBeaconScanner
        b_vl7 = parse_lan_beacon("BT1|27777|1|4|coop|HUB|Alice", "192.168.1.10", "BT1", "version_last", protocol_version=1)
        self.assertIsNotNone(b_vl7)
        assert b_vl7 is not None
        self.assertEqual(b_vl7.version, 1)
        self.assertTrue(b_vl7.is_lan)
        self.assertTrue(b_vl7.is_compatible)
        b_vl10 = parse_lan_beacon("BT1|27777|2|4|coop|HUB|Alice|1|Room|3", "192.168.1.10", "BT1", "version_last", protocol_version=2)
        self.assertIsNotNone(b_vl10)
        assert b_vl10 is not None
        self.assertEqual(b_vl10.version, 3)
        self.assertTrue(b_vl10.has_password)
        self.assertFalse(b_vl10.is_compatible)

        b_vf9 = parse_lan_beacon("DC1|2|27778|1|4|coop|HUB|Bob|0", "10.0.0.5", "DC1", "version_first", protocol_version=2)
        self.assertIsNotNone(b_vf9)
        assert b_vf9 is not None
        self.assertEqual(b_vf9.version, 2)
        self.assertTrue(b_vf9.is_compatible)
        b_vf10 = parse_lan_beacon("DC1|2|27778|1|4|coop|HUB|Bob|1|BobRoom", "10.0.0.5", "DC1", "version_first", protocol_version=2)
        self.assertIsNotNone(b_vf10)
        assert b_vf10 is not None
        self.assertEqual(b_vf10.server_name, "BobRoom")
        self.assertIsNone(parse_lan_beacon("OTHER|27777|1|4|coop|HUB|Alice", "192.168.1.10", "BT1", "version_last"))
        self.assertIsNone(parse_lan_beacon("DC1|2|27778|1|4|coop\x01|HUB|Bob|0", "10.0.0.5", "DC1", "version_first"))
        self.assertIsNone(parse_lan_beacon("DC1|2|27778|1|4|coop|HUB|Bob|maybe", "10.0.0.5", "DC1", "version_first"))

        scanner = LanBeaconScanner(27779, "BT1", "version_last", ttl_seconds=5.0, protocol_version=1, local_subnet24="192.168.1")
        scanner.feed_packet("BT1|27777|1|4|coop|HUB|SameHost", "10.0.0.9", now=10.0)
        scanner.feed_packet("BT1|27777|1|4|coop|HUB|SameHost", "192.168.1.44", now=10.5)
        scanner.feed_packet("BT1|27777|2|4|coop|HUB|SameHost", "10.0.0.9", now=11.0)
        rooms = scanner.poll(now=11.5)
        self.assertEqual(len(rooms), 1)
        self.assertEqual(rooms[0].host_ip, "192.168.1.44")
        self.assertEqual(rooms[0].players, 2)
        # Off-subnet keep < 3.0s
        scanner.feed_packet("BT1|27778|1|4|coop|HUB|Other", "172.16.0.2", now=20.0)
        scanner.feed_packet("BT1|27778|1|4|coop|HUB|Other", "172.17.0.3", now=21.5)
        r_other = next(r for r in scanner.poll(now=22.0) if r.host_name == "Other")
        self.assertEqual(r_other.host_ip, "172.16.0.2")
        # TTL expiry
        self.assertEqual(len(scanner.poll(now=30.0)), 0)
        # 64-entry cap
        for i in range(PSYNET_MAX_ROOMS + 10):
            scanner.feed_packet(f"BT1|{20000 + i}|1|4|coop|HUB|Host{i}", f"192.168.2.{1 + (i % 200)}", now=40.0 + i * 0.01)
        self.assertEqual(len(scanner.poll(now=42.0)), PSYNET_MAX_ROOMS)


if __name__ == "__main__":
    unittest.main()
