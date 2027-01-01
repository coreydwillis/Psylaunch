#!/usr/bin/env python3
"""Run Gate 5 consumer canary checks (Gate 1 lint, UI-tree dump, and --play --dry-run)."""
from __future__ import annotations

import argparse
import json
from pathlib import Path
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]


def load_canaries(config_path: Path) -> list[dict]:
    data = json.loads(config_path.read_text(encoding="utf-8"))
    if not isinstance(data, dict) or data.get("schemaVersion") != 1:
        raise ValueError("canaries.json requires schemaVersion == 1")
    return [c for c in data.get("canaries", []) if c.get("enabled") is True]


def run_canary_lint(manifest_dir: Path) -> None:
    subprocess.run(
        [sys.executable, str(ROOT / "tools" / "lint_manifest.py"), str(manifest_dir)],
        cwd=str(ROOT),
        check=True,
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run Gate 5 consumer canary checks")
    parser.add_argument("--config", default=str(ROOT / "canaries" / "canaries.json"))
    parser.add_argument("--platform", choices=("linux", "macos", "windows"), default="linux")
    parser.add_argument("--bin", default=None, help="Path to platform shell binary (for macos/windows)")
    parser.add_argument("--checkouts-dir", default=str(ROOT / ".canary-checkouts"), help="Base directory containing checked-out github canaries")
    parser.add_argument("--out-dir", default="canary-out")
    args = parser.parse_args(argv)

    out_dir = Path(args.out_dir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    checkouts_dir = Path(args.checkouts_dir).resolve()
    canaries = load_canaries(Path(args.config))
    if not canaries:
        print("No enabled Gate 5 canaries configured.")
        return 0

    for entry in canaries:
        cid = entry["id"]
        if entry.get("type") == "github":
            mdir = (checkouts_dir / cid / entry["manifestDir"]).resolve()
        else:
            mdir = Path(entry["manifestDir"])
            if not mdir.is_absolute():
                mdir = (ROOT / mdir).resolve()
        if not (mdir / "launcher.json").is_file():
            raise FileNotFoundError(f"Enabled Gate 5 canary {cid} missing manifest: {mdir / 'launcher.json'}")

        print(f"=== Gate 5 Canary: {cid} ({args.platform}) ===")
        run_canary_lint(mdir)

        tree_out = out_dir / f"ui-tree-{cid}-{args.platform}.json"
        plan_out = out_dir / f"launch-plan-{cid}-{args.platform}.json"

        if args.platform == "linux":
            cmd_base = [sys.executable, str(ROOT / "platforms" / "linux" / "psylaunch-linux")]
        else:
            if not args.bin:
                raise SystemExit(f"--bin is required for platform {args.platform}")
            cmd_base = [args.bin]

        subprocess.run(
            cmd_base + ["--demo", str(mdir), "--theme", "light", "--dump-ui-tree", str(tree_out)],
            cwd=str(ROOT),
            check=True,
        )
        subprocess.run(
            cmd_base + ["--demo", str(mdir), "--play", "--dry-run", "--launch-plan-out", str(plan_out)],
            cwd=str(ROOT),
            check=True,
        )
        if not tree_out.is_file() or not plan_out.is_file():
            raise RuntimeError(f"Canary {cid} did not produce expected outputs")

    print(f"OK Gate 5 ({args.platform}): {len(canaries)} canary(s) passed")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
