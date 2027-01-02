"""PsyNet relay UDP client, server discovery, and invite parsing for Linux."""
from __future__ import annotations

from dataclasses import dataclass, field
import errno
import ipaddress
import os
from pathlib import Path
import re
import socket
import struct
import time
from typing import Any, Callable, Mapping, Sequence
import urllib.request

PSYNET_PROTOCOL_PREFIX = "PSYRELAY1"
PSYNET_DEFAULT_PORT = 27779
PSYNET_MAX_PACKET_BYTES = 512
PSYNET_MAX_INVITE_LENGTH = 512
PSYNET_MAX_ROOMS = 64
PSYNET_SERVER_FILE = "psynet.txt"

_GAME_ID_RE = re.compile(r"^[a-z0-9_-]{1,16}$")
_TOKEN_RE = re.compile(r"^[0-9]{1,20}-[0-9]{1,20}$")
_ROOM_CODE_RE = re.compile(r"^[A-Za-z0-9_-]{1,32}$")
_SCHEME_RE = re.compile(r"^[a-z][a-z0-9+.-]{0,31}$")
_FINGERPRINT_RE = re.compile(r"^[A-Za-z0-9:_-]{1,128}$")
_HOST_RE = re.compile(r"^[A-Za-z0-9.-]{1,253}$")
_IPV6_HOST_RE = re.compile(r"^[0-9A-Fa-f:]{2,45}$")
_HEX_BYTES_RE = re.compile(r"^(?:[0-9a-fA-F]{2})+$")
_LAN_PREFIX_RE = re.compile(r"^[A-Z0-9_-]{2,32}$")

_BIDI_CHARS = {
    "\u061c",
    "\u200e",
    "\u200f",
    "\u202a",
    "\u202b",
    "\u202c",
    "\u202d",
    "\u202e",
    "\u2066",
    "\u2067",
    "\u2068",
    "\u2069",
}


@dataclass(frozen=True)
class PsyNetEndpoint:
    host: str
    port: int
    source: str
    is_custom: bool

    @property
    def formatted(self) -> str:
        return format_host_port(self.host, self.port)


@dataclass(frozen=True)
class PsyNetLobby:
    code: str
    host_ip: str
    port: int
    players: int
    max_players: int
    mode: str
    level: str
    host_name: str
    has_password: bool
    server_name: str
    version: int
    ping_ms: int | None = None
    is_compatible: bool = True
    is_lan: bool = False


@dataclass(frozen=True)
class PsyNetListResult:
    ok: bool
    lobbies: list[PsyNetLobby] = field(default_factory=list)
    expected_count: int = 0
    error_code: str | None = None
    error_string_key: str | None = None
    min_version: str | None = None
    retried: bool = False


@dataclass(frozen=True)
class PsyNetPingResult:
    ok: bool
    latency_ms: int = 0
    public_rooms: int = 0
    total_rooms: int = 0
    server_name: str = ""
    motd: str = ""
    error_code: str | None = None
    error_string_key: str | None = None


@dataclass(frozen=True)
class PsyNetLookupResult:
    ok: bool
    lobby: PsyNetLobby | None = None
    room_game: str = ""
    latency_ms: int = 0
    error_code: str | None = None
    error_string_key: str | None = None
    min_version: str | None = None


@dataclass(frozen=True)
class UdpPortCheckResult:
    available: bool
    port: int
    error_code: str | None = None
    detail: str = ""


@dataclass(frozen=True)
class HostProbeResult:
    reachable: bool
    status_code: str
    latency_ms: int = 0
    response_hex: str = ""
    detail: str = ""


@dataclass(frozen=True)
class PsyNetInvite:
    code: str
    host: str
    port: int
    fingerprint: str | None = None
    scheme: str | None = None

    @property
    def server(self) -> str:
        return format_host_port(self.host, self.port)


def sanitize_psynet_text(value: str, max_len: int = 64) -> str:
    """Strip ASCII control chars and Unicode bidi overrides from untrusted strings."""
    cleaned: list[str] = []
    for ch in value:
        code = ord(ch)
        if code < 0x20 or code == 0x7F or ch in _BIDI_CHARS:
            continue
        cleaned.append(ch)
        if len(cleaned) >= max_len:
            break
    return "".join(cleaned).strip()


def _sanitize_utf8_exact(value: str, max_bytes: int) -> str | None:
    cleaned = sanitize_psynet_text(value, max_len=max_bytes * 2)
    if len(cleaned.encode("utf-8")) > max_bytes:
        return None
    return cleaned


def format_host_port(host: str, port: int) -> str:
    if ":" in host and not host.startswith("["):
        return f"[{host}]:{port}"
    return f"{host}:{port}"


def _is_valid_host(host: str) -> bool:
    if not host or any(ord(c) < 0x20 or ord(c) == 0x7F or c in "/\\?#@ \t" for c in host):
        return False
    if ":" in host:
        return bool(_IPV6_HOST_RE.match(host))
    return bool(_HOST_RE.match(host))


def parse_host_port(raw: str, default_port: int = PSYNET_DEFAULT_PORT) -> tuple[str, int] | None:
    if not raw or len(raw) > 300:
        return None
    text = raw.strip()
    if not text or any(ord(c) < 0x20 or ord(c) == 0x7F or c.isspace() for c in text):
        return None

    host = ""
    port = default_port
    if text.startswith("["):
        end = text.find("]")
        if end <= 1:
            return None
        host = text[1:end]
        rest = text[end + 1 :]
        if rest:
            if not rest.startswith(":"):
                return None
            port_str = rest[1:]
            if not port_str.isdigit():
                return None
            port = int(port_str)
    elif text.count(":") == 1:
        host, port_str = text.split(":", 1)
        if not port_str.isdigit():
            return None
        port = int(port_str)
    elif text.count(":") >= 2:
        host = text
        port = default_port
    else:
        host = text
        port = default_port

    if not _is_valid_host(host):
        return None
    if port < 1 or port > 65535:
        return None
    return host, port


class _NoRedirectHandler(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req: Any, fp: Any, code: int, msg: str, headers: Any, newurl: str) -> None:
        return None


def _default_https_fetch(url: str, max_bytes: int = 4096, timeout_seconds: float = 2.0) -> str | None:
    if not url.startswith("https://"):
        return None
    req = urllib.request.Request(url, headers={"User-Agent": "Psylaunch"})
    opener = urllib.request.build_opener(_NoRedirectHandler())
    try:
        with opener.open(req, timeout=timeout_seconds) as resp:
            status = getattr(resp, "status", 200)
            if status < 200 or status >= 300:
                return None
            if not str(resp.geturl()).startswith("https://"):
                return None
            raw = resp.read(max_bytes + 1)
            if len(raw) > max_bytes:
                raw = raw[:max_bytes]
            return raw.decode("utf-8", errors="replace")
    except Exception:
        return None


def _parse_server_list_text(text: str) -> tuple[str, int] | None:
    for line in text.splitlines():
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            continue
        return parse_host_port(stripped)
    return None


def discover_psynet_server(
    capabilities: Mapping[str, Any] | None,
    data_dir: Path | str | None = None,
    env: Mapping[str, str] | None = None,
    fetch_url: Callable[[str], str | None] | None = None,
    server_override: str | None = None,
) -> PsyNetEndpoint | None:
    """Resolve relay server: env var -> override -> local psynet.txt -> serverListUrl -> defaultServer."""
    mp = (capabilities or {}).get("multiplayer")
    if not isinstance(mp, Mapping) or mp.get("enabled") is not True:
        return None

    default_raw = str(mp.get("defaultServer") or "").strip()
    default_parsed = parse_host_port(default_raw) if default_raw else None

    env_map = env if env is not None else os.environ
    env_var = str(mp.get("serverEnvVar") or "").strip()
    if env_var:
        env_val = str(env_map.get(env_var) or "").strip()
        if env_val:
            parsed = parse_host_port(env_val)
            if parsed is not None:
                is_custom = default_parsed is None or parsed != default_parsed
                return PsyNetEndpoint(host=parsed[0], port=parsed[1], source="env", is_custom=is_custom)

    override_raw = (server_override or "").strip()
    if override_raw:
        parsed = parse_host_port(override_raw)
        if parsed is not None:
            is_custom = default_parsed is None or parsed != default_parsed
            return PsyNetEndpoint(host=parsed[0], port=parsed[1], source="override", is_custom=is_custom)

    if data_dir is not None:
        psynet_path = Path(data_dir) / PSYNET_SERVER_FILE
        try:
            if psynet_path.is_file() and psynet_path.stat().st_size <= 4096:
                parsed = _parse_server_list_text(psynet_path.read_text(encoding="utf-8", errors="replace"))
                if parsed is not None:
                    is_custom = default_parsed is None or parsed != default_parsed
                    return PsyNetEndpoint(host=parsed[0], port=parsed[1], source="file", is_custom=is_custom)
        except OSError:
            pass

    list_url = str(mp.get("serverListUrl") or "").strip()
    if list_url.startswith("https://"):
        fetcher = fetch_url if fetch_url is not None else _default_https_fetch
        body = fetcher(list_url)
        if body:
            parsed = _parse_server_list_text(body)
            if parsed is not None:
                is_custom = default_parsed is None or parsed != default_parsed
                return PsyNetEndpoint(host=parsed[0], port=parsed[1], source="url", is_custom=is_custom)

    if default_parsed is not None:
        return PsyNetEndpoint(host=default_parsed[0], port=default_parsed[1], source="default", is_custom=False)
    return None


def parse_psynet_invite(
    raw: str,
    default_port: int = PSYNET_DEFAULT_PORT,
    allowed_schemes: Sequence[str] | None = None,
) -> PsyNetInvite | None:
    """Parse CODE@host:port or scheme://host:port/CODE#FINGERPRINT invites."""
    if not isinstance(raw, str):
        return None
    text = raw.strip()
    if not text or len(text) > PSYNET_MAX_INVITE_LENGTH:
        return None
    if any(ord(c) < 0x20 or ord(c) == 0x7F for c in text):
        return None

    if "://" in text:
        scheme_raw, rest = text.split("://", 1)
        scheme = scheme_raw.lower()
        if not _SCHEME_RE.match(scheme):
            return None
        if allowed_schemes is not None and scheme not in {s.lower() for s in allowed_schemes}:
            return None
        fingerprint: str | None = None
        if "#" in rest:
            rest, fp_raw = rest.split("#", 1)
            if not fp_raw or not _FINGERPRINT_RE.match(fp_raw):
                return None
            fingerprint = fp_raw
        if "/" not in rest:
            return None
        authority, path = rest.split("/", 1)
        code = path.strip("/")
        if not code or "/" in code or not _ROOM_CODE_RE.match(code):
            return None
        parsed_hp = parse_host_port(authority, default_port=default_port)
        if parsed_hp is None:
            return None
        return PsyNetInvite(
            code=code,
            host=parsed_hp[0],
            port=parsed_hp[1],
            fingerprint=fingerprint,
            scheme=scheme,
        )

    if "@" in text:
        code, authority = text.split("@", 1)
        fingerprint = None
        if "#" in authority:
            authority, fp_raw = authority.split("#", 1)
            if not fp_raw or not _FINGERPRINT_RE.match(fp_raw):
                return None
            fingerprint = fp_raw
        if not _ROOM_CODE_RE.match(code):
            return None
        parsed_hp = parse_host_port(authority, default_port=default_port)
        if parsed_hp is None:
            return None
        return PsyNetInvite(
            code=code,
            host=parsed_hp[0],
            port=parsed_hp[1],
            fingerprint=fingerprint,
            scheme=None,
        )

    return None


def error_key_for_code(error_code: str) -> str:
    mapping = {
        "unsupported_game": "ui.psynet.unsupported_game",
        "update_required": "ui.psynet.update_required",
        "rate_limit": "ui.psynet.rate_limit",
        "room_closed": "ui.psynet.room_closed",
        "invalid_room": "ui.psynet.invalid_room",
        "blocked_name": "ui.psynet.blocked_name",
        "not_found": "ui.psynet.room_not_found",
        "wrong_game": "ui.psynet.wrong_game",
        "offline": "ui.psynet.offline",
    }
    return mapping.get(error_code, "ui.psynet.offline")


def _parse_strict_uint(raw: str, max_len: int = 10) -> int | None:
    s = raw.strip()
    if not s or len(s) > max_len or not s.isascii() or not s.isdigit():
        return None
    return int(s)


def parse_lobby_packet(packet: str) -> PsyNetLobby | None:
    if not packet or len(packet.encode("utf-8", errors="replace")) > PSYNET_MAX_PACKET_BYTES:
        return None
    parts = packet.rstrip("\r\n").split("|")
    if len(parts) < 13 or parts[0] != PSYNET_PROTOCOL_PREFIX or parts[1] != "LOBBY":
        return None

    code = sanitize_psynet_text(parts[2], 32)
    if not code or not _ROOM_CODE_RE.match(code):
        return None

    host_ip = sanitize_psynet_text(parts[3], 64)
    if not _is_valid_host(host_ip):
        return None

    try:
        port = int(parts[4])
        players = int(parts[5])
        max_players = int(parts[6])
        version = int(parts[12].strip())
    except ValueError:
        return None

    if port < 1 or port > 65535 or players < 0 or max_players < 1 or max_players > 16 or players > max_players:
        return None
    if version < 1 or version > 4294967295:
        return None

    mode = _sanitize_utf8_exact(parts[7], 24)
    level = _sanitize_utf8_exact(parts[8], 32)
    host_name = _sanitize_utf8_exact(parts[9], 32)
    server_name = _sanitize_utf8_exact(parts[11], 48)
    if mode is None or level is None or host_name is None or server_name is None:
        return None
    if (mode and not _ROOM_CODE_RE.match(mode)) or (level and not _ROOM_CODE_RE.match(level)):
        return None

    pw_raw = parts[10].strip().lower()
    if pw_raw in ("1", "true"):
        has_password = True
    elif pw_raw in ("0", "false", ""):
        has_password = False
    else:
        return None

    ping_ms: int | None = None
    if len(parts) >= 14 and parts[13].strip():
        try:
            parsed_ping = int(parts[13].strip())
        except ValueError:
            return None
        if parsed_ping < 1 or parsed_ping > 5000:
            return None
        ping_ms = parsed_ping

    return PsyNetLobby(
        code=code,
        host_ip=host_ip,
        port=port,
        players=players,
        max_players=max_players,
        mode=mode,
        level=level,
        host_name=host_name,
        has_password=has_password,
        server_name=server_name,
        version=version,
        ping_ms=ping_ms,
    )


def parse_room_packet(packet: str) -> tuple[str, PsyNetLobby] | None:
    if not packet or len(packet.encode("utf-8", errors="replace")) > PSYNET_MAX_PACKET_BYTES:
        return None
    parts = packet.rstrip("\r\n").split("|")
    if len(parts) < 12 or parts[0] != PSYNET_PROTOCOL_PREFIX or parts[1] != "ROOM":
        return None

    code = sanitize_psynet_text(parts[2], 32)
    if not code or not _ROOM_CODE_RE.match(code):
        return None
    room_game = sanitize_psynet_text(parts[3], 16)
    if not room_game or not _GAME_ID_RE.match(room_game):
        return None

    version = _parse_strict_uint(parts[4], 10)
    players = _parse_strict_uint(parts[5], 5)
    max_players = _parse_strict_uint(parts[6], 5)
    if version is None or players is None or max_players is None:
        return None
    if version < 1 or version > 4294967295 or max_players < 1 or max_players > 16 or players > max_players:
        return None

    pw_raw = parts[7].strip().lower()
    if pw_raw in ("1", "true"):
        has_password = True
    elif pw_raw in ("0", "false", ""):
        has_password = False
    else:
        return None

    mode = _sanitize_utf8_exact(parts[8], 24)
    level = _sanitize_utf8_exact(parts[9], 32)
    host_name = _sanitize_utf8_exact(parts[10], 32)
    server_name = _sanitize_utf8_exact(parts[11], 48)
    if mode is None or level is None or host_name is None or server_name is None:
        return None
    if (mode and not _ROOM_CODE_RE.match(mode)) or (level and not _ROOM_CODE_RE.match(level)):
        return None

    ping_ms: int | None = None
    if len(parts) >= 13 and parts[12].strip():
        parsed_ping = _parse_strict_uint(parts[12], 5)
        if parsed_ping is None or parsed_ping < 1 or parsed_ping > 5000:
            return None
        ping_ms = parsed_ping

    lobby = PsyNetLobby(
        code=code,
        host_ip="",
        port=0,
        players=players,
        max_players=max_players,
        mode=mode,
        level=level,
        host_name=host_name,
        has_password=has_password,
        server_name=server_name,
        version=version,
        ping_ms=ping_ms,
    )
    return room_game, lobby


def parse_server_packet(packet: str) -> dict[str, Any]:
    if not packet or len(packet.encode("utf-8", errors="replace")) > PSYNET_MAX_PACKET_BYTES:
        return {"kind": "INVALID"}
    parts = packet.rstrip("\r\n").split("|")
    if len(parts) < 2 or parts[0] != PSYNET_PROTOCOL_PREFIX:
        return {"kind": "INVALID"}
    kind = parts[1]
    if kind == "LIST_CHALLENGE" and len(parts) >= 3:
        token = parts[2].strip()
        if _TOKEN_RE.match(token):
            return {"kind": "LIST_CHALLENGE", "token": token}
        return {"kind": "INVALID"}
    if kind == "LOBBY":
        lobby = parse_lobby_packet(packet)
        if lobby is not None:
            return {"kind": "LOBBY", "lobby": lobby}
        return {"kind": "INVALID"}
    if kind == "ROOM":
        parsed_room = parse_room_packet(packet)
        if parsed_room is not None:
            room_game, lobby = parsed_room
            return {"kind": "ROOM", "game": room_game, "lobby": lobby}
        return {"kind": "INVALID"}
    if kind == "NOTFOUND" and len(parts) >= 3:
        return {"kind": "NOTFOUND", "code": sanitize_psynet_text(parts[2], 32)}
    if kind == "PONG" and len(parts) >= 4:
        pub_count = _parse_strict_uint(parts[2], 8)
        total_count = _parse_strict_uint(parts[3], 8)
        if pub_count is None or total_count is None or pub_count > 100000 or total_count > 100000:
            return {"kind": "INVALID"}
        server_name = sanitize_psynet_text(parts[4], 64) if len(parts) >= 5 else ""
        motd = sanitize_psynet_text(parts[5], 128) if len(parts) >= 6 else ""
        return {
            "kind": "PONG",
            "public_rooms": pub_count,
            "total_rooms": total_count,
            "server_name": server_name,
            "motd": motd,
        }
    if kind == "LIST_END" and len(parts) >= 3:
        try:
            count = int(parts[2].strip())
        except ValueError:
            return {"kind": "INVALID"}
        if count < 0 or count > PSYNET_MAX_ROOMS:
            return {"kind": "INVALID"}
        return {"kind": "LIST_END", "count": count}
    if kind == "UNSUPPORTED_GAME" and len(parts) >= 2:
        game = sanitize_psynet_text(parts[2], 32) if len(parts) >= 3 else ""
        return {"kind": "UNSUPPORTED_GAME", "game": game}
    if kind == "UPDATE_REQUIRED" and len(parts) >= 4:
        return {
            "kind": "UPDATE_REQUIRED",
            "game": sanitize_psynet_text(parts[2], 32),
            "min_version": sanitize_psynet_text(parts[3], 32),
        }
    if kind == "RATE_LIMIT":
        return {"kind": "RATE_LIMIT"}
    if kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
        return {"kind": kind}
    return {"kind": "UNKNOWN", "raw_kind": sanitize_psynet_text(kind, 32)}


class PsyNetClient:
    """UDP client for the PSYRELAY1 directory protocol."""

    @staticmethod
    def list_lobbies(
        host: str,
        port: int,
        game_id: str,
        timeout_seconds: float = 2.0,
        protocol_version: int | None = None,
    ) -> PsyNetListResult:
        if not _GAME_ID_RE.match(game_id) or not _is_valid_host(host) or port < 1 or port > 65535:
            return PsyNetListResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )

        try:
            addr_infos = socket.getaddrinfo(host, port, socket.AF_UNSPEC, socket.SOCK_DGRAM)
        except OSError:
            return PsyNetListResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        if not addr_infos:
            return PsyNetListResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )

        last_result = PsyNetListResult(
            ok=False,
            error_code="offline",
            error_string_key=error_key_for_code("offline"),
        )
        for family, socktype, proto, _, sockaddr in addr_infos:
            retried = False
            for attempt in range(2):
                if attempt == 1:
                    retried = True
                result = PsyNetClient._single_list_attempt(
                    family=family,
                    socktype=socktype,
                    proto=proto,
                    sockaddr=sockaddr,
                    game_id=game_id,
                    timeout_seconds=timeout_seconds,
                    retried=retried,
                    protocol_version=protocol_version,
                )
                last_result = result
                if result.ok:
                    if len(result.lobbies) >= result.expected_count or len(result.lobbies) >= PSYNET_MAX_ROOMS:
                        return result
                    if attempt == 1:
                        return result
                elif result.error_code != "offline":
                    return result
            if last_result.ok:
                return last_result
        return last_result

    @staticmethod
    def _single_list_attempt(
        family: int,
        socktype: int,
        proto: int,
        sockaddr: Any,
        game_id: str,
        timeout_seconds: float,
        retried: bool,
        protocol_version: int | None = None,
    ) -> PsyNetListResult:
        with socket.socket(family, socktype, proto) as sock:
            sock.settimeout(timeout_seconds)
            initial_req = f"{PSYNET_PROTOCOL_PREFIX}|LIST3|{game_id}".encode("utf-8")
            try:
                sock.sendto(initial_req, sockaddr)
            except OSError:
                return PsyNetListResult(
                    ok=False,
                    error_code="offline",
                    error_string_key=error_key_for_code("offline"),
                    retried=retried,
                )

            token: str | None = None
            deadline = time.monotonic() + timeout_seconds
            while token is None:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return PsyNetListResult(
                        ok=False,
                        error_code="offline",
                        error_string_key=error_key_for_code("offline"),
                        retried=retried,
                    )
                sock.settimeout(remaining)
                try:
                    data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                except OSError:
                    return PsyNetListResult(
                        ok=False,
                        error_code="offline",
                        error_string_key=error_key_for_code("offline"),
                        retried=retried,
                    )
                if remote[:2] != sockaddr[:2]:
                    continue
                parsed = parse_server_packet(data.decode("utf-8", errors="replace"))
                kind = parsed.get("kind")
                if kind == "LIST_CHALLENGE":
                    token = str(parsed["token"])
                elif kind == "UNSUPPORTED_GAME":
                    return PsyNetListResult(
                        ok=False,
                        error_code="unsupported_game",
                        error_string_key=error_key_for_code("unsupported_game"),
                        retried=retried,
                    )
                elif kind == "UPDATE_REQUIRED":
                    return PsyNetListResult(
                        ok=False,
                        error_code="update_required",
                        error_string_key=error_key_for_code("update_required"),
                        min_version=str(parsed.get("min_version") or ""),
                        retried=retried,
                    )
                elif kind == "RATE_LIMIT":
                    return PsyNetListResult(
                        ok=False,
                        error_code="rate_limit",
                        error_string_key=error_key_for_code("rate_limit"),
                        retried=retried,
                    )
                elif kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
                    err_code = str(kind).lower()
                    return PsyNetListResult(
                        ok=False,
                        error_code=err_code,
                        error_string_key=error_key_for_code(err_code),
                        retried=retried,
                    )

            challenged_req = f"{PSYNET_PROTOCOL_PREFIX}|LIST3|{game_id}|{token}".encode("utf-8")
            if len(challenged_req) > PSYNET_MAX_PACKET_BYTES:
                return PsyNetListResult(
                    ok=False,
                    error_code="offline",
                    error_string_key=error_key_for_code("offline"),
                    retried=retried,
                )
            try:
                sock.sendto(challenged_req, sockaddr)
            except OSError:
                return PsyNetListResult(
                    ok=False,
                    error_code="offline",
                    error_string_key=error_key_for_code("offline"),
                    retried=retried,
                )

            lobbies: list[PsyNetLobby] = []
            seen_codes: set[str] = set()
            list_end_count: int | None = None
            deadline = time.monotonic() + timeout_seconds
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    if list_end_count is not None:
                        return PsyNetListResult(
                            ok=True,
                            lobbies=lobbies,
                            expected_count=list_end_count,
                            retried=retried,
                        )
                    return PsyNetListResult(
                        ok=False,
                        lobbies=lobbies,
                        error_code="offline",
                        error_string_key=error_key_for_code("offline"),
                        retried=retried,
                    )
                sock.settimeout(remaining)
                try:
                    data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                except OSError:
                    if list_end_count is not None:
                        return PsyNetListResult(
                            ok=True,
                            lobbies=lobbies,
                            expected_count=list_end_count,
                            retried=retried,
                        )
                    return PsyNetListResult(
                        ok=False,
                        lobbies=lobbies,
                        error_code="offline",
                        error_string_key=error_key_for_code("offline"),
                        retried=retried,
                    )
                if remote[:2] != sockaddr[:2]:
                    continue
                parsed = parse_server_packet(data.decode("utf-8", errors="replace"))
                kind = parsed.get("kind")
                if kind == "LOBBY":
                    lobby: PsyNetLobby = parsed["lobby"]
                    if protocol_version is not None and lobby.version != protocol_version:
                        lobby = PsyNetLobby(
                            code=lobby.code,
                            host_ip=lobby.host_ip,
                            port=lobby.port,
                            players=lobby.players,
                            max_players=lobby.max_players,
                            mode=lobby.mode,
                            level=lobby.level,
                            host_name=lobby.host_name,
                            has_password=lobby.has_password,
                            server_name=lobby.server_name,
                            version=lobby.version,
                            ping_ms=lobby.ping_ms,
                            is_compatible=False,
                        )
                    if lobby.code not in seen_codes and len(lobbies) < PSYNET_MAX_ROOMS:
                        seen_codes.add(lobby.code)
                        lobbies.append(lobby)
                    if list_end_count is not None and len(lobbies) >= list_end_count:
                        return PsyNetListResult(
                            ok=True,
                            lobbies=lobbies,
                            expected_count=list_end_count,
                            retried=retried,
                        )
                elif kind == "LIST_END":
                    list_end_count = int(parsed["count"])
                    if len(lobbies) >= list_end_count:
                        return PsyNetListResult(
                            ok=True,
                            lobbies=lobbies,
                            expected_count=list_end_count,
                            retried=retried,
                        )
                    deadline = min(deadline, time.monotonic() + 0.25)
                elif kind == "UNSUPPORTED_GAME":
                    return PsyNetListResult(
                        ok=False,
                        error_code="unsupported_game",
                        error_string_key=error_key_for_code("unsupported_game"),
                        retried=retried,
                    )
                elif kind == "UPDATE_REQUIRED":
                    return PsyNetListResult(
                        ok=False,
                        error_code="update_required",
                        error_string_key=error_key_for_code("update_required"),
                        min_version=str(parsed.get("min_version") or ""),
                        retried=retried,
                    )
                elif kind == "RATE_LIMIT":
                    return PsyNetListResult(
                        ok=False,
                        error_code="rate_limit",
                        error_string_key=error_key_for_code("rate_limit"),
                        retried=retried,
                    )
                elif kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
                    err_code = str(kind).lower()
                    return PsyNetListResult(
                        ok=False,
                        error_code=err_code,
                        error_string_key=error_key_for_code(err_code),
                        retried=retried,
                    )

    @staticmethod
    def ping_server(
        host: str,
        port: int,
        game_id: str,
        timeout_seconds: float = 2.0,
    ) -> PsyNetPingResult:
        if not _GAME_ID_RE.match(game_id) or not _is_valid_host(host) or port < 1 or port > 65535:
            return PsyNetPingResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        try:
            addr_infos = socket.getaddrinfo(host, port, socket.AF_UNSPEC, socket.SOCK_DGRAM)
        except OSError:
            return PsyNetPingResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        if not addr_infos:
            return PsyNetPingResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        req = f"{PSYNET_PROTOCOL_PREFIX}|PING|{game_id}".encode("utf-8")
        last_res = PsyNetPingResult(
            ok=False,
            error_code="offline",
            error_string_key=error_key_for_code("offline"),
        )
        for family, socktype, proto, _, sockaddr in addr_infos:
            with socket.socket(family, socktype, proto) as sock:
                start = time.monotonic()
                deadline = start + max(0.05, timeout_seconds)
                try:
                    sock.sendto(req, sockaddr)
                except OSError:
                    continue
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        break
                    sock.settimeout(remaining)
                    try:
                        data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                    except OSError:
                        break
                    if remote[:2] != sockaddr[:2]:
                        continue
                    parsed = parse_server_packet(data.decode("utf-8", errors="replace"))
                    kind = parsed.get("kind")
                    elapsed_ms = max(0, int((time.monotonic() - start) * 1000))
                    if kind == "PONG":
                        return PsyNetPingResult(
                            ok=True,
                            latency_ms=elapsed_ms,
                            public_rooms=int(parsed["public_rooms"]),
                            total_rooms=int(parsed["total_rooms"]),
                            server_name=str(parsed.get("server_name") or ""),
                            motd=str(parsed.get("motd") or ""),
                        )
                    if kind == "UNSUPPORTED_GAME":
                        return PsyNetPingResult(
                            ok=False,
                            latency_ms=elapsed_ms,
                            error_code="unsupported_game",
                            error_string_key=error_key_for_code("unsupported_game"),
                        )
                    if kind == "UPDATE_REQUIRED":
                        return PsyNetPingResult(
                            ok=False,
                            latency_ms=elapsed_ms,
                            error_code="update_required",
                            error_string_key=error_key_for_code("update_required"),
                        )
                    if kind == "RATE_LIMIT":
                        return PsyNetPingResult(
                            ok=False,
                            latency_ms=elapsed_ms,
                            error_code="rate_limit",
                            error_string_key=error_key_for_code("rate_limit"),
                        )
                    if kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
                        err_code = str(kind).lower()
                        return PsyNetPingResult(
                            ok=False,
                            latency_ms=elapsed_ms,
                            error_code=err_code,
                            error_string_key=error_key_for_code(err_code),
                        )
        return last_res

    @staticmethod
    def lookup_room(
        host: str,
        port: int,
        game_id: str,
        room_code: str,
        timeout_seconds: float = 2.0,
        protocol_version: int | None = None,
    ) -> PsyNetLookupResult:
        code = (room_code or "").strip()
        if (
            not _GAME_ID_RE.match(game_id)
            or not _ROOM_CODE_RE.match(code)
            or not _is_valid_host(host)
            or port < 1
            or port > 65535
        ):
            return PsyNetLookupResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        try:
            addr_infos = socket.getaddrinfo(host, port, socket.AF_UNSPEC, socket.SOCK_DGRAM)
        except OSError:
            return PsyNetLookupResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        if not addr_infos:
            return PsyNetLookupResult(
                ok=False,
                error_code="offline",
                error_string_key=error_key_for_code("offline"),
            )
        last_res = PsyNetLookupResult(
            ok=False,
            error_code="offline",
            error_string_key=error_key_for_code("offline"),
        )
        for family, socktype, proto, _, sockaddr in addr_infos:
            for _attempt in range(2):
                res = PsyNetClient._single_lookup_attempt(
                    family=family,
                    socktype=socktype,
                    proto=proto,
                    sockaddr=sockaddr,
                    game_id=game_id,
                    room_code=code,
                    timeout_seconds=timeout_seconds,
                    protocol_version=protocol_version,
                )
                last_res = res
                if res.ok or res.error_code != "offline":
                    return res
        return last_res

    @staticmethod
    def _single_lookup_attempt(
        family: int,
        socktype: int,
        proto: int,
        sockaddr: Any,
        game_id: str,
        room_code: str,
        timeout_seconds: float,
        protocol_version: int | None = None,
    ) -> PsyNetLookupResult:
        with socket.socket(family, socktype, proto) as sock:
            start = time.monotonic()
            initial_req = f"{PSYNET_PROTOCOL_PREFIX}|LOOKUP3|{game_id}|{room_code}".encode("utf-8")
            try:
                sock.sendto(initial_req, sockaddr)
            except OSError:
                return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))

            token: str | None = None
            deadline = start + max(0.05, timeout_seconds)
            while token is None:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))
                sock.settimeout(remaining)
                try:
                    data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                except OSError:
                    return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))
                if remote[:2] != sockaddr[:2]:
                    continue
                parsed = parse_server_packet(data.decode("utf-8", errors="replace"))
                kind = parsed.get("kind")
                elapsed_ms = max(0, int((time.monotonic() - start) * 1000))
                if kind == "LIST_CHALLENGE":
                    token = str(parsed["token"])
                elif kind == "UNSUPPORTED_GAME":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="unsupported_game", error_string_key=error_key_for_code("unsupported_game"))
                elif kind == "UPDATE_REQUIRED":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="update_required", error_string_key=error_key_for_code("update_required"), min_version=str(parsed.get("min_version") or ""))
                elif kind == "RATE_LIMIT":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="rate_limit", error_string_key=error_key_for_code("rate_limit"))
                elif kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
                    err_code = str(kind).lower()
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code=err_code, error_string_key=error_key_for_code(err_code))

            challenged_req = f"{PSYNET_PROTOCOL_PREFIX}|LOOKUP3|{game_id}|{room_code}|{token}".encode("utf-8")
            if len(challenged_req) > PSYNET_MAX_PACKET_BYTES:
                return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))
            try:
                sock.sendto(challenged_req, sockaddr)
            except OSError:
                return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))

            deadline = time.monotonic() + max(0.05, timeout_seconds)
            while True:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))
                sock.settimeout(remaining)
                try:
                    data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                except OSError:
                    return PsyNetLookupResult(ok=False, error_code="offline", error_string_key=error_key_for_code("offline"))
                if remote[:2] != sockaddr[:2]:
                    continue
                parsed = parse_server_packet(data.decode("utf-8", errors="replace"))
                kind = parsed.get("kind")
                elapsed_ms = max(0, int((time.monotonic() - start) * 1000))
                if kind == "ROOM":
                    room_game = str(parsed["game"])
                    lobby: PsyNetLobby = parsed["lobby"]
                    if room_game != game_id:
                        return PsyNetLookupResult(
                            ok=False,
                            room_game=room_game,
                            latency_ms=elapsed_ms,
                            error_code="wrong_game",
                            error_string_key=error_key_for_code("wrong_game"),
                        )
                    if protocol_version is not None and lobby.version != protocol_version:
                        lobby = PsyNetLobby(
                            code=lobby.code,
                            host_ip=lobby.host_ip,
                            port=lobby.port,
                            players=lobby.players,
                            max_players=lobby.max_players,
                            mode=lobby.mode,
                            level=lobby.level,
                            host_name=lobby.host_name,
                            has_password=lobby.has_password,
                            server_name=lobby.server_name,
                            version=lobby.version,
                            ping_ms=lobby.ping_ms,
                            is_compatible=False,
                            is_lan=lobby.is_lan,
                        )
                    return PsyNetLookupResult(ok=True, lobby=lobby, room_game=room_game, latency_ms=elapsed_ms)
                if kind == "NOTFOUND":
                    return PsyNetLookupResult(
                        ok=False,
                        latency_ms=elapsed_ms,
                        error_code="not_found",
                        error_string_key=error_key_for_code("not_found"),
                    )
                if kind == "UNSUPPORTED_GAME":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="unsupported_game", error_string_key=error_key_for_code("unsupported_game"))
                if kind == "UPDATE_REQUIRED":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="update_required", error_string_key=error_key_for_code("update_required"), min_version=str(parsed.get("min_version") or ""))
                if kind == "RATE_LIMIT":
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code="rate_limit", error_string_key=error_key_for_code("rate_limit"))
                if kind in ("ROOM_CLOSED", "INVALID_ROOM", "BLOCKED_NAME"):
                    err_code = str(kind).lower()
                    return PsyNetLookupResult(ok=False, latency_ms=elapsed_ms, error_code=err_code, error_string_key=error_key_for_code(err_code))


def _subnet24(ip: str) -> str:
    parts = (ip or "").split(".")
    if len(parts) != 4:
        return ""
    try:
        ipaddress.IPv4Address(ip)
    except ValueError:
        return ""
    return ".".join(parts[:3])


def detect_local_ipv4_addresses() -> list[str]:
    """Return non-loopback local IPv4 addresses (best effort, zero network traffic)."""
    seen: list[str] = []

    def _add(addr: str) -> None:
        text = (addr or "").strip()
        if not text or text in seen:
            return
        try:
            ip = ipaddress.IPv4Address(text)
        except ValueError:
            return
        if ip.is_loopback or ip.is_unspecified:
            return
        seen.append(str(ip))

    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("192.0.2.1", 80))
            _add(s.getsockname()[0])
    except OSError:
        pass

    try:
        for ip_str in socket.gethostbyname_ex(socket.gethostname())[2]:
            _add(ip_str)
    except OSError:
        pass

    if os.name == "posix":
        try:
            import fcntl

            siocgifconf = 0x8912
            buf_size = 4096
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
                import array

                arr = array.array("B", b"\0" * buf_size)
                outbytes = struct.unpack("iL", fcntl.ioctl(s.fileno(), siocgifconf, struct.pack("iL", buf_size, arr.buffer_info()[0])))[0]
                data = arr.tobytes()[:outbytes]
                # Linux x86_64/arm64 struct ifreq is 40 bytes; IPv4 address sits at offset 20..24.
                step = 40 if struct.calcsize("P") == 8 else 32
                for off in range(0, len(data) - step + 1, step):
                    if data[off + 16 : off + 18] == struct.pack("<H", socket.AF_INET) or struct.unpack_from("=H", data, off + 16)[0] == socket.AF_INET:
                        _add(socket.inet_ntoa(data[off + 20 : off + 24]))
        except Exception:
            pass

    return seen


def detect_lan_ip() -> str:
    """Best-effort detection of the host's primary LAN IPv4 address (zero network traffic)."""
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            s.connect(("192.0.2.1", 80))
            ip = s.getsockname()[0]
            if ip and not ip.startswith("127.") and ip != "0.0.0.0":
                return ip
    except OSError:
        pass
    addrs = detect_local_ipv4_addresses()
    if addrs:
        return addrs[0]
    return "127.0.0.1"


def check_udp_port_available(port: int, host: str = "") -> UdpPortCheckResult:
    """Test whether a UDP port can be bound exclusively on this host."""
    if isinstance(port, bool) or not isinstance(port, int) or port < 1 or port > 65535:
        return UdpPortCheckResult(available=False, port=int(port) if isinstance(port, int) else 0, error_code="invalid_port", detail="Port must be between 1 and 65535")
    bind_host = (host or "").strip() or "0.0.0.0"
    family = socket.AF_INET6 if ":" in bind_host else socket.AF_INET
    sock = None
    try:
        sock = socket.socket(family, socket.SOCK_DGRAM)
        sock.bind((bind_host, port))
        return UdpPortCheckResult(available=True, port=port)
    except OSError as exc:
        if exc.errno in (errno.EADDRINUSE, 10048):
            return UdpPortCheckResult(available=False, port=port, error_code="port_in_use", detail=str(exc))
        return UdpPortCheckResult(available=False, port=port, error_code="bind_error", detail=str(exc))
    finally:
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass


def parse_lan_beacon(
    payload: str,
    sender_ip: str,
    prefix: str,
    fmt: str = "version_last",
    protocol_version: int | None = None,
) -> PsyNetLobby | None:
    """Parse one LAN discovery beacon (version_last or version_first format)."""
    if not payload or not _LAN_PREFIX_RE.match(prefix or ""):
        return None
    if len(payload.encode("utf-8", errors="replace")) > PSYNET_MAX_PACKET_BYTES:
        return None
    ip_text = (sender_ip or "").strip()
    if not _is_valid_host(ip_text):
        return None
    parts = payload.rstrip("\r\n").split("|")
    if not parts or parts[0] != prefix:
        return None

    if fmt == "version_first":
        if len(parts) not in (9, 10):
            return None
        version = _parse_strict_uint(parts[1], 5)
        port = _parse_strict_uint(parts[2], 5)
        players = _parse_strict_uint(parts[3], 5)
        max_players = _parse_strict_uint(parts[4], 5)
        if version is None or port is None or players is None or max_players is None:
            return None
        if version > 65535 or port < 1 or port > 65535 or max_players < 1 or max_players > 255 or players > max_players:
            return None
        for fld in parts[5:]:
            if any(ord(c) < 0x20 or ord(c) == 0x7F for c in fld):
                return None
        mode = sanitize_psynet_text(parts[5], 24)
        level = sanitize_psynet_text(parts[6], 24)
        host_name = sanitize_psynet_text(parts[7], 24)
        pw_raw = parts[8]
        server_name = sanitize_psynet_text(parts[9], 48) if len(parts) == 10 else ""
        if len(parts[5]) >= 24 or len(parts[6]) >= 24 or not host_name or len(parts[7]) >= 24 or pw_raw not in ("0", "1"):
            return None
        if len(parts) == 10 and len(parts[9]) >= 49:
            return None
        has_password = pw_raw == "1"
    elif fmt == "version_last":
        if len(parts) < 7 or len(parts) > 10:
            return None
        port = _parse_strict_uint(parts[1], 6)
        players = _parse_strict_uint(parts[2], 6)
        max_players = _parse_strict_uint(parts[3], 6)
        if port is None or players is None or max_players is None:
            return None
        if port < 1 or port > 65535 or players > 255 or max_players < 1 or max_players > 255 or players > max_players:
            return None
        mode = sanitize_psynet_text(parts[4], 32)
        level = sanitize_psynet_text(parts[5], 32)
        host_name = sanitize_psynet_text(parts[6], 32)
        if not host_name:
            return None
        has_password = False
        if len(parts) >= 8:
            pw_raw = parts[7].strip().lower()
            if pw_raw in ("1", "true"):
                has_password = True
            elif pw_raw in ("0", "false", ""):
                has_password = False
            else:
                return None
        server_name = sanitize_psynet_text(parts[8], 48) if len(parts) >= 9 else ""
        version = 1
        if len(parts) >= 10 and parts[9].strip():
            parsed_ver = _parse_strict_uint(parts[9], 6)
            if parsed_ver is None or parsed_ver > 65535:
                return None
            version = parsed_ver
    else:
        return None

    return PsyNetLobby(
        code=f"lan:{ip_text}:{port}",
        host_ip=ip_text,
        port=port,
        players=players,
        max_players=max_players,
        mode=mode,
        level=level,
        host_name=host_name,
        has_password=has_password,
        server_name=server_name,
        version=version,
        ping_ms=0,
        is_compatible=(protocol_version is None or version == protocol_version),
        is_lan=True,
    )


class LanBeaconScanner:
    """Non-blocking UDP listener for LAN game beacons with multi-NIC /24 deduplication."""

    _MAX_BEACONS_PER_POLL = 64

    def __init__(
        self,
        port: int,
        prefix: str,
        fmt: str = "version_last",
        ttl_seconds: float = 6.0,
        protocol_version: int | None = None,
        local_subnet24: str | None = None,
    ) -> None:
        self.port = int(port)
        self.prefix = prefix
        self.fmt = fmt
        self.ttl_seconds = max(1.0, float(ttl_seconds))
        self.protocol_version = protocol_version
        self._local_sub24 = _subnet24(detect_lan_ip()) if local_subnet24 is None else local_subnet24
        self._sock: socket.socket | None = None
        self._entries: dict[tuple[str, int], tuple[float, PsyNetLobby]] = {}

    def start(self) -> bool:
        self.stop()
        sock = None
        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            if hasattr(socket, "SO_REUSEPORT"):
                try:
                    sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEPORT, 1)
                except OSError:
                    pass
            sock.setblocking(False)
            sock.bind(("", self.port))
            self._sock = sock
            return True
        except OSError:
            if sock is not None:
                try:
                    sock.close()
                except OSError:
                    pass
            return False

    def stop(self) -> None:
        if self._sock is not None:
            try:
                self._sock.close()
            except OSError:
                pass
            self._sock = None

    def feed_packet(self, data: bytes | str, sender_ip: str, now: float | None = None) -> PsyNetLobby | None:
        stamp = time.monotonic() if now is None else float(now)
        text = data.decode("utf-8", errors="ignore") if isinstance(data, (bytes, bytearray)) else str(data)
        parsed = parse_lan_beacon(
            text,
            sender_ip=sender_ip,
            prefix=self.prefix,
            fmt=self.fmt,
            protocol_version=self.protocol_version,
        )
        if parsed is None:
            return None
        key = (parsed.host_name.lower(), parsed.port)
        existing_pair = self._entries.get(key)
        if existing_pair is None and len(self._entries) >= PSYNET_MAX_ROOMS:
            oldest_key = min(self._entries.items(), key=lambda item: item[1][0])[0]
            del self._entries[oldest_key]
        chosen_ip = parsed.host_ip
        if existing_pair is not None:
            prev_seen, prev_lobby = existing_pair
            if prev_lobby.host_ip != parsed.host_ip:
                ex_same = bool(self._local_sub24) and (_subnet24(prev_lobby.host_ip) == self._local_sub24)
                new_same = bool(self._local_sub24) and (_subnet24(parsed.host_ip) == self._local_sub24)
                if ex_same and not new_same:
                    chosen_ip = prev_lobby.host_ip
                elif not new_same and (stamp - prev_seen) < 3.0:
                    chosen_ip = prev_lobby.host_ip
        final_lobby = parsed if chosen_ip == parsed.host_ip else PsyNetLobby(
            code=f"lan:{chosen_ip}:{parsed.port}",
            host_ip=chosen_ip,
            port=parsed.port,
            players=parsed.players,
            max_players=parsed.max_players,
            mode=parsed.mode,
            level=parsed.level,
            host_name=parsed.host_name,
            has_password=parsed.has_password,
            server_name=parsed.server_name,
            version=parsed.version,
            ping_ms=0,
            is_compatible=parsed.is_compatible,
            is_lan=True,
        )
        self._entries[key] = (stamp, final_lobby)
        return final_lobby

    def poll(self, now: float | None = None) -> list[PsyNetLobby]:
        stamp = time.monotonic() if now is None else float(now)
        if self._sock is not None:
            for _ in range(self._MAX_BEACONS_PER_POLL):
                try:
                    data, addr = self._sock.recvfrom(PSYNET_MAX_PACKET_BYTES)
                except (BlockingIOError, OSError):
                    break
                self.feed_packet(data, addr[0], now=stamp)
        self._entries = {k: v for k, v in self._entries.items() if (stamp - v[0]) <= self.ttl_seconds}
        ordered = sorted(self._entries.values(), key=lambda pair: (-pair[0], pair[1].host_ip, pair[1].port))
        return [pair[1] for pair in ordered]


def probe_udp_host(
    host: str,
    port: int,
    request_hex: str,
    response_prefix_hex: str = "",
    timeout_ms: int = 1500,
) -> HostProbeResult:
    """Send a UDP probe datagram with 250ms retries and validate optional response prefix."""
    host_text = (host or "").strip()
    if not _is_valid_host(host_text) or isinstance(port, bool) or not isinstance(port, int) or port < 1 or port > 65535:
        return HostProbeResult(reachable=False, status_code="invalid_address", detail="Invalid host or port")
    req_hex = (request_hex or "").strip()
    if not _HEX_BYTES_RE.match(req_hex) or len(req_hex) > 256:
        return HostProbeResult(reachable=False, status_code="invalid_address", detail="Invalid requestHex")
    prefix_hex = (response_prefix_hex or "").strip()
    if prefix_hex and (not _HEX_BYTES_RE.match(prefix_hex) or len(prefix_hex) > 64):
        return HostProbeResult(reachable=False, status_code="invalid_address", detail="Invalid responsePrefixHex")
    req_bytes = bytes.fromhex(req_hex)
    prefix_bytes = bytes.fromhex(prefix_hex) if prefix_hex else b""
    clamped_ms = max(100, min(10000, int(timeout_ms)))

    try:
        addr_infos = socket.getaddrinfo(host_text, port, socket.AF_UNSPEC, socket.SOCK_DGRAM)
    except OSError as exc:
        return HostProbeResult(reachable=False, status_code="unreachable", detail=str(exc))
    if not addr_infos:
        return HostProbeResult(reachable=False, status_code="unreachable", detail="DNS returned no addresses")

    saw_mismatch = False
    for family, socktype, proto, _, sockaddr in addr_infos:
        with socket.socket(family, socktype, proto) as sock:
            start = time.monotonic()
            deadline = start + (clamped_ms / 1000.0)
            next_send = start
            while True:
                now = time.monotonic()
                if now >= deadline:
                    break
                if now >= next_send:
                    try:
                        sock.sendto(req_bytes, sockaddr)
                    except OSError:
                        break
                    next_send = now + 0.25
                wait_slice = min(deadline - now, max(0.02, next_send - now))
                sock.settimeout(max(0.02, wait_slice))
                try:
                    data, remote = sock.recvfrom(PSYNET_MAX_PACKET_BYTES + 64)
                except socket.timeout:
                    continue
                except OSError:
                    break
                if remote[:2] != sockaddr[:2]:
                    continue
                elapsed_ms = max(0, int((time.monotonic() - start) * 1000))
                if not prefix_bytes or data.startswith(prefix_bytes):
                    return HostProbeResult(
                        reachable=True,
                        status_code="ok",
                        latency_ms=elapsed_ms,
                        response_hex=data[:64].hex(),
                    )
                saw_mismatch = True

    if saw_mismatch:
        return HostProbeResult(reachable=True, status_code="refused", detail="Unexpected probe response")
    return HostProbeResult(reachable=False, status_code="unreachable", detail="No response before timeout")

