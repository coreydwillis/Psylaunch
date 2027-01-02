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

                pong = PsyNetClient.ping_server("127.0.0.1", port, "demo", timeout_seconds=1.5)
                self.assertTrue(pong.ok, f"Expected PING to succeed, got error={pong.error_code}")
                self.assertEqual(pong.public_rooms, 0)

                bad_ping = PsyNetClient.ping_server("127.0.0.1", port, "unknown_game", timeout_seconds=1.5)
                self.assertFalse(bad_ping.ok)
                self.assertEqual(bad_ping.error_code, "unsupported_game")

                missing = PsyNetClient.lookup_room("127.0.0.1", port, "demo", "NOPE-99", timeout_seconds=1.5, protocol_version=1)
                self.assertFalse(missing.ok)
                self.assertEqual(missing.error_code, "not_found")

                with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as host_sock:
                    host_sock.settimeout(1.5)
                    host_sock.sendto(b"PSYRELAY1|PROVE", ("127.0.0.1", port))
                    prove_reply, _ = host_sock.recvfrom(512)
                    parts = prove_reply.decode("utf-8", errors="replace").strip().split("|")
                    if len(parts) >= 3 and parts[1] == "LIST_CHALLENGE":
                        reg_msg = f"PSYRELAY1|REGISTER3|TEST-42|2|8|coop|HUB|HostOne|1|0|Contract Room|demo|1|{parts[2]}"
                    else:
                        reg_msg = "PSYRELAY1|REGISTER3|TEST-42|2|8|coop|HUB|HostOne|1|0|Contract Room|demo|1"
                    host_sock.sendto(reg_msg.encode("utf-8"), ("127.0.0.1", port))
                    reg_reply, _ = host_sock.recvfrom(512)
                    self.assertTrue(reg_reply.startswith(b"PSYRELAY1|REGISTERED|TEST-42|"), reg_reply)

                found = PsyNetClient.lookup_room("127.0.0.1", port, "demo", "TEST-42", timeout_seconds=1.5, protocol_version=1)
                self.assertTrue(found.ok, f"Expected LOOKUP3 to find TEST-42, got error={found.error_code}")
                self.assertIsNotNone(found.lobby)
                assert found.lobby is not None
                self.assertEqual(found.lobby.code, "TEST-42")
                self.assertEqual(found.lobby.players, 2)
                self.assertTrue(found.lobby.is_compatible)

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
