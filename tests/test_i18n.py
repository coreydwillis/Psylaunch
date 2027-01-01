"""Tests for Gate 1 i18n translation validation and core locale catalogs."""
from __future__ import annotations

import io
import json
import shutil
import tempfile
import unittest
from contextlib import redirect_stderr
from pathlib import Path

from tools.lint_manifest import lint_game_dir

ROOT = Path(__file__).resolve().parent.parent
DEMO_DIR = ROOT / "demo-game"
STD_PATH = ROOT / "core" / "std_controls.json"
SCHEMAS_DIR = ROOT / "schemas"


class I18nLintTests(unittest.TestCase):
    def test_demo_game_locales_pass_lint(self) -> None:
        errors, _, _ = lint_game_dir(DEMO_DIR, STD_PATH, SCHEMAS_DIR)
        self.assertEqual(errors, [])

    def test_unknown_key_placeholder_mismatch_and_partial_warning(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            game_dir = Path(td) / "game"
            shutil.copytree(DEMO_DIR, game_dir)
            de_path = game_dir / "strings.de.json"
            de_doc = json.loads(de_path.read_text(encoding="utf-8"))
            # Partial translation (remove one key) -> should warn, not error
            de_doc["strings"].pop("hosting.rule.weather.clear", None)
            de_path.write_text(json.dumps(de_doc, indent=2, ensure_ascii=False), encoding="utf-8")

            stderr_buf = io.StringIO()
            with redirect_stderr(stderr_buf):
                errors, _, _ = lint_game_dir(game_dir, STD_PATH, SCHEMAS_DIR)
            self.assertEqual(errors, [])
            self.assertIn("WARN strings.de.json:", stderr_buf.getvalue())
            self.assertIn("1 missing", stderr_buf.getvalue())

            # Unknown key -> error
            de_doc["strings"]["unknown.extra.key"] = "Nope"
            de_path.write_text(json.dumps(de_doc, indent=2, ensure_ascii=False), encoding="utf-8")
            with redirect_stderr(io.StringIO()):
                errors, _, _ = lint_game_dir(game_dir, STD_PATH, SCHEMAS_DIR)
            self.assertTrue(any("unknown string key 'unknown.extra.key'" in e for e in errors), errors)

            # Placeholder mismatch -> error
            de_doc["strings"].pop("unknown.extra.key")
            base_path = game_dir / "strings.json"
            base_doc = json.loads(base_path.read_text(encoding="utf-8"))
            base_doc["strings"]["product.subtitle"] = "Ref for {name}"
            base_path.write_text(json.dumps(base_doc, indent=2, ensure_ascii=False), encoding="utf-8")
            with redirect_stderr(io.StringIO()):
                errors, _, _ = lint_game_dir(game_dir, STD_PATH, SCHEMAS_DIR)
            self.assertTrue(any("placeholder mismatch for 'product.subtitle'" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
