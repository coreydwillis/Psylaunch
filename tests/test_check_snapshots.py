"""Unit tests for Gate 4 PNG and layout snapshot validator (tools/check_snapshots.py)."""
from __future__ import annotations

import json
import struct
import sys
import tempfile
import unittest
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))

import check_snapshots  # noqa: E402

DEMO_DIR = ROOT / "demo-game"


def _write_png(path: Path, width: int, height: int, seed: int) -> None:
    def chunk(ctype: bytes, payload: bytes) -> bytes:
        crc = zlib.crc32(ctype + payload) & 0xFFFFFFFF
        return struct.pack(">I", len(payload)) + ctype + payload + struct.pack(">I", crc)

    raw_rows = bytearray()
    for y in range(height):
        raw_rows.append(0)
        for x in range(width):
            raw_rows.append((x + seed) & 0xFF)
            raw_rows.append((y + seed * 3) & 0xFF)
            raw_rows.append((x ^ y ^ seed) & 0xFF)
    ihdr = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw_rows))) + chunk(b"IEND", b"")
    path.write_bytes(data)


class CheckSnapshotsTests(unittest.TestCase):
    def _populate(self, folder: Path, platform: str = "linux", same_light_dark: bool = False) -> None:
        pages = check_snapshots.expected_pages(DEMO_DIR)
        for theme_idx, theme in enumerate(("light", "dark")):
            (folder / f"{platform}-layout-{theme}.json").write_text(
                json.dumps({"ok": True, "platform": platform, "theme": theme, "scale": 1.0, "pages": pages, "problems": []}),
                encoding="utf-8",
            )
            for idx, page in enumerate(pages):
                seed = idx + (0 if same_light_dark else theme_idx * 40)
                _write_png(folder / f"{platform}-{page}-{theme}.png", 80, 60, seed)
            for idx, dpage in enumerate(("dialog-rebind", "dialog-choose-game", "dialog-prep", "dialog-whats-new")):
                seed = 100 + idx + (0 if same_light_dark else theme_idx * 40)
                _write_png(folder / f"{platform}-{dpage}-{theme}.png", 260, 140, seed)

    def test_valid_snapshot_set_passes(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            folder = Path(td)
            self._populate(folder)
            errors, _ = check_snapshots.validate_snapshot_dir(DEMO_DIR, "linux", folder, min_width=64, min_height=48)
            self.assertEqual(errors, [])

    def test_identical_light_and_dark_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            folder = Path(td)
            self._populate(folder, same_light_dark=True)
            errors, _ = check_snapshots.validate_snapshot_dir(DEMO_DIR, "linux", folder, min_width=64, min_height=48)
            self.assertTrue(any("identical" in e for e in errors), errors)

    def test_layout_problem_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            folder = Path(td)
            self._populate(folder)
            (folder / "linux-layout-dark.json").write_text(
                json.dumps({"ok": False, "platform": "linux", "theme": "dark", "scale": 1.0, "pages": [], "problems": ["clipped label"]}),
                encoding="utf-8",
            )
            errors, _ = check_snapshots.validate_snapshot_dir(DEMO_DIR, "linux", folder, min_width=64, min_height=48)
            self.assertTrue(any("clipped label" in e for e in errors), errors)

    def test_expected_scale_mismatch_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            folder = Path(td)
            self._populate(folder)
            errors, _ = check_snapshots.validate_snapshot_dir(
                DEMO_DIR,
                "linux",
                folder,
                expected_scale=1.5,
                min_width=64,
                min_height=48,
            )
            self.assertTrue(any("expected scale 1.5" in e for e in errors), errors)

    def test_expected_pages_filters_platform_and_predicate_tabs(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            mdir = Path(td) / "manifest"
            mdir.mkdir()
            launcher = json.loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
            launcher["tabs"].append(
                {
                    "id": "win_only",
                    "titleKey": "tab.display",
                    "icon": "settings",
                    "kind": "settings",
                    "restoreDefaults": False,
                    "platforms": ["windows"],
                    "platformReason": "Windows only tab fixture.",
                    "sections": [],
                }
            )
            launcher["tabs"].append(
                {
                    "id": "hidden_tab",
                    "titleKey": "tab.display",
                    "icon": "settings",
                    "kind": "settings",
                    "restoreDefaults": False,
                    "visibleWhen": {"capability": "multiplayer", "equals": False},
                    "sections": [],
                }
            )
            (mdir / "launcher.json").write_text(json.dumps(launcher), encoding="utf-8")
            for fname in ("strings.json", "hosting-options.json", "psylaunch.lock.json"):
                (mdir / fname).write_text((DEMO_DIR / fname).read_text(encoding="utf-8"), encoding="utf-8")
            linux_pages = check_snapshots.expected_pages(mdir, platform="linux")
            win_pages = check_snapshots.expected_pages(mdir, platform="windows")
            self.assertNotIn("win_only", linux_pages)
            self.assertNotIn("hidden_tab", linux_pages)
            self.assertIn("win_only", win_pages)
            self.assertNotIn("hidden_tab", win_pages)

    def test_uniform_rgb_png_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            folder = Path(td)
            self._populate(folder)
            def chunk(ctype: bytes, payload: bytes) -> bytes:
                crc = zlib.crc32(ctype + payload) & 0xFFFFFFFF
                return struct.pack(">I", len(payload)) + ctype + payload + struct.pack(">I", crc)
            # Uniform (1, 2, 3) RGB has 4 filtered byte values (0, 1, 2, 3) yet only 1 decoded pixel color
            raw_rows = bytearray()
            for _y in range(60):
                raw_rows.append(0)
                raw_rows.extend(b"\x01\x02\x03" * 80)
            ihdr = struct.pack(">IIBBBBB", 80, 60, 8, 2, 0, 0, 0)
            (folder / "linux-home-light.png").write_bytes(
                b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw_rows))) + chunk(b"IEND", b"")
            )
            errors, _ = check_snapshots.validate_snapshot_dir(DEMO_DIR, "linux", folder, min_width=64, min_height=48)
            self.assertTrue(any("blank/uniform" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
