import tempfile
import unittest
from pathlib import Path

from tools import check_shell_strings


class ShellStringsTests(unittest.TestCase):
    def test_repo_has_no_missing_keys_fallbacks_or_hardcoded_ui_text(self) -> None:
        errors = check_shell_strings.scan_platforms()
        self.assertEqual(errors, [], "\n".join(errors))

    def test_literal_label_and_missing_ui_key_fail(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            plat = Path(td)
            (plat / "linux").mkdir()
            (plat / "linux" / "bad.py").write_text(
                'x = self.ui["ui.nonexistent.key"]\n'
                'btn = Gtk.Button(label="Click me")\n'
                'mb = Gtk.MenuButton(label="Menu literal")\n'
                'se = Gtk.SearchEntry(placeholder_text="Search literal")\n'
                'fd = Gtk.FileDialog(title="Pick file")\n'
                'flt.set_name("All Files")\n',
                encoding="utf-8",
            )
            (plat / "macos").mkdir()
            (plat / "macos" / "bad.swift").write_text(
                'let t = ui["ui.nav.back"] ?? "Back"\n',
                encoding="utf-8",
            )
            errors = check_shell_strings.scan_platforms(platforms_dir=plat)
            self.assertTrue(any("ui.nonexistent.key" in e for e in errors), errors)
            self.assertTrue(any("Click me" in e for e in errors), errors)
            self.assertTrue(any("Menu literal" in e for e in errors), errors)
            self.assertTrue(any("Search literal" in e for e in errors), errors)
            self.assertTrue(any("Pick file" in e for e in errors), errors)
            self.assertTrue(any("All Files" in e for e in errors), errors)
            self.assertTrue(any("ui/uiStrings[...] ?? fallback" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
