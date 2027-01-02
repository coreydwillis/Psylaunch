"""End-to-end packaged app, update, rollback, and failure recovery tests."""
from __future__ import annotations

import functools
import hashlib
import http.server
import json
import os
from pathlib import Path
import shutil
import socketserver
import subprocess
import sys
import tarfile
import tempfile
import threading
import unittest
import urllib.request

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "platforms" / "linux"))

from psylaunch_core.updater import (  # noqa: E402
    ReleaseAsset,
    ReleaseUpdate,
    UpdateTransactionManager,
    detect_install_mode,
    verify_and_download_asset,
)


def _copy_demo_with_version(dest: Path, version: str) -> None:
    shutil.copytree(ROOT / "demo-game", dest)
    m_path = dest / "launcher.json"
    m = json.loads(m_path.read_text(encoding="utf-8"))
    m["product"]["version"] = version
    m_path.write_text(json.dumps(m, indent=2) + "\n", encoding="utf-8")


def _extract_tar_xz(tar_path: Path, out_dir: Path) -> Path:
    with tarfile.open(tar_path, "r:xz") as tf:
        tf.extractall(out_dir)
    prefix = tar_path.name.removesuffix(".tar.xz")
    return out_dir / prefix


class TestE2EUpdateRollback(unittest.TestCase):
    def test_packaged_app_play_update_rollback_and_failures(self) -> None:
        pkg_script = ROOT / "packaging" / "linux" / "package_linux.sh"
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            src_v1 = td_path / "src_v1"
            src_v2 = td_path / "src_v2"
            _copy_demo_with_version(src_v1, "0.1.0")
            _copy_demo_with_version(src_v2, "0.2.0")

            dist_dir = td_path / "release_feed"
            r1 = subprocess.run(["bash", str(pkg_script), str(src_v1), str(ROOT), str(dist_dir)], capture_output=True, text=True, check=True)
            r2 = subprocess.run(["bash", str(pkg_script), str(src_v2), str(ROOT), str(dist_dir)], capture_output=True, text=True, check=True)
            tar_v1 = Path(r1.stdout.strip().splitlines()[-1])
            tar_v2 = Path(r2.stdout.strip().splitlines()[-1])
            sha_v2 = hashlib.sha256(tar_v2.read_bytes()).hexdigest()

            # Install v0.1.0 into a path containing spaces and non-English characters
            install_parent = td_path / "Games 日本語 Space"
            install_parent.mkdir(parents=True)
            v1_extracted = _extract_tar_xz(tar_v1, td_path / "ext_v1")
            install_dir = install_parent / "Skyline"
            shutil.move(str(v1_extracted), str(install_dir))

            data_dir = td_path / "data"
            game_dir = td_path / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (data_dir / "settings.json").write_text(json.dumps({"sound": {"master_volume": 77}}), encoding="utf-8")

            # Verify packaged app runs --play --dry-run WITHOUT --demo or --manifest
            plan_out = td_path / "packaged-plan.json"
            launcher_bin = install_dir / "skyline_sample"
            play_res = subprocess.run(
                [
                    str(launcher_bin),
                    "--data-dir", str(data_dir),
                    "--game-dir", str(game_dir),
                    "--play", "--dry-run",
                    "--launch-plan-out", str(plan_out),
                ],
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(play_res.returncode, 0, play_res.stderr)
            self.assertTrue(plan_out.is_file())

            # Serve v0.2.0 from a local HTTP server via test-only fetcher
            handler = functools.partial(http.server.SimpleHTTPRequestHandler, directory=str(dist_dir))
            with socketserver.TCPServer(("127.0.0.1", 0), handler) as httpd:
                port = httpd.server_address[1]
                t = threading.Thread(target=httpd.serve_forever, daemon=True)
                t.start()
                try:
                    def _local_test_fetcher(url: str, headers: dict[str, str]) -> tuple[bytes, str]:
                        local_url = url.replace("https://github.com/coreydwillis/Psylaunch/releases/download/v0.2.0/", f"http://127.0.0.1:{port}/")
                        with urllib.request.urlopen(local_url, timeout=5) as resp:
                            return resp.read(), url

                    # 1. Bad checksum rejected without touching v0.1.0
                    bad_dl = td_path / "bad.tar.xz"
                    asset_v2 = ReleaseAsset(
                        tar_v2.name,
                        f"https://github.com/coreydwillis/Psylaunch/releases/download/v0.2.0/{tar_v2.name}",
                        sha_v2,
                    )
                    upd_v2 = ReleaseUpdate("v0.2.0", "v0.2.0", "", "https://github.com/coreydwillis/Psylaunch/releases/tag/v0.2.0", False, (asset_v2,))
                    with self.assertRaises(ValueError):
                        verify_and_download_asset(
                            upd_v2,
                            asset_v2,
                            bad_dl,
                            expected_sha256="0" * 64,
                            fetcher=_local_test_fetcher,
                        )
                    self.assertEqual(json.loads((install_dir / "launcher.json").read_text())["product"]["version"], "0.1.0")

                    # 2. Canceled / truncated download rejected
                    def _truncated_fetcher(url: str, headers: dict[str, str]) -> tuple[bytes, str]:
                        return b"partial-bytes", url

                    with self.assertRaises(ValueError):
                        verify_and_download_asset(
                            upd_v2,
                            asset_v2,
                            td_path / "trunc.tar.xz",
                            expected_sha256=sha_v2,
                            fetcher=_truncated_fetcher,
                        )

                    # 3. Successful verified download + apply v0.2.0 + mark healthy
                    dl_v2 = td_path / "dl_v2.tar.xz"
                    verify_and_download_asset(
                        upd_v2,
                        asset_v2,
                        dl_v2,
                        expected_sha256=sha_v2,
                        fetcher=_local_test_fetcher,
                    )
                    tx = UpdateTransactionManager(data_dir)
                    tx.apply_tar_swap(dl_v2, install_dir, "0.2.0")
                    v2_root = install_dir / tar_v2.name.removesuffix(".tar.xz")
                    if not (install_dir / "launcher.json").is_file() and v2_root.is_dir():
                        # Support both flat and prefixed tarballs
                        for item in v2_root.iterdir():
                            shutil.move(str(item), str(install_dir / item.name))
                        v2_root.rmdir()
                    self.assertEqual(json.loads((install_dir / "launcher.json").read_text())["product"]["version"], "0.2.0")
                    v2_play = subprocess.run(
                        [str(launcher_bin), "--data-dir", str(data_dir), "--game-dir", str(game_dir), "--play", "--dry-run"],
                        capture_output=True, text=True, check=False,
                    )
                    self.assertEqual(v2_play.returncode, 0, v2_play.stderr)
                    tx.mark_startup_healthy()

                    # 4. Failed startup on next update triggers automatic rollback with settings intact
                    tx.apply_tar_swap(tar_v1, install_dir, "0.3.0-bad")
                    # Corrupt packaged manifest so the bad update fails to start
                    (install_dir / "launcher.json").write_text("{invalid", encoding="utf-8")
                    bad_run = subprocess.run(
                        [str(launcher_bin), "--data-dir", str(data_dir), "--game-dir", str(game_dir), "--play", "--dry-run"],
                        capture_output=True, text=True, check=False,
                    )
                    self.assertNotEqual(bad_run.returncode, 0)
                    self.assertEqual(tx.on_startup_check(), "verifying")
                    outcome = tx.on_startup_check()
                    self.assertEqual(outcome, "rolled_back")
                    self.assertEqual(json.loads((install_dir / "launcher.json").read_text())["product"]["version"], "0.2.0")
                    self.assertEqual(json.loads((data_dir / "settings.json").read_text())["sound"]["master_volume"], 77)
                    rb_play = subprocess.run(
                        [str(launcher_bin), "--data-dir", str(data_dir), "--game-dir", str(game_dir), "--play", "--dry-run"],
                        capture_output=True, text=True, check=False,
                    )
                    self.assertEqual(rb_play.returncode, 0, rb_play.stderr)

                    # 5. Read-only install parent fails cleanly without losing v0.2.0
                    ro_parent = td_path / "ro_parent"
                    ro_parent.mkdir()
                    ro_dir = ro_parent / "app"
                    shutil.copytree(install_dir, ro_dir)
                    os.chmod(ro_parent, 0o555)
                    try:
                        with self.assertRaises((PermissionError, OSError)):
                            tx.apply_tar_swap(tar_v1, ro_dir, "0.3.0")
                    finally:
                        os.chmod(ro_parent, 0o755)
                    self.assertEqual(json.loads((ro_dir / "launcher.json").read_text())["product"]["version"], "0.2.0")
                finally:
                    httpd.shutdown()

    def test_readonly_and_system_install_modes(self) -> None:
        self.assertFalse(detect_install_mode(Path("/usr/bin/psylaunch")).can_self_install)
        fp_mode = detect_install_mode(Path("/app/bin/psylaunch"), flatpak_marker_exists=True)
        self.assertTrue(fp_mode.can_self_install)
        self.assertEqual(fp_mode.mode, "flatpak_portal")


if __name__ == "__main__":
    unittest.main()
