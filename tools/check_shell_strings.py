#!/usr/bin/env python3
"""Gate 1 check: verify all ui.* keys exist, no shell fallbacks remain, and no literal UI copy lives in OS shells."""
from __future__ import annotations

import json
import pathlib
import re
import sys

REPO_ROOT = pathlib.Path(__file__).resolve().parent.parent
STD_PATH = REPO_ROOT / "core" / "std_controls.json"
PLATFORMS_DIR = REPO_ROOT / "platforms"

# Short reviewed allowlist for non-linguistic symbols, CLI/developer-only text, and test/internal labels.
ALLOWED_LITERALS = {
    "",
    " ",
    "\n",
    "...",
    "%",
    "********",
    "\\u00D7",
    "\u00d7",
    "×",
    "Psylaunch",
    "PsylaunchMac",
    "Warning: ",
    "Home",
}

UI_REF_RE = re.compile(r'["\'](ui\.[a-z0-9_.]+)["\']')

FALLBACK_PATTERNS = (
    (re.compile(r'\bui\(\s*"ui\.[^"]+"\s*,\s*fallback:'), "Swift ui(..., fallback: ...)"),
    (re.compile(r'\bUi\(\s*(?:[A-Za-z_][A-Za-z0-9_]*\s*,\s*)?"ui\.[^"]+"\s*,\s*"'), "C# Ui(..., \"...\") fallback"),
    (re.compile(r'\b(?:self\.ui|ui|ui_strings)\.get\(\s*["\']ui\.[^"\']+["\']\s*,\s*["\']'), "Python ui.get(..., \"...\") fallback"),
    (re.compile(r'\b(?:ui|uiStrings)\[\s*"ui\.[^"]+"\s*\]\s*\?\?'), "Swift ui/uiStrings[...] ?? fallback"),
    (re.compile(r'\b(?:TryGetValue|ContainsKey)\(\s*"ui\.'), "C# uiStrings fallback check"),
)

# UI literal patterns across the 3 OS shells.
UI_LITERAL_PATTERNS = (
    # Linux GTK4 / libadwaita
    (re.compile(r'\bGtk\.(?:Button|Label|ToggleButton|CheckButton|Window|MenuButton|FileDialog)\([^)]*\b(?:label|title)\s*=\s*f?(["\'])([^"\']*)\1'), "GTK widget literal"),
    (re.compile(r'\bGtk\.(?:Entry|SearchEntry)\([^)]*\bplaceholder_text\s*=\s*f?(["\'])([^"\']*)\1'), "GTK Entry placeholder literal"),
    (re.compile(r'\bAdw\.(?:ActionRow|EntryRow|PasswordEntryRow|SwitchRow|SpinRow|ComboRow|PreferencesGroup|Banner|AlertDialog)\([^)]*\b(?:title|subtitle)\s*=\s*f?(["\'])([^"\']*)\1'), "Adw widget literal"),
    (re.compile(r'\.set_(?:label|title|subtitle|placeholder_text|name)\(\s*f?(["\'])([^"\']*)\1'), "GTK/Adw setter literal"),
    # macOS SwiftUI / AppKit
    (re.compile(r'\b(?:Text|Button|TextField|Label)\(\s*(?:"([^"]*)"|([A-Za-z_]+:\s*"([^"]*)"))'), "SwiftUI control literal"),
    (re.compile(r'\b(?:messageText|informativeText)\s*=\s*"([^"]*)"'), "NSAlert literal"),
    (re.compile(r'\.addButton\(\s*withTitle:\s*"([^"]*)"'), "NSAlert button literal"),
    # Windows WinForms
    (re.compile(r'\bnew\s+(?:FluentButton|InkLabel|FluentTextBox)\s*\{[^}]*\b(?:Text|PlaceholderText|TitleText)\s*=\s*"([^"]*)"'), "WinForms control literal"),
    (re.compile(r'\bMessageBox\.Show\(\s*"([^"]*)"'), "WinForms MessageBox literal"),
)


def _is_test_or_core_non_ui(path: pathlib.Path) -> bool:
    parts = set(path.parts)
    if "tests" in parts or "Tests" in parts or "__pycache__" in parts or ".build" in parts:
        return True
    return False


def _is_allowed_literal(val: str) -> bool:
    if val in ALLOWED_LITERALS:
        return True
    # Allow pure formatting / punctuation / template tokens like "{0}", "v{ver}", or ": "
    stripped = re.sub(r'\\[a-zA-Z0-9]+|\{[^}]*\}|[:.,/\-\s()]+', '', val)
    if not stripped or stripped == "v":
        return True
    # Allow Swift string interpolations that are purely variable/vm.ui formatting
    if val.startswith(r"\(vm.ui(") or re.fullmatch(r'v?(?:\\\([^)]+\)|[:.,/\-\s()%])+', val):
        return True
    return False


def scan_platforms(std_path: pathlib.Path = STD_PATH, platforms_dir: pathlib.Path = PLATFORMS_DIR) -> list[str]:
    errors: list[str] = []
    std_doc = json.loads(std_path.read_text(encoding="utf-8"))
    ui_strings = set((std_doc.get("uiStrings") or {}).keys())

    scan_roots = [platforms_dir]
    if platforms_dir == PLATFORMS_DIR:
        setup_dir = REPO_ROOT / "packaging" / "windows" / "setup"
        if setup_dir.is_dir():
            scan_roots.append(setup_dir)

    paths: list[pathlib.Path] = []
    for root in scan_roots:
        paths.extend(sorted(root.rglob("*")))

    for path in paths:
        if not path.is_file() or path.suffix not in (".py", ".swift", ".cs"):
            continue
        if _is_test_or_core_non_ui(path):
            continue
        rel = path.relative_to(REPO_ROOT).as_posix() if path.is_relative_to(REPO_ROOT) else path.relative_to(platforms_dir).as_posix()
        text = path.read_text(encoding="utf-8")

        # 1. Check every referenced ui.* key exists in std_controls.json
        for m in UI_REF_RE.finditer(text):
            key = m.group(1)
            if key not in ui_strings:
                line = text.count("\n", 0, m.start()) + 1
                errors.append(f"{rel}:{line}: missing uiStrings key '{key}' in core/std_controls.json")

        # 2. Check no fallback arguments remain
        for pat, desc in FALLBACK_PATTERNS:
            for m in pat.finditer(text):
                line = text.count("\n", 0, m.start()) + 1
                errors.append(f"{rel}:{line}: disallowed {desc}")

        # 3. Check for hardcoded UI text literals
        for pat, desc in UI_LITERAL_PATTERNS:
            for m in pat.finditer(text):
                # Pick whichever capture group matched the literal text
                groups = [g for g in m.groups() if g is not None]
                val = groups[-1] if groups else ""
                if _is_allowed_literal(val):
                    continue
                line = text.count("\n", 0, m.start()) + 1
                errors.append(f"{rel}:{line}: hardcoded {desc}: {val!r}")

    return errors


def main() -> int:
    errors = scan_platforms()
    if errors:
        for err in errors:
            sys.stderr.write(f"ERROR: {err}\n")
        return 1
    print("OK: all ui.* keys exist, no shell fallbacks, and no hardcoded UI text in platforms/")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
