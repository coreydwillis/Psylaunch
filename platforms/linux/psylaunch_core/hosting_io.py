"""Hosting setup JSON import/export with secret scrubbing and 64 KiB cap."""
from __future__ import annotations

from dataclasses import dataclass, field
import json
import math
import re
from typing import Any, Mapping, Sequence

from .manifest import ResolvedManifest, ui_text
from .psynet_client import PsyNetLobby

HOSTING_SETUP_MAX_BYTES = 65536
VALID_VISIBILITIES = ("anyone", "friends", "local")
_SECRET_KEY_RE = re.compile(r"(password|passcode|secret|token)", re.IGNORECASE)


@dataclass(frozen=True)
class HostingImportResult:
    ok: bool
    mode: str | None = None
    world: str | None = None
    room_name: str | None = None
    visibility: str | None = None
    port: int | None = None
    save_slot: str | None = None
    room_code: str | None = None
    password: str | None = None
    rules: dict[str, Any] = field(default_factory=dict)
    skipped_fields: list[str] = field(default_factory=list)
    error: str | None = None


def compute_players_online(lobbies: Sequence[PsyNetLobby]) -> int:
    return sum(max(0, int(room.players)) for room in lobbies)


def format_players_online(manifest: ResolvedManifest, count: int) -> str:
    key = "ui.psynet.players_online_one" if count == 1 else "ui.psynet.players_online_other"
    return ui_text(manifest.ui_strings, key, count=count)


def _export_meta(manifest: ResolvedManifest) -> tuple[str, int]:
    ho = manifest.hosting_options or {}
    fmt = str(ho.get("exportFormat") or "psylaunch-hosting").strip() or "psylaunch-hosting"
    ver = ho.get("exportVersion")
    version = int(ver) if isinstance(ver, int) and not isinstance(ver, bool) and ver >= 1 else 1
    return fmt, version


def export_hosting_setup(
    manifest: ResolvedManifest,
    hosting_state: Mapping[str, Any],
    *,
    include_secrets: bool = False,
    room_code: str = "",
    password: str = "",
) -> dict[str, Any]:
    fmt, version = _export_meta(manifest)
    raw_rules = hosting_state.get("rules")
    rules_in = raw_rules if isinstance(raw_rules, Mapping) else {}
    allowed_rule_keys = {r.key for r in manifest.hosting.rules}
    clean_rules: dict[str, Any] = {}
    for k, v in rules_in.items():
        ks = str(k)
        if ks in allowed_rule_keys and not _SECRET_KEY_RE.search(ks):
            clean_rules[ks] = v

    doc: dict[str, Any] = {
        "format": fmt,
        "version": version,
        "mode": str(hosting_state.get("mode") or ""),
        "world": str(hosting_state.get("world") or ""),
        "roomName": str(hosting_state.get("roomName") or "")[:64],
        "visibility": str(hosting_state.get("visibility") or "anyone"),
        "port": int(hosting_state.get("port") or 27777),
        "saveSlot": str(hosting_state.get("saveSlot") or "")[:32],
        "rules": clean_rules,
    }
    if include_secrets:
        if room_code:
            doc["roomCode"] = str(room_code)[:32]
        if password:
            doc["password"] = str(password)[:64]
    raw = json.dumps(doc, indent=2, ensure_ascii=False).encode("utf-8")
    if len(raw) > HOSTING_SETUP_MAX_BYTES:
        raise ValueError("exceeds_64kb")
    return doc


def export_hosting_setup_bytes(
    manifest: ResolvedManifest,
    hosting_state: Mapping[str, Any],
    *,
    include_secrets: bool = False,
    room_code: str = "",
    password: str = "",
) -> bytes:
    doc = export_hosting_setup(
        manifest,
        hosting_state,
        include_secrets=include_secrets,
        room_code=room_code,
        password=password,
    )
    raw = (json.dumps(doc, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    if len(raw) > HOSTING_SETUP_MAX_BYTES:
        raise ValueError("exceeds_64kb")
    return raw


def import_hosting_setup(manifest: ResolvedManifest, raw_bytes: bytes) -> HostingImportResult:
    if len(raw_bytes) > HOSTING_SETUP_MAX_BYTES:
        return HostingImportResult(ok=False, error="exceeds_64kb")
    try:
        doc = json.loads(raw_bytes.decode("utf-8-sig"))
    except (UnicodeDecodeError, json.JSONDecodeError):
        return HostingImportResult(ok=False, error="invalid_json")
    if not isinstance(doc, Mapping):
        return HostingImportResult(ok=False, error="invalid_object")

    expected_fmt, expected_ver = _export_meta(manifest)
    ver_val = doc.get("version")
    if (
        doc.get("format") != expected_fmt
        or isinstance(ver_val, bool)
        or not isinstance(ver_val, int)
        or ver_val != expected_ver
    ):
        return HostingImportResult(ok=False, error="format_mismatch")

    skipped: list[str] = []
    valid_modes = {m.id for m in manifest.hosting.modes}
    valid_worlds = {w.id for w in manifest.hosting.worlds}
    rules_by_key = {r.key: r for r in manifest.hosting.rules}

    mode: str | None = None
    if "mode" in doc:
        mv = doc["mode"]
        if isinstance(mv, str) and (not valid_modes or mv in valid_modes):
            mode = mv
        else:
            skipped.append("mode")

    world: str | None = None
    if "world" in doc:
        wv = doc["world"]
        if isinstance(wv, str) and (not valid_worlds or wv in valid_worlds):
            world = wv
        else:
            skipped.append("world")

    room_name: str | None = None
    if "roomName" in doc:
        rn = doc["roomName"]
        if isinstance(rn, str) and len(rn) <= 64:
            room_name = rn
        else:
            skipped.append("roomName")

    visibility: str | None = None
    if "visibility" in doc:
        vis = doc["visibility"]
        if isinstance(vis, str) and vis in VALID_VISIBILITIES:
            visibility = vis
        else:
            skipped.append("visibility")

    port: int | None = None
    if "port" in doc:
        pv = doc["port"]
        if isinstance(pv, int) and not isinstance(pv, bool) and 1 <= pv <= 65535:
            port = pv
        else:
            skipped.append("port")

    save_slot: str | None = None
    if "saveSlot" in doc:
        sv = doc["saveSlot"]
        if isinstance(sv, str) and len(sv) <= 32:
            save_slot = sv
        else:
            skipped.append("saveSlot")

    room_code: str | None = None
    if "roomCode" in doc:
        rc = doc["roomCode"]
        if isinstance(rc, str) and len(rc) <= 32:
            room_code = rc
        else:
            skipped.append("roomCode")

    password: str | None = None
    if "password" in doc:
        pw = doc["password"]
        if isinstance(pw, str) and len(pw) <= 64:
            password = pw
        else:
            skipped.append("password")

    rules_out: dict[str, Any] = {}
    if "rules" in doc:
        raw_rules = doc["rules"]
        if not isinstance(raw_rules, Mapping):
            skipped.append("rules")
        else:
            for k, v in raw_rules.items():
                ks = str(k)
                spec = rules_by_key.get(ks)
                if spec is None or _SECRET_KEY_RE.search(ks):
                    skipped.append(f"rules.{ks}")
                    continue
                if spec.type == "toggle":
                    if isinstance(v, bool):
                        rules_out[ks] = v
                    else:
                        skipped.append(f"rules.{ks}")
                elif spec.type == "choice":
                    is_scalar = isinstance(v, str) or (isinstance(v, (int, float)) and not isinstance(v, bool))
                    allowed = [c.value for c in spec.choices]
                    if is_scalar and (not allowed or any(
                        (isinstance(a, str) and isinstance(v, str) and a == v)
                        or (isinstance(a, (int, float)) and not isinstance(a, bool) and isinstance(v, (int, float)) and not isinstance(v, bool) and float(a) == float(v))
                        for a in allowed
                    )):
                        rules_out[ks] = v
                    else:
                        skipped.append(f"rules.{ks}")
                elif spec.type == "number":
                    if isinstance(v, (int, float)) and not isinstance(v, bool) and math.isfinite(float(v)):
                        ok = True
                        if spec.whole and not (isinstance(v, int) or float(v).is_integer()):
                            ok = False
                        if spec.min_value is not None and float(v) < spec.min_value:
                            ok = False
                        if spec.max_value is not None and float(v) > spec.max_value:
                            ok = False
                        if ok:
                            rules_out[ks] = int(v) if spec.whole else float(v)
                        else:
                            skipped.append(f"rules.{ks}")
                    else:
                        skipped.append(f"rules.{ks}")
                elif spec.type == "text":
                    if isinstance(v, str) and len(v) <= 128:
                        rules_out[ks] = v
                    else:
                        skipped.append(f"rules.{ks}")

    return HostingImportResult(
        ok=True,
        mode=mode,
        world=world,
        room_name=room_name,
        visibility=visibility,
        port=port,
        save_slot=save_slot,
        room_code=room_code,
        password=password,
        rules=rules_out,
        skipped_fields=skipped,
    )


def _clean_text(val: Any, max_len: int = 64) -> str:
    if not isinstance(val, str):
        return ""
    cleaned = "".join(ch for ch in val if ord(ch) >= 0x20 and ord(ch) != 0x7F)
    return cleaned.strip()[:max_len]


def parse_local_rooms(raw_rooms: Any, *, protocol_version: int = 1) -> list[PsyNetLobby]:
    if not isinstance(raw_rooms, Sequence) or isinstance(raw_rooms, (str, bytes)):
        return []
    out: list[PsyNetLobby] = []
    for item in raw_rooms[:64]:
        if not isinstance(item, Mapping):
            continue
        code = _clean_text(item.get("code"), 32)
        host_ip = _clean_text(item.get("hostIp"), 64)
        port_raw = item.get("port")
        if not code or not host_ip or isinstance(port_raw, bool) or not isinstance(port_raw, int):
            continue
        if not (1 <= port_raw <= 65535):
            continue
        players = item.get("players")
        max_players = item.get("maxPlayers")
        p_int = max(0, min(999, players)) if isinstance(players, int) and not isinstance(players, bool) else 0
        mp_int = max(1, min(999, max_players)) if isinstance(max_players, int) and not isinstance(max_players, bool) else 4
        ver_raw = item.get("version")
        if ver_raw is None:
            ver_raw = item.get("protocolVersion")
        ver = ver_raw if isinstance(ver_raw, int) and not isinstance(ver_raw, bool) and ver_raw >= 1 else protocol_version
        ping_raw = item.get("pingMs")
        ping = ping_raw if isinstance(ping_raw, int) and not isinstance(ping_raw, bool) and ping_raw >= 0 else 0
        out.append(
            PsyNetLobby(
                code=code,
                host_ip=host_ip,
                port=port_raw,
                players=p_int,
                max_players=mp_int,
                mode=_clean_text(item.get("mode"), 32),
                level=_clean_text(item.get("level"), 64),
                host_name=_clean_text(item.get("hostName"), 64),
                has_password=bool(item.get("hasPassword")) if isinstance(item.get("hasPassword"), bool) else False,
                server_name=_clean_text(item.get("serverName") or "LAN", 64),
                version=ver,
                ping_ms=ping,
                is_compatible=(ver == protocol_version),
                is_lan=True,
            )
        )
    return out


def merge_lobbies(relay_lobbies: Sequence[PsyNetLobby], local_lobbies: Sequence[PsyNetLobby]) -> list[PsyNetLobby]:
    seen: set[tuple[str, str, int]] = set()
    merged: list[PsyNetLobby] = []
    for lobby in list(relay_lobbies) + list(local_lobbies):
        key = (lobby.code, lobby.host_ip, lobby.port)
        if key in seen:
            continue
        seen.add(key)
        merged.append(lobby)
        if len(merged) >= 64:
            break
    return merged


def filter_browser_lobbies(lobbies: Sequence[PsyNetLobby], mode: str = "all") -> list[PsyNetLobby]:
    norm = (mode or "all").strip().lower()
    if norm == "online":
        return [l for l in lobbies if not l.is_lan]
    if norm == "local":
        return [l for l in lobbies if l.is_lan]
    return list(lobbies)


def sample_browser_lobbies(protocol_version: int = 1) -> list[PsyNetLobby]:
    return [
        PsyNetLobby(
            code="DEMO1",
            host_ip="198.51.100.10",
            port=27777,
            players=2,
            max_players=4,
            mode="coop",
            level="harbor",
            host_name="Sample Host",
            has_password=False,
            server_name="Demo Relay",
            version=protocol_version,
            ping_ms=28,
            is_compatible=True,
            is_lan=False,
        ),
        PsyNetLobby(
            code="DEMO2",
            host_ip="198.51.100.11",
            port=27778,
            players=4,
            max_players=4,
            mode="versus",
            level="citadel",
            host_name="Locked Room",
            has_password=True,
            server_name="LAN",
            version=protocol_version,
            ping_ms=2,
            is_compatible=True,
            is_lan=True,
        ),
    ]

