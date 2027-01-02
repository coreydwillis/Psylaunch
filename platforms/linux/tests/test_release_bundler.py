"""Tests for deterministic release bundling, psylaunch_fetch.py, and arch-aware asset selection."""
from __future__ import annotations

import hashlib
import io
import json
import os
from pathlib import Path
import sys
import tarfile
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "platforms" / "linux"))
sys.path.insert(0, str(ROOT / "tools"))

import build_release_tarball  # noqa: E402
import psylaunch_fetch  # noqa: E402
from psylaunch_core.updater import ReleaseAsset, ReleaseUpdate, select_platform_asset  # noqa: E402


class TestReleaseBundlerAndFetch(unittest.TestCase):
    def test_deterministic_tarball_and_fetch_roundtrip(self) -> None:
        commit = "a" * 40
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            d1 = td_path / "dist1"
            d2 = td_path / "dist2"
            tb1, sha1 = build_release_tarball.build_tarball(ROOT, d1, version="0.1.0", commit=commit)
            tb2, sha2 = build_release_tarball.build_tarball(ROOT, d2, version="0.1.0", commit=commit)
            self.assertEqual(sha1, sha2)
            self.assertEqual(tb1.read_bytes(), tb2.read_bytes())

            lock_path = td_path / "psylaunch.lock.json"
            new_lock = psylaunch_fetch.update_lock(lock_path, version="0.1.0", repo="coreydwillis/Psylaunch", tarball_path=tb1)
            self.assertEqual(new_lock["schemaVersion"], 1)
            self.assertEqual(new_lock["commit"], commit)
            self.assertEqual(new_lock["sha256"], sha1)

            dest = td_path / "vendor" / "psylaunch"
            out = psylaunch_fetch.fetch_psylaunch(lock_path, dest, release_mode=True, tarball_path=tb1)
            self.assertTrue((out / "VERSION").is_file())
            self.assertTrue((out / "core" / "std_controls.json").is_file())

            # Tampered sha256 fails before extraction
            bad_lock = dict(new_lock, sha256="b" * 64)
            bad_lock_path = td_path / "bad.lock.json"
            bad_lock_path.write_text(json.dumps(bad_lock), encoding="utf-8")
            with self.assertRaises(psylaunch_fetch.FetchError):
                psylaunch_fetch.fetch_psylaunch(bad_lock_path, td_path / "bad_dest", tarball_path=tb1)

            # All-zero placeholder rejected
            zero_lock = dict(new_lock, commit="0" * 40)
            zero_path = td_path / "zero.lock.json"
            zero_path.write_text(json.dumps(zero_lock), encoding="utf-8")
            with self.assertRaises(psylaunch_fetch.FetchError):
                psylaunch_fetch.fetch_psylaunch(zero_path, td_path / "zero_dest", tarball_path=tb1)

    def test_psylaunch_path_override_and_release_refusal(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            lock_path = td_path / "psylaunch.lock.json"
            lock_path.write_text("{}", encoding="utf-8")
            prev = os.environ.get("PSYLAUNCH_PATH")
            os.environ["PSYLAUNCH_PATH"] = str(ROOT)
            try:
                out = psylaunch_fetch.fetch_psylaunch(lock_path, td_path / "dest", release_mode=False)
                self.assertEqual(out, ROOT.resolve())
                with self.assertRaises(psylaunch_fetch.FetchError):
                    psylaunch_fetch.fetch_psylaunch(lock_path, td_path / "dest", release_mode=True)
            finally:
                if prev is None:
                    os.environ.pop("PSYLAUNCH_PATH", None)
                else:
                    os.environ["PSYLAUNCH_PATH"] = prev

    def test_rejects_tarball_path_traversal(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            tb = td_path / "evil.tar.gz"
            with tarfile.open(tb, "w:gz") as tf:
                ti = tarfile.TarInfo(name="pkg/../../escape.txt")
                data = b"pwn"
                ti.size = len(data)
                tf.addfile(ti, io.BytesIO(data))
            sha = hashlib.sha256(tb.read_bytes()).hexdigest()
            lock_path = td_path / "psylaunch.lock.json"
            lock_path.write_text(
                json.dumps({"schemaVersion": 1, "repo": "coreydwillis/Psylaunch", "version": "0.1.0", "commit": "a" * 40, "sha256": sha}),
                encoding="utf-8",
            )
            with self.assertRaises(psylaunch_fetch.FetchError):
                psylaunch_fetch.fetch_psylaunch(lock_path, td_path / "dest", tarball_path=tb)

    def test_arch_aware_asset_selection(self) -> None:
        upd = ReleaseUpdate(
            tag="v1.2.0",
            title="v1.2.0",
            notes="",
            html_url="https://github.com/coreydwillis/Psylaunch/releases/tag/v1.2.0",
            assets=(
                ReleaseAsset("demo-1.2.0-macos-x64.dmg", "https://github.com/a/b/1", 10),
                ReleaseAsset("demo-1.2.0-macos-arm64.dmg", "https://github.com/a/b/2", 10),
                ReleaseAsset("demo-1.2.0-windows-x64.exe", "https://github.com/a/b/3", 10),
                ReleaseAsset("demo-1.2.0-linux-x86_64.tar.xz", "https://github.com/a/b/4", 10),
            ),
        )
        self.assertEqual(select_platform_asset(upd, "macos", "demo-", arch="arm64").name, "demo-1.2.0-macos-arm64.dmg")
        self.assertEqual(select_platform_asset(upd, "macos", "demo-", arch="x64").name, "demo-1.2.0-macos-x64.dmg")
        self.assertEqual(select_platform_asset(upd, "windows", "demo-", arch="x64").name, "demo-1.2.0-windows-x64.exe")
        self.assertIsNone(select_platform_asset(upd, "windows", "demo-", arch="arm64"))

    def test_semver_and_resolve_latest_version(self) -> None:
        self.assertLess(psylaunch_fetch.parse_semver_key("0.2.0-alpha.1"), psylaunch_fetch.parse_semver_key("0.2.0-beta.1"))
        self.assertLess(psylaunch_fetch.parse_semver_key("0.2.0-beta.1"), psylaunch_fetch.parse_semver_key("0.2.0-rc.1"))
        self.assertLess(psylaunch_fetch.parse_semver_key("0.2.0-rc.1"), psylaunch_fetch.parse_semver_key("0.2.0"))
        self.assertIsNone(psylaunch_fetch.parse_semver_key("0.2.0+build.1"))

        releases = [
            {"tag_name": "v0.3.0", "draft": True, "prerelease": False},
            {"tag_name": "v0.2.0-rc.1", "draft": False, "prerelease": True},
            {"tag_name": "v0.2.0-beta.2", "draft": False, "prerelease": True},
            {"tag_name": "v0.2.0-alpha.1", "draft": False, "prerelease": True},
            {"tag_name": "v0.1.0", "draft": False, "prerelease": False},
            {"tag_name": "v0.0.9", "draft": False, "prerelease": False},
            {"tag_name": "not-semver", "draft": False, "prerelease": False},
        ]
        self.assertEqual(psylaunch_fetch.resolve_latest_version("coreydwillis/Psylaunch", channel="stable", fetcher=lambda _u: releases), "0.1.0")
        self.assertEqual(psylaunch_fetch.resolve_latest_version("coreydwillis/Psylaunch", channel="prerelease", fetcher=lambda _u: releases), "0.2.0-rc.1")

        releases_with_stable = list(releases) + [{"tag_name": "v0.2.0", "draft": False, "prerelease": False}]
        self.assertEqual(psylaunch_fetch.resolve_latest_version("coreydwillis/Psylaunch", channel="prerelease", fetcher=lambda _u: releases_with_stable), "0.2.0")

        page1 = [{"tag_name": f"v0.2.0-beta.{i}", "draft": False, "prerelease": True} for i in range(1, 101)]
        page2 = [{"tag_name": "v0.1.5", "draft": False, "prerelease": False}]
        def paged_fetcher(url: str):
            if url.endswith("&page=1"):
                return page1
            if url.endswith("&page=2"):
                return page2
            return []
        self.assertEqual(psylaunch_fetch.resolve_latest_version("coreydwillis/Psylaunch", channel="stable", fetcher=paged_fetcher), "0.1.5")
        self.assertEqual(psylaunch_fetch.resolve_latest_version("coreydwillis/Psylaunch", channel="prerelease", fetcher=paged_fetcher), "0.2.0-beta.100")

    def test_update_cli_latest_and_github_output(self) -> None:
        from unittest import mock

        commit = "c" * 40
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            dist = td_path / "dist"
            tb, _ = build_release_tarball.build_tarball(ROOT, dist, version="0.1.0", commit=commit)
            lock_path = td_path / "nested" / "psylaunch.lock.json"
            gh_out = td_path / "gh_output.txt"

            with mock.patch.object(psylaunch_fetch, "resolve_latest_version", return_value="0.1.0"):
                rc = psylaunch_fetch.main([
                    "update",
                    "--latest",
                    "--channel", "stable",
                    "--repo", "coreydwillis/Psylaunch",
                    "--lock", str(lock_path),
                    "--tarball", str(tb),
                    "--write-github-output", str(gh_out),
                ])
            self.assertEqual(rc, 0)
            self.assertTrue(lock_path.is_file())
            out_text = gh_out.read_text(encoding="utf-8")
            self.assertIn("changed=true\n", out_text)
            self.assertIn("tag=v0.1.0\n", out_text)

            gh_out_2 = td_path / "gh_output_2.txt"
            with mock.patch.object(psylaunch_fetch, "resolve_latest_version", return_value="0.1.0"):
                rc2 = psylaunch_fetch.main([
                    "update",
                    "--latest",
                    "--channel", "stable",
                    "--lock", str(lock_path),
                    "--write-github-output", str(gh_out_2),
                ])
            self.assertEqual(rc2, 0)
            self.assertIn("changed=false\n", gh_out_2.read_text(encoding="utf-8"))
            self.assertIn("previous_version=0.1.0\n", gh_out_2.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
