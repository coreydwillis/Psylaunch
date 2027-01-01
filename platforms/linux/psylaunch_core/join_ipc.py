"""Invite handoff, Discord Local IPC (no SDK), and CLI URI extraction."""
from __future__ import annotations

from datetime import datetime, timezone
import json
import os
from pathlib import Path
import socket
import struct
import threading
import time
from typing import Any, Callable, Mapping, Sequence
import uuid

from .psynet_client import PsyNetEndpoint, PsyNetInvite, parse_psynet_invite

DISCORD_OP_HANDSHAKE = 0
DISCORD_OP_FRAME = 1
DISCORD_OP_CLOSE = 2
DISCORD_OP_PING = 3
DISCORD_OP_PONG = 4
DISCORD_MAX_FRAME_BYTES = 65536


def build_join_session_payload(
    invite: PsyNetInvite,
    *,
    game_id: str = "demo",
    protocol_version: int = 1,
    now_utc: datetime | None = None,
) -> dict[str, Any]:
    """Build a valid psynet-session.json payload for handing a join invite to a running game."""
    pv = max(1, int(protocol_version))
    now = now_utc or datetime.now(timezone.utc)
    room: dict[str, Any] = {"code": invite.code}
    if invite.fingerprint:
        room["fingerprint"] = invite.fingerprint
    return {
        "schemaVersion": 1,
        "gameId": game_id,
        "protocolVersion": pv,
        "role": "join",
        "server": {
            "host": invite.host,
            "port": invite.port,
        },
        "room": room,
        "createdAtUtc": now.astimezone(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }


def build_join_launch_invite(invite: PsyNetInvite) -> dict[str, Any]:
    """Build the invite dict passed to RuntimeSession.assemble_launch_plan(launch_mode='multiplayer_join')."""
    out: dict[str, Any] = {
        "code": invite.code,
        "host": invite.host,
        "port": invite.port,
        "server": invite.server,
    }
    if invite.fingerprint:
        out["fingerprint"] = invite.fingerprint
    if invite.scheme:
        out["scheme"] = invite.scheme
    return out


def invite_uses_custom_server(invite: PsyNetInvite, configured: PsyNetEndpoint | None) -> bool:
    if configured is None:
        return True
    return (invite.host.lower(), invite.port) != (configured.host.lower(), configured.port)


def extract_invite_arg(
    argv: Sequence[str],
    allowed_schemes: Sequence[str] | None = None,
) -> PsyNetInvite | None:
    """Extract a validated join invite from CLI arguments (--join <val>, --join=<val>, or <scheme>://...)."""
    i = 0
    while i < len(argv):
        arg = str(argv[i])
        if arg == "--join" and i + 1 < len(argv):
            return parse_psynet_invite(str(argv[i + 1]), allowed_schemes=allowed_schemes)
        if arg.startswith("--join="):
            return parse_psynet_invite(arg[len("--join="):], allowed_schemes=allowed_schemes)
        if "://" in arg:
            parsed = parse_psynet_invite(arg, allowed_schemes=allowed_schemes)
            if parsed is not None:
                return parsed
        i += 1
    return None


def encode_discord_frame(opcode: int, payload: Mapping[str, Any]) -> bytes:
    body = json.dumps(payload, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
    if len(body) > DISCORD_MAX_FRAME_BYTES:
        raise ValueError("Discord IPC frame exceeds 65536 bytes")
    return struct.pack("<II", opcode, len(body)) + body


def decode_discord_frame(data: bytes) -> tuple[int, dict[str, Any], int] | None:
    if len(data) < 8:
        return None
    opcode, length = struct.unpack("<II", data[:8])
    if length > DISCORD_MAX_FRAME_BYTES or len(data) < 8 + length:
        return None
    try:
        obj = json.loads(data[8 : 8 + length].decode("utf-8"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None
    if not isinstance(obj, dict):
        return None
    return opcode, obj, 8 + length


def parse_discord_activity_join(
    payload: Mapping[str, Any],
    allowed_schemes: Sequence[str] | None = None,
) -> PsyNetInvite | None:
    if payload.get("cmd") != "DISPATCH" or payload.get("evt") != "ACTIVITY_JOIN":
        return None
    data = payload.get("data")
    if not isinstance(data, Mapping):
        return None
    secret = data.get("secret")
    if not isinstance(secret, str):
        return None
    return parse_psynet_invite(secret, allowed_schemes=allowed_schemes)


def candidate_discord_ipc_paths(env: Mapping[str, str] | None = None) -> list[str]:
    env_map = env if env is not None else os.environ
    dirs: list[str] = []
    for key in ("XDG_RUNTIME_DIR", "TMPDIR", "TMP", "TEMP"):
        val = (env_map.get(key) or "").strip()
        if val and val not in dirs:
            dirs.append(val)
    if "/tmp" not in dirs:
        dirs.append("/tmp")
    paths: list[str] = []
    for d in dirs:
        for idx in range(10):
            paths.append(str(Path(d) / f"discord-ipc-{idx}"))
    return paths


class DiscordJoinListener:
    """Lightweight local Discord IPC listener for ACTIVITY_JOIN events (no SDK)."""

    def __init__(
        self,
        app_id: str,
        on_invite: Callable[[PsyNetInvite], None],
        *,
        allowed_schemes: Sequence[str] | None = None,
        ipc_paths: Sequence[str] | None = None,
    ) -> None:
        self.app_id = app_id.strip()
        self.on_invite = on_invite
        self.allowed_schemes = list(allowed_schemes) if allowed_schemes is not None else None
        self.ipc_paths = list(ipc_paths) if ipc_paths is not None else None
        self._stop = threading.Event()
        self._thread: threading.Thread | None = None

    def start(self) -> None:
        if not self.app_id or not self.app_id.isdigit() or self._thread is not None:
            return
        self._stop.clear()
        self._thread = threading.Thread(target=self._run, name="psylaunch-discord-ipc", daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._stop.set()
        if self._thread is not None:
            self._thread.join(timeout=1.0)
            self._thread = None

    def _run(self) -> None:
        while not self._stop.is_set():
            paths = self.ipc_paths if self.ipc_paths is not None else candidate_discord_ipc_paths()
            connected = False
            for path in paths:
                if self._stop.is_set():
                    return
                if not os.path.exists(path):
                    continue
                try:
                    self._serve_socket(path)
                    connected = True
                    break
                except OSError:
                    continue
            if self._stop.wait(2.0 if not connected else 1.0):
                return

    def _serve_socket(self, path: str) -> None:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as sock:
            sock.settimeout(1.0)
            sock.connect(path)
            sock.sendall(encode_discord_frame(DISCORD_OP_HANDSHAKE, {"v": 1, "client_id": self.app_id}))
            buf = bytearray()
            subscribed = False
            while not self._stop.is_set():
                try:
                    chunk = sock.recv(4096)
                except socket.timeout:
                    continue
                if not chunk:
                    return
                buf.extend(chunk)
                while True:
                    decoded = decode_discord_frame(bytes(buf))
                    if decoded is None:
                        break
                    opcode, payload, consumed = decoded
                    del buf[:consumed]
                    if opcode == DISCORD_OP_CLOSE:
                        return
                    if opcode == DISCORD_OP_PING:
                        sock.sendall(encode_discord_frame(DISCORD_OP_PONG, payload))
                        continue
                    if opcode == DISCORD_OP_FRAME:
                        if not subscribed and payload.get("cmd") == "DISPATCH" and payload.get("evt") == "READY":
                            subscribed = True
                            sock.sendall(
                                encode_discord_frame(
                                    DISCORD_OP_FRAME,
                                    {
                                        "cmd": "SUBSCRIBE",
                                        "evt": "ACTIVITY_JOIN",
                                        "args": {},
                                        "nonce": str(uuid.uuid4()),
                                    },
                                )
                            )
                        invite = parse_discord_activity_join(payload, allowed_schemes=self.allowed_schemes)
                        if invite is not None:
                            self.on_invite(invite)
