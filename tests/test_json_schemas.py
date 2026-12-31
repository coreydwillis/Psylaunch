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

        adapter_schema = json.loads((SCHEMAS_DIR / "game-adapter.schema.json").read_text(encoding="utf-8"))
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
                        "preflightWarnings": [],
                    },
                }
            )
        )


if __name__ == "__main__":
    unittest.main()
