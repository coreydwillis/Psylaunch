"""Protocol contract tests for demo-game/adapter.py (JSON-over-stdio v1)."""
from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ADAPTER = ROOT / "demo-game" / "adapter.py"


def _invoke(hook: str, req: dict) -> list[dict]:
    proc = subprocess.run(
        [sys.executable, str(ADAPTER), "--json", hook],
        input=json.dumps(req),
        text=True,
        capture_output=True,
        check=True,
        shell=False,
        timeout=10,
    )
    return [json.loads(line) for line in proc.stdout.splitlines() if line.strip()]


def _base_req(hook: str, **extra) -> dict:
    req = {
        "protocolVersion": 1,
        "hook": hook,
        "platform": "linux",
        "environment": "native",
        "gameDir": None,
        "dataDir": "/tmp/psylaunch-demo-data",
        "settings": {},
        "payload": {},
    }
    req.update(extra)
    return req


class AdapterProtocolTests(unittest.TestCase):
    def test_detect_game(self) -> None:
        out = _invoke("detect_game", _base_req("detect_game"))
        self.assertEqual(len(out), 1)
        self.assertTrue(out[0]["ok"])
        self.assertGreaterEqual(len(out[0]["result"]["candidates"]), 1)

    def test_verify_edition_supported_and_missing(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            missing = _invoke("verify_edition", _base_req("verify_edition", gameDir=td))
            self.assertEqual(missing[0]["result"]["status"], "unsupported")
            (Path(td) / "skyline_data.pak").write_bytes(b"synthetic")
            ok = _invoke("verify_edition", _base_req("verify_edition", gameDir=td))
            self.assertEqual(ok[0]["result"]["status"], "supported")
            self.assertEqual(ok[0]["result"]["editionId"], "reference_demo")

    def test_prepare_install_streams_ndjson(self) -> None:
        events = _invoke("prepare_install", _base_req("prepare_install"))
        self.assertGreaterEqual(len(events), 2)
        for ev in events[:-1]:
            self.assertEqual(ev["event"], "progress")
            self.assertTrue(0.0 <= ev["fraction"] <= 1.0)
        self.assertEqual(events[-1]["event"], "done")
        self.assertTrue(events[-1]["ok"])

    def test_on_setting_changed_redacts_secrets(self) -> None:
        res = _invoke(
            "on_setting_changed",
            _base_req(
                "on_setting_changed",
                payload={"settingKey": "session.accessToken", "value": "super-secret-value"},
            ),
        )
        self.assertTrue(res[0]["ok"])
        self.assertNotIn("super-secret-value", json.dumps(res[0]))

    def test_run_action_known_and_unknown(self) -> None:
        ok = _invoke("run_action", _base_req("run_action", payload={"actionId": "verify_files"}))
        self.assertTrue(ok[0]["ok"])
        err = _invoke("run_action", _base_req("run_action", payload={"actionId": "nope"}))
        self.assertFalse(err[0]["ok"])
        self.assertEqual(err[0]["error"]["code"], "unknown_action")

    def test_build_launch_plan(self) -> None:
        res = _invoke(
            "build_launch_plan",
            _base_req("build_launch_plan", settings={"show_fps": True, "gamescope_mode": True}),
        )
        plan = res[0]["result"]
        self.assertEqual(plan["executable"], "skyline-sample-bin")
        self.assertIn("--gamescope", plan["args"])
        self.assertEqual(plan["env"]["SKYLINE_SHOW_FPS"], "1")

    def test_adapter_outputs_match_json_schema(self) -> None:
        try:
            from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
        except ImportError:
            self.skipTest("jsonschema package not installed in this environment")

        schema = json.loads((ROOT / "schemas" / "game-adapter.schema.json").read_text(encoding="utf-8"))
        defs = schema["$defs"]
        root_v = Draft202012Validator(schema)

        def check_def(def_name: str, instance: dict) -> None:
            Draft202012Validator({"$defs": defs, "$ref": f"#/$defs/{def_name}"}).validate(instance)

        hooks = (
            ("detect_game", {}, "detectGameResult"),
            ("verify_edition", {"gameDir": None}, "verifyEditionResult"),
            ("on_setting_changed", {"payload": {"settingKey": "display.fov", "value": 95}}, "onSettingChangedResult"),
            ("run_action", {"payload": {"actionId": "verify_files"}}, "runActionResult"),
            ("build_launch_plan", {"settings": {"show_fps": True}}, "buildLaunchPlanResult"),
        )
        for hook, extra, result_def in hooks:
            req = _base_req(hook, **extra)
            root_v.validate(req)
            out = _invoke(hook, req)
            self.assertEqual(len(out), 1)
            root_v.validate(out[0])
            check_def(result_def, out[0]["result"])

        prep_req = _base_req("prepare_install")
        root_v.validate(prep_req)
        for ev in _invoke("prepare_install", prep_req):
            root_v.validate(ev)
            check_def("prepareInstallEvent", ev)


if __name__ == "__main__":
    unittest.main()
