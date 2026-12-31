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


if __name__ == "__main__":
    unittest.main()
