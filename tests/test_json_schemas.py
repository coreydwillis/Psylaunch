"""Structural and Draft 2020-12 JSON Schema validation tests."""
from __future__ import annotations

import json
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SCHEMAS_DIR = ROOT / "schemas"
DEMO_DIR = ROOT / "demo-game"
EXPECTED_SCHEMAS = (
    "launcher.schema.json",
    "strings.schema.json",
    "hosting-options.schema.json",
    "psylaunch-lock.schema.json",
    "game-adapter.schema.json",
    "theme-tokens.schema.json",
    "psynet-session.schema.json",
    "psynet-status.schema.json",
)


def _walk_refs(node: object):
    if isinstance(node, dict):
        if "$ref" in node and isinstance(node["$ref"], str):
            yield node["$ref"]
        for value in node.values():
            yield from _walk_refs(value)
    elif isinstance(node, list):
        for item in node:
            yield from _walk_refs(item)


def _resolve_pointer(doc: dict, ref: str) -> object:
    assert ref.startswith("#/"), f"Unexpected external ref: {ref}"
    cur: object = doc
    for part in ref[2:].split("/"):
        assert isinstance(cur, dict) and part in cur, f"Unresolved ref {ref}"
        cur = cur[part]
    return cur


class JsonSchemaTests(unittest.TestCase):
    def test_all_expected_schemas_exist_and_have_valid_refs(self) -> None:
        for name in EXPECTED_SCHEMAS:
            path = SCHEMAS_DIR / name
            self.assertTrue(path.is_file(), f"Missing {path}")
            doc = json.loads(path.read_text(encoding="utf-8"))
            self.assertEqual(doc.get("$schema"), "https://json-schema.org/draft/2020-12/schema")
            self.assertIn("$id", doc)
            for ref in _walk_refs(doc):
                _resolve_pointer(doc, ref)

    def test_draft202012_validation_when_jsonschema_installed(self) -> None:
        try:
            from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
        except ImportError:
            self.skipTest("jsonschema package not installed in this environment")

        for name in EXPECTED_SCHEMAS:
            schema = json.loads((SCHEMAS_DIR / name).read_text(encoding="utf-8"))
            Draft202012Validator.check_schema(schema)

        pairs = (
            ("launcher.schema.json", "launcher.json"),
            ("strings.schema.json", "strings.json"),
            ("hosting-options.schema.json", "hosting-options.json"),
            ("psylaunch-lock.schema.json", "psylaunch.lock.json"),
        )
        for schema_name, fixture_name in pairs:
            schema = json.loads((SCHEMAS_DIR / schema_name).read_text(encoding="utf-8"))
            fixture = json.loads((DEMO_DIR / fixture_name).read_text(encoding="utf-8"))
            Draft202012Validator(schema).validate(fixture)

        for mock_name, str_files in (
            ("mock-brain-tumbler", ("strings.json",)),
            ("mock-dcote", ("strings.json", "strings.de.json", "strings.ja.json")),
        ):
            mock_dir = ROOT / "tests" / "fixtures" / mock_name
            for schema_name, fixture_name in (
                ("launcher.schema.json", "launcher.json"),
                ("hosting-options.schema.json", "hosting-options.json"),
            ):
                schema = json.loads((SCHEMAS_DIR / schema_name).read_text(encoding="utf-8"))
                fixture = json.loads((mock_dir / fixture_name).read_text(encoding="utf-8"))
                Draft202012Validator(schema).validate(fixture)
            strings_schema = json.loads((SCHEMAS_DIR / "strings.schema.json").read_text(encoding="utf-8"))
            for sf in str_files:
                Draft202012Validator(strings_schema).validate(json.loads((mock_dir / sf).read_text(encoding="utf-8")))

        adapter_schema = json.loads((SCHEMAS_DIR / "game-adapter.schema.json").read_text(encoding="utf-8"))
        defs = adapter_schema["$defs"]
        root_validator = Draft202012Validator(adapter_schema)
        self.assertFalse(root_validator.is_valid({"unrelated": True}))
        self.assertFalse(root_validator.is_valid({"protocolVersion": 1, "ok": True, "result": {}}))
        self.assertFalse(root_validator.is_valid({"protocolVersion": 1, "event": "done", "ok": True}))
        self.assertFalse(root_validator.is_valid({"protocolVersion": 1, "event": "done", "ok": False}))
        self.assertTrue(
            root_validator.is_valid(
                {"protocolVersion": 1, "event": "done", "ok": True, "result": {"prepared": True}}
            )
        )
        self.assertTrue(
            root_validator.is_valid(
                {
                    "protocolVersion": 1,
                    "ok": True,
                    "result": {
                        "executable": "demo-bin",
                        "args": [],
                        "cwd": "/tmp",
                        "env": {},
                        "secretEnv": {"GAME_PASS": "s3cr3t"},
                        "preflightWarnings": [],
                    },
                }
            )
        )
        Draft202012Validator({"$defs": defs, "$ref": "#/$defs/readSettingsResult"}).validate({"settings": {"a": 1}})
        Draft202012Validator({"$defs": defs, "$ref": "#/$defs/listLocalRoomsResult"}).validate({"rooms": [{"code": "LAN-1"}]})
        Draft202012Validator({"$defs": defs, "$ref": "#/$defs/onSettingChangedResult"}).validate(
            {"applied": True, "message": "ok", "needsRestart": False, "refreshSettings": True}
        )

        theme_schema = json.loads((SCHEMAS_DIR / "theme-tokens.schema.json").read_text(encoding="utf-8"))
        theme_doc = json.loads((ROOT / "core" / "theme_tokens.json").read_text(encoding="utf-8"))
        Draft202012Validator(theme_schema).validate(theme_doc)

        golden_dir = ROOT / "tests" / "golden"
        sess_schema = json.loads((SCHEMAS_DIR / "psynet-session.schema.json").read_text(encoding="utf-8"))
        sess_validator = Draft202012Validator(sess_schema)
        sess_validator.validate(json.loads((golden_dir / "psynet_session_valid.json").read_text(encoding="utf-8")))
        sess_validator.validate(json.loads((golden_dir / "psynet_session_old.json").read_text(encoding="utf-8")))
        sess_validator.validate(
            {
                "schemaVersion": 1,
                "gameId": "skyline_demo",
                "protocolVersion": 2,
                "role": "menu",
                "createdAtUtc": "2027-01-01T05:00:00Z",
                "createdAtUnix": 1798779600,
                "ttlSeconds": 300,
            }
        )
        sess_validator.validate(
            {
                "schemaVersion": 1,
                "gameId": "skyline_demo",
                "protocolVersion": 2,
                "role": "host",
                "server": {"host": "127.0.0.1", "port": 27779},
                "room": {"code": "ABCD", "public": True, "hasPassword": False},
                "hosting": {
                    "mode": "coop",
                    "world": "hub",
                    "visibility": "anyone",
                    "port": 27780,
                    "saveSlot": "slot_1",
                    "rules": {"friendly_fire": False},
                },
                "createdAtUtc": "2027-01-01T05:00:00Z",
                "createdAtUnix": 1798779600,
                "ttlSeconds": 300,
            }
        )
        self.assertFalse(
            sess_validator.is_valid(
                {
                    "schemaVersion": 1,
                    "gameId": "skyline_demo",
                    "protocolVersion": 2,
                    "role": "host",
                    "createdAtUtc": "2027-01-01T05:00:00Z",
                }
            )
        )

        status_schema = json.loads((SCHEMAS_DIR / "psynet-status.schema.json").read_text(encoding="utf-8"))
        status_validator = Draft202012Validator(status_schema)
        status_validator.validate(json.loads((golden_dir / "psynet_status_valid.json").read_text(encoding="utf-8")))
        for st_name in ("connected", "failed"):
            status_validator.validate(
                {
                    "schemaVersion": 1,
                    "gameId": "skyline_demo",
                    "state": st_name,
                    "players": 0,
                    "maxPlayers": 0,
                    "updatedAtUtc": "2027-01-01T05:00:00Z",
                    "updatedAtUnix": 1798779600,
                }
            )
        status_validator.validate(
            {
                "schemaVersion": 1,
                "gameId": "skyline_demo",
                "state": "connected",
                "players": 1,
                "maxPlayers": 4,
                "updatedAtUnix": 1798779600,
            }
        )
        self.assertFalse(
            status_validator.is_valid(
                {
                    "schemaVersion": 1,
                    "gameId": "skyline_demo",
                    "state": "connected",
                    "players": 1,
                    "maxPlayers": 4,
                }
            )
        )
        self.assertFalse(status_validator.is_valid(json.loads((golden_dir / "psynet_status_incomplete.json").read_text(encoding="utf-8"))))
        self.assertFalse(status_validator.is_valid(json.loads((golden_dir / "psynet_status_unknown_version.json").read_text(encoding="utf-8"))))

        launcher_schema = json.loads((SCHEMAS_DIR / "launcher.schema.json").read_text(encoding="utf-8"))
        launcher_validator = Draft202012Validator(launcher_schema)
        base_launcher = json.loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
        base_launcher["capabilities"]["controller"] = {
            "enabled": True,
            "supportedTypes": ["xbox", "playstation", "nintendo"],
            "defaultLayout": "auto",
            "nintendoConfirmStyle": "east",
            "recomp": {"xbox": "xinput", "playstation": "hid_sony", "nintendo": "sdl_gamepad"},
        }
        launcher_validator.validate(base_launcher)
        bad_type = json.loads(json.dumps(base_launcher))
        bad_type["capabilities"]["controller"]["supportedTypes"] = ["xbox", "invalid_pad"]
        self.assertFalse(launcher_validator.is_valid(bad_type))
        bad_backend = json.loads(json.dumps(base_launcher))
        bad_backend["capabilities"]["controller"]["recomp"]["nintendo"] = "unknown_backend"
        self.assertFalse(launcher_validator.is_valid(bad_backend))
        bad_confirm = json.loads(json.dumps(base_launcher))
        bad_confirm["capabilities"]["controller"]["nintendoConfirmStyle"] = "west"
        self.assertFalse(launcher_validator.is_valid(bad_confirm))

        # controller_diagram slotControls and extraHints
        with_diag = json.loads(json.dumps(base_launcher))
        diag_ctrl = None
        for tab in with_diag["tabs"]:
            for sec in tab.get("sections") or ():
                for ctrl in sec["controls"]:
                    if ctrl.get("type") == "controller_diagram":
                        diag_ctrl = ctrl
        self.assertIsNotNone(diag_ctrl)
        diag_ctrl["slotControls"] = {
            "GamepadL2": "prompt_icons",
            "GamepadL3": "prompt_icons",
            "GamepadSouth": "prompt_icons",
        }
        diag_ctrl["extraHints"] = [
            {
                "templateKey": "ui.controller.diagram_title",
                "layouts": ["playstation"],
                "visibleWhen": {"capability": "controller_playstation", "equals": True},
                "vars": {"left": "prompt_icons"},
            }
        ]
        launcher_validator.validate(with_diag)

        bad_slot = json.loads(json.dumps(with_diag))
        for tab in bad_slot["tabs"]:
            for sec in tab.get("sections") or ():
                for ctrl in sec["controls"]:
                    if ctrl.get("type") == "controller_diagram":
                        ctrl["slotControls"] = {"GamepadBogus": "prompt_icons"}
        self.assertFalse(launcher_validator.is_valid(bad_slot))

        bad_hint = json.loads(json.dumps(with_diag))
        for tab in bad_hint["tabs"]:
            for sec in tab.get("sections") or ():
                for ctrl in sec["controls"]:
                    if ctrl.get("type") == "controller_diagram":
                        ctrl["extraHints"] = [{"layouts": ["playstation"]}]
        self.assertFalse(launcher_validator.is_valid(bad_hint))

    def test_installer_flags_and_prep_completion_result_schema(self) -> None:
        try:
            from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
        except ImportError:
            self.skipTest("jsonschema package not installed in this environment")

        launcher_schema = json.loads((SCHEMAS_DIR / "launcher.schema.json").read_text(encoding="utf-8"))
        launcher_validator = Draft202012Validator(launcher_schema)
        base = json.loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
        base.setdefault("capabilities", {}).setdefault("installer", {})
        base["capabilities"]["installer"]["supportsCancel"] = False
        base["capabilities"]["installer"]["supportsHide"] = False
        launcher_validator.validate(base)

        bad_cancel = json.loads(json.dumps(base))
        bad_cancel["capabilities"]["installer"]["supportsCancel"] = "no"
        self.assertFalse(launcher_validator.is_valid(bad_cancel))

        adapter_schema = json.loads((SCHEMAS_DIR / "game-adapter.schema.json").read_text(encoding="utf-8"))
        adapter_validator = Draft202012Validator(adapter_schema)
        adapter_validator.validate(
            {
                "protocolVersion": 1,
                "event": "done",
                "ok": True,
                "result": {
                    "gameDir": "/tmp/game",
                    "installedGameDir": "/tmp/game",
                    "message": "Installed cleanly.",
                    "refreshSettings": True,
                    "customField": 1,
                },
            }
        )
        self.assertFalse(
            adapter_validator.is_valid(
                {
                    "protocolVersion": 1,
                    "event": "done",
                    "ok": True,
                    "result": {"refreshSettings": "yes"},
                }
            )
        )

    def test_open_logs_and_data_folder_builtin_actions(self) -> None:
        schema = json.loads((SCHEMAS_DIR / "launcher.schema.json").read_text(encoding="utf-8"))
        enum_vals = schema["$defs"]["control"]["properties"]["builtinAction"]["enum"]
        self.assertIn("open_logs_folder", enum_vals)
        self.assertIn("open_data_folder", enum_vals)

    def test_updater_streaming_and_package_schema(self) -> None:
        schema = json.loads((SCHEMAS_DIR / "launcher.schema.json").read_text(encoding="utf-8"))
        up_props = schema["$defs"]["capabilities"]["properties"]["updater"]["properties"]
        self.assertEqual(
            up_props["windowsInstallerKind"]["enum"],
            ["auto", "inno", "psylaunch_setup", "portable_zip", "portable_exe"],
        )
        self.assertEqual(up_props["maxAssetBytes"]["minimum"], 1048576)
        self.assertEqual(up_props["maxAssetBytes"]["maximum"], 2147483648)
        self.assertEqual(up_props["bundleId"]["type"], "string")
        self.assertEqual(up_props["bundleId"]["minLength"], 1)

        try:
            from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
        except ImportError:
            return
        validator = Draft202012Validator(schema)
        base = json.loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
        base.setdefault("capabilities", {}).setdefault("updater", {})
        for kind in ("auto", "inno", "psylaunch_setup", "portable_zip", "portable_exe"):
            cand = json.loads(json.dumps(base))
            cand["capabilities"]["updater"]["windowsInstallerKind"] = kind
            cand["capabilities"]["updater"]["maxAssetBytes"] = 256 * 1024 * 1024
            cand["capabilities"]["updater"]["bundleId"] = "io.github.example.Launcher"
            validator.validate(cand)

        bad_kind = json.loads(json.dumps(base))
        bad_kind["capabilities"]["updater"]["windowsInstallerKind"] = "msi_bogus"
        self.assertFalse(validator.is_valid(bad_kind))

        bad_max_low = json.loads(json.dumps(base))
        bad_max_low["capabilities"]["updater"]["maxAssetBytes"] = 100
        self.assertFalse(validator.is_valid(bad_max_low))

        bad_max_high = json.loads(json.dumps(base))
        bad_max_high["capabilities"]["updater"]["maxAssetBytes"] = 3 * 1024 * 1024 * 1024
        self.assertFalse(validator.is_valid(bad_max_high))

        bad_bundle = json.loads(json.dumps(base))
        bad_bundle["capabilities"]["updater"]["bundleId"] = ""
        self.assertFalse(validator.is_valid(bad_bundle))

    def test_wave3d2_networking_and_controller_schemas(self) -> None:
        launcher_schema = json.loads((SCHEMAS_DIR / "launcher.schema.json").read_text(encoding="utf-8"))
        hosting_schema = json.loads((SCHEMAS_DIR / "hosting-options.schema.json").read_text(encoding="utf-8"))
        adapter_schema = json.loads((SCHEMAS_DIR / "game-adapter.schema.json").read_text(encoding="utf-8"))

        mp_props = launcher_schema["$defs"]["capabilities"]["properties"]["multiplayer"]["properties"]
        self.assertIn("combined", mp_props["uiMode"]["enum"])
        for key in ("lanDiscovery", "preJoinProbe", "hostProbe", "checkHostPort"):
            self.assertIn(key, mp_props)
        ctrl_props = launcher_schema["$defs"]["capabilities"]["properties"]["controller"]["properties"]
        self.assertIn("injectSdlGamecontrollerConfig", ctrl_props)
        self.assertIn("sdlSwapAbxySetting", ctrl_props)
        self.assertIn("multiplayer", launcher_schema["$defs"]["tab"]["properties"]["kind"]["enum"])
        self.assertIn("showLanAddress", hosting_schema["properties"]["sessionFields"]["properties"])
        self.assertIn("probe_host", adapter_schema["$defs"]["hookName"]["enum"] if "hookName" in adapter_schema.get("$defs", {}) else adapter_schema["properties"]["hook"]["enum"])
        self.assertIn("probeHostResult", adapter_schema["$defs"])

        try:
            from jsonschema import Draft202012Validator  # type: ignore[import-not-found]
        except ImportError:
            return

        l_val = Draft202012Validator(launcher_schema)
        base = json.loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
        good = json.loads(json.dumps(base))
        good["capabilities"]["multiplayer"] = {
            "enabled": True,
            "uiMode": "combined",
            "psynetGameId": "demo",
            "protocolVersion": 1,
            "lanDiscovery": {
                "port": 27779,
                "prefix": "DEMOLAN1",
                "format": "version_last",
                "ttlSeconds": 6,
            },
            "preJoinProbe": True,
            "hostProbe": {
                "requestHex": "deadbeef",
                "responsePrefixHex": "cafe",
                "timeoutMs": 1500,
            },
            "checkHostPort": True,
        }
        good["capabilities"]["controller"] = {
            "enabled": True,
            "injectSdlGamecontrollerConfig": True,
            "sdlSwapAbxySetting": "vsync",
        }
        good["adapter"].setdefault("hooks", []).append("probe_host")
        for tab in good["tabs"]:
            if tab.get("kind") == "hosting":
                tab["kind"] = "multiplayer"
        l_val.validate(good)

        bad_fmt = json.loads(json.dumps(good))
        bad_fmt["capabilities"]["multiplayer"]["lanDiscovery"]["format"] = "unknown"
        self.assertFalse(l_val.is_valid(bad_fmt))

        bad_hex = json.loads(json.dumps(good))
        bad_hex["capabilities"]["multiplayer"]["hostProbe"]["requestHex"] = "xyz"
        self.assertFalse(l_val.is_valid(bad_hex))

        h_val = Draft202012Validator(hosting_schema)
        h_doc = json.loads((DEMO_DIR / "hosting-options.json").read_text(encoding="utf-8"))
        h_doc.setdefault("sessionFields", {})["showLanAddress"] = True
        h_val.validate(h_doc)
        h_bad = json.loads(json.dumps(h_doc))
        h_bad["sessionFields"]["showLanAddress"] = "yes"
        self.assertFalse(h_val.is_valid(h_bad))

        probe_schema = {
            "$schema": "https://json-schema.org/draft/2020-12/schema",
            "$defs": adapter_schema["$defs"],
            "$ref": "#/$defs/probeHostResult",
        }
        p_val = Draft202012Validator(probe_schema)
        p_val.validate({"reachable": True, "statusCode": "ok", "latencyMs": 12, "message": ""})
        p_val.validate({"reachable": False, "statusCode": "not_found"})
        self.assertFalse(p_val.is_valid({"reachable": True, "statusCode": "bogus"}))
        self.assertFalse(p_val.is_valid({"reachable": True}))


if __name__ == "__main__":
    unittest.main()
