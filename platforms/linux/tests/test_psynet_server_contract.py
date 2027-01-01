"""Contract tests against a live psynet_server binary when available."""
from __future__ import annotations

import json
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
import unittest

ROOT = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(ROOT / "platforms" / "linux"))

from psylaunch_core import PsyNetClient  # noqa: E402


def _find_psynet_server_bin() -> Path | None:
    env_bin = os.environ.get("PSYNET_SERVER_BIN", "").strip()
    if env_bin and Path(env_bin).is_file():
        return Path(env_bin)
    local_bin = ROOT.parent / "psynet-server" / "build" / "psynet_server"
    if local_bin.is_file():
        return local_bin
    return None


def _free_udp_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind(("127.0.0.1", 0))
        return int(s.getsockname()[1])


class TestPsyNetServerContract(unittest.TestCase):
    def test_live_psynet_server_contract(self) -> None:
        bin_path = _find_psynet_server_bin()
        if bin_path is None:
            self.skipTest("PSYNET_SERVER_BIN not set and local psynet_server not built")

        port = _free_udp_port()
        with tempfile.TemporaryDirectory() as td:
            proc = subprocess.Popen(
                [str(bin_path), "--port", str(port), "--games", "demo:1", "--name", "Contract Test Relay"],
                cwd=td,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            try:
                res = None
                deadline = time.monotonic() + 5.0
                while time.monotonic() < deadline:
                    res = PsyNetClient.list_lobbies("127.0.0.1", port, "demo", timeout_seconds=0.5, protocol_version=1)
                    if res.ok:
                        break
                    time.sleep(0.1)
                self.assertIsNotNone(res)
                assert res is not None
                self.assertTrue(res.ok, f"Expected LIST3 to succeed, got error={res.error_code}")
                self.assertEqual(res.lobbies, [])

                bad = PsyNetClient.list_lobbies("127.0.0.1", port, "unknown_game", timeout_seconds=1.5, protocol_version=1)
                self.assertFalse(bad.ok)
                self.assertEqual(bad.error_code, "unsupported_game")

                dead_port = _free_udp_port()
                timed_out = PsyNetClient.list_lobbies("127.0.0.1", dead_port, "demo", timeout_seconds=0.25, protocol_version=1)
                self.assertFalse(timed_out.ok)
                self.assertEqual(timed_out.error_code, "offline")
            finally:
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    proc.kill()


if __name__ == "__main__":
    unittest.main()
