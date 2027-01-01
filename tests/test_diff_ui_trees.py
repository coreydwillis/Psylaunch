"""Unit tests for Gate 2 cross-OS UI-tree diff tool (tools/diff_ui_trees.py)."""
from __future__ import annotations

import copy
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "tools"))
sys.path.insert(0, str(ROOT / "platforms" / "linux"))

import diff_ui_trees  # noqa: E402
from psylaunch_core import RuntimeSession, build_ui_tree, load_manifest  # noqa: E402

DEMO_DIR = ROOT / "demo-game"
STD_PATH = ROOT / "core" / "std_controls.json"


def _make_three_trees() -> dict[str, dict]:
    trees: dict[str, dict] = {}
    with tempfile.TemporaryDirectory() as td:
        for plat in ("windows", "macos", "linux"):
            pdir = Path(td) / plat
            data_dir = pdir / "data"
            game_dir = pdir / "game"
            data_dir.mkdir(parents=True)
            game_dir.mkdir(parents=True)
            (game_dir / "skyline_data.pak").write_bytes(b"")
            manifest = load_manifest(DEMO_DIR, platform=plat, environment="native", std_catalog_path=STD_PATH)
            session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir)
            trees[plat] = build_ui_tree(session, theme="light")
    return trees


class DiffUiTreesTests(unittest.TestCase):
    def test_clean_demo_trees_pass_with_declared_diffs(self) -> None:
        trees = _make_three_trees()
        errors, rows = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertEqual(errors, [])
        display_row = next(r for r in rows if r["tab"] == "display")
        self.assertGreaterEqual(int(display_row["declared_diffs"]), 3)

    def test_label_mismatch_fails(self) -> None:
        trees = _make_three_trees()
        trees["macos"]["tabs"][0]["sections"][0]["controls"][0]["title"] = "Wrong Label"
        trees["linux"]["backButton"]["label"] = "Return"
        errors, _ = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertTrue(any("control[display/screen/resolution].title" in e for e in errors), errors)
        self.assertTrue(any("backButton.label" in e for e in errors), errors)

    def test_order_mismatch_fails(self) -> None:
        trees = _make_three_trees()
        ctrls = trees["windows"]["tabs"][0]["sections"][0]["controls"]
        ctrls[0], ctrls[1] = ctrls[1], ctrls[0]
        errors, _ = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertTrue(any("relative order mismatch" in e for e in errors), errors)

    def test_state_and_formatted_value_mismatch_fail(self) -> None:
        trees = _make_three_trees()
        trees["linux"]["tabs"][1]["sections"][0]["controls"][1]["enabled"] = False
        trees["macos"]["tabs"][0]["sections"][0]["controls"][2]["formattedValue"] = "Off"
        errors, _ = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertTrue(any(".enabled: mismatch" in e for e in errors), errors)
        self.assertTrue(any(".formattedValue: mismatch" in e for e in errors), errors)

    def test_undeclared_extra_control_and_choice_fail(self) -> None:
        trees = _make_three_trees()
        extra = copy.deepcopy(trees["windows"]["tabs"][0]["sections"][0]["controls"][0])
        extra["id"] = "sneaky_extra"
        extra["tabOrder"] = len(trees["windows"]["tabs"][0]["sections"][0]["controls"])
        trees["windows"]["tabs"][0]["sections"][0]["controls"].append(extra)
        trees["linux"]["tabs"][0]["sections"][1]["controls"][0]["choices"].append({"value": 99, "label": "Secret"})
        errors, _ = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertTrue(any("sneaky_extra" in e for e in errors), errors)
        self.assertTrue(any("choice display/graphics/anti_aliasing" in e for e in errors), errors)

    def test_missing_a11y_and_broken_tab_order_fail(self) -> None:
        trees = _make_three_trees()
        trees["windows"]["tabs"][0]["sections"][0]["controls"][0]["accessibleLabel"] = ""
        trees["macos"]["tabs"][0]["sections"][0]["controls"][1]["tabOrder"] = 99
        errors, _ = diff_ui_trees.diff_trees(trees, DEMO_DIR, STD_PATH)
        self.assertTrue(any("accessibleLabel" in e for e in errors), errors)
        self.assertTrue(any("visible tabOrder" in e for e in errors), errors)

    def test_two_platform_order_mismatch_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            mdir = Path(td) / "manifest"
            mdir.mkdir()
            launcher = __import__("json").loads((DEMO_DIR / "launcher.json").read_text(encoding="utf-8"))
            screen_ctrls = launcher["tabs"][0]["sections"][0]["controls"]
            for cid in ("win_lin_a", "win_lin_b"):
                screen_ctrls.append(
                    {
                        "id": cid,
                        "type": "toggle",
                        "titleKey": "control.gamescope.title",
                        "default": False,
                        "platforms": ["windows", "linux"],
                        "platformReason": "Shared by Windows and Linux only.",
                        "bind": {"driver": "launcher_json", "key": f"display.{cid}"},
                    }
                )
            (mdir / "launcher.json").write_text(__import__("json").dumps(launcher), encoding="utf-8")
            for fname in ("strings.json", "hosting-options.json", "psylaunch.lock.json"):
                (mdir / fname).write_text((DEMO_DIR / fname).read_text(encoding="utf-8"), encoding="utf-8")
            trees: dict[str, dict] = {}
            for plat in ("windows", "macos", "linux"):
                data_dir = Path(td) / plat / "data"
                game_dir = Path(td) / plat / "game"
                data_dir.mkdir(parents=True)
                game_dir.mkdir(parents=True)
                (game_dir / "skyline_data.pak").write_bytes(b"")
                manifest = load_manifest(mdir, platform=plat, environment="native", std_catalog_path=STD_PATH)
                session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir)
                trees[plat] = build_ui_tree(session, theme="light")
            # Swap win_lin_a and win_lin_b on linux relative to windows (absent on macos)
            l_ctrls = trees["linux"]["tabs"][0]["sections"][0]["controls"]
            idx_a = next(i for i, c in enumerate(l_ctrls) if c["id"] == "win_lin_a")
            idx_b = next(i for i, c in enumerate(l_ctrls) if c["id"] == "win_lin_b")
            l_ctrls[idx_a], l_ctrls[idx_b] = l_ctrls[idx_b], l_ctrls[idx_a]
            errors, _ = diff_ui_trees.diff_trees(trees, mdir, STD_PATH)
            self.assertTrue(
                any("relative order mismatch between windows and linux" in e for e in errors),
                errors,
            )


if __name__ == "__main__":
    unittest.main()
