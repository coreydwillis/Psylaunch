"""PsyNet relay UDP client, server discovery, and invite parsing for Linux."""
from __future__ import annotations

from dataclasses import dataclass, field
import os
from pathlib import Path
import re
import socket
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
        "offline": "ui.psynet.offline",
    }
    return mapping.get(error_code, "ui.psynet.offline")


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
    if kind == "LIST_END" and len(parts) >= 3:
        try:
            count = int(parts[2].strip())
        except ValueError:
            return {"kind": "INVALID"}
        if count < 0 or count > PSYNET_MAX_ROOMS:
            return {"kind": "INVALID"}
        return {"kind": "LIST_END", "count": count}
    if kind == "UNSUPPORTED_GAME" and len(parts) >= 3:
        return {"kind": "UNSUPPORTED_GAME", "game": sanitize_psynet_text(parts[2], 32)}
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
