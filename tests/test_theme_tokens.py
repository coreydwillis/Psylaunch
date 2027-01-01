import json
import tempfile
import unittest
from pathlib import Path

from tools import check_theme_tokens

ROOT = Path(__file__).resolve().parent.parent


class ThemeTokensTests(unittest.TestCase):
    def test_repo_theme_tokens_pass_wcag_aa(self) -> None:
        errors = check_theme_tokens.validate_tokens()
        self.assertEqual(errors, [], "\n".join(errors))

    def test_low_contrast_token_fails(self) -> None:
        doc = json.loads((ROOT / "core" / "theme_tokens.json").read_text(encoding="utf-8"))
        doc["colors"]["light"]["textSecondary"] = "#E0E0E0"
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "theme_tokens.json"
            p.write_text(json.dumps(doc), encoding="utf-8")
            errors = check_theme_tokens.validate_tokens(p)
            self.assertTrue(any("textSecondary" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
