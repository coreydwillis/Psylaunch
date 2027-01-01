"""Tests for Gate 5 consumer canary configuration and runner."""
from __future__ import annotations

from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "tools"))

import run_gate5_canaries  # noqa: E402


class TestGate5Canaries(unittest.TestCase):
    def test_canaries_config_valid_and_lint_passes(self) -> None:
        cfg = ROOT / "canaries" / "canaries.json"
        self.assertTrue(cfg.is_file())
        enabled = run_gate5_canaries.load_canaries(cfg)
        self.assertGreaterEqual(len(enabled), 2)
        for entry in enabled:
            mdir = ROOT / entry["manifestDir"]
            self.assertTrue((mdir / "launcher.json").is_file(), f"Missing {mdir}")
            run_gate5_canaries.run_canary_lint(mdir)

    def test_validate_github_canary_allowlist_and_sha(self) -> None:
        sha = "a" * 40
        self.assertEqual(
            run_gate5_canaries.validate_github_canary(
                {"id": "bt", "repo": "coreydwillis/brain-tumbler", "commit": sha}
            ),
            ("coreydwillis/brain-tumbler", sha),
        )
        with self.assertRaises(ValueError):
            run_gate5_canaries.validate_github_canary(
                {"id": "evil", "repo": "evil/untrusted", "commit": sha}
            )
        with self.assertRaises(ValueError):
            run_gate5_canaries.validate_github_canary(
                {"id": "bt", "repo": "coreydwillis/brain-tumbler", "commit": "main"}
            )


if __name__ == "__main__":
    unittest.main()
