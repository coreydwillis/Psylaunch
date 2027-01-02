#!/usr/bin/env python3
"""Synthetic MIT-licensed adapter for Mock Coastal Haunting implementing Psylaunch protocol v1."""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

PROTOCOL_VERSION = 1
SECRET_KEYS = ("password", "token", "secret", "api_key", "authorization", "room_code", "roomcode", "invite")


def _ok(result: dict) -> dict:
    return {"protocolVersion": PROTOCOL_VERSION, "ok": True, "result": result}


def _err(code: str, message: str, recoverable: bool = True) -> dict:
    lowered = message.lower()
    safe = "[REDACTED]" if any(k in lowered for k in SECRET_KEYS) else message
    return {"protocolVersion": PROTOCOL_VERSION, "ok": False, "error": {"code": code, "fallbackMessage": safe, "recoverable": recoverable}}


def _emit(obj: dict) -> None:
    sys.stdout.write(json.dumps(obj, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def _state_path(data_dir: str) -> Path:
    return Path(data_dir) / "dcote_adapter_state.json"


def _load_state(data_dir: str) -> dict:
    p = _state_path(data_dir)
    if p.is_file():
        try:
            return json.loads(p.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            pass
    return {
        "controller_status": "Ready (Synthetic XInput)",
        "mods_list": [
            {"id": "mod_hd_sky", "name": "Harbor Sky Pack", "subtitle": "v1.2 by ModderA", "enabled": True},
            {"id": "mod_old_audio", "name": "Legacy Foghorn Audio", "subtitle": "v0.8", "warning": "Needs compatibility patch", "enabled": False},
        ],
    }


def _save_state(data_dir: str, state: dict) -> None:
    p = _state_path(data_dir)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(state, indent=2), encoding="utf-8")


def handle_detect_game(req: dict) -> dict:
    return _ok({"candidates": [{"path": str(Path(req["dataDir"]) / "synthetic_dcote"), "source": "mock_dcote", "label": "Mock Coastal Haunting"}]})


def handle_verify_edition(req: dict) -> dict:
    game_dir = req.get("gameDir")
    if not game_dir:
        return _ok({"status": "unknown", "editionId": None, "summary": "No game folder selected.", "missingFiles": ["mock_dcote.pak"]})
    if (Path(game_dir) / "mock_dcote.pak").is_file():
        return _ok({"status": "supported", "editionId": "mock_dcote_std", "summary": "Verified synthetic Mock Coastal Haunting.", "missingFiles": []})
    return _ok({"status": "unsupported", "editionId": None, "summary": "Missing mock_dcote.pak.", "missingFiles": ["mock_dcote.pak"]})


def handle_prepare_install(req: dict) -> None:
    _emit({"protocolVersion": PROTOCOL_VERSION, "event": "progress", "fraction": 0.5, "step": "check", "message": "Checking mock files"})
    _emit({"protocolVersion": PROTOCOL_VERSION, "event": "done", "ok": True, "result": {"prepared": True}})


def handle_read_settings(req: dict) -> dict:
    state = _load_state(req["dataDir"])
    return _ok({
        "settings": {
            "controller_status": state.get("controller_status", "Ready (Synthetic XInput)"),
            "mods_list": state.get("mods_list", []),
        }
    })


def handle_on_setting_changed(req: dict) -> dict:
    payload = req.get("payload") or {}
    key = str(payload.get("settingKey") or "")
    if not key:
        return _err("missing_setting_key", "settingKey is required.")
    if key == "mods_list":
        state = _load_state(req["dataDir"])
        state["mods_list"] = payload.get("value") or []
        _save_state(req["dataDir"], state)
        return _ok({"applied": True, "message": "Saved mod load order.", "refreshSettings": False})
    if key == "reshade_preset":
        return _ok({"applied": True, "message": f"Preset set to {payload.get('value')}.", "refreshSettings": True})
    return _ok({"applied": True, "message": f"Updated {key}.", "refreshSettings": False})


def handle_run_action(req: dict) -> dict:
    payload = req.get("payload") or {}
    action_id = str(payload.get("actionId") or "")
    if action_id == "refresh_reshade":
        state = _load_state(req["dataDir"])
        state["controller_status"] = "ReShade presets reloaded"
        _save_state(req["dataDir"], state)
        return _ok({"message": "Reloaded ReShade presets.", "refreshSettings": True})
    return _err("unknown_action", f"Unknown action: {action_id}")


def handle_list_prompt_packs(req: dict) -> dict:
    return _ok({"packs": [{"value": "xbox", "label": "Xbox"}, {"value": "playstation", "label": "PlayStation"}]})


def handle_list_local_rooms(req: dict) -> dict:
    payload = req.get("payload") or {}
    pv = int(payload.get("protocolVersion") or 12)
    return _ok({
        "rooms": [
            {
                "code": "LAN-DC01",
                "hostName": "Harbor LAN Host",
                "hostIp": "192.168.1.77",
                "port": 39741,
                "mode": "coop",
                "level": "01_HOUSE",
                "players": 2,
                "maxPlayers": 4,
                "hasPassword": False,
                "protocolVersion": pv,
                "isLan": True,
            }
        ]
    })


def handle_build_launch_plan(req: dict) -> dict:
    payload = req.get("payload") or {}
    game_dir = req.get("gameDir") or req["dataDir"]
    args = ["--mock-dcote"]
    mode = str(payload.get("launchMode") or "default")
    if mode == "multiplayer_host":
        args.append("--host")
    elif mode == "multiplayer_join":
        args.append("--join")
    return _ok({"executable": "mock-dcote-bin", "args": args, "cwd": game_dir, "env": {"MOCK_DCOTE": "1"}, "preflightWarnings": []})


def handle_on_game_launched(req: dict) -> dict:
    return _ok({"acknowledged": True, "message": "Mock DCoTE launch recorded."})


def handle_on_game_exited(req: dict) -> dict:
    payload = req.get("payload") or {}
    code = int(payload.get("exitCode") or 0)
    return _ok(
        {
            "handled": True,
            "failureMessage": f"Mock process exited with code {code}." if code != 0 else None,
            "suppressExitWarning": False,
            "refreshSettings": False,
        }
    )


def handle_check_game_running(req: dict) -> dict:
    return _ok({"running": False, "pid": None, "summary": "No mock process active."})


def handle_diagnose(req: dict) -> dict:
    return _ok(
        {
            "diagnostics": {
                "adapter": "mock-dcote",
                "platform": str(req.get("platform") or ""),
            },
            "sections": [{"title": "Mock Diagnostics", "body": "Ready."}],
            "warnings": [],
        }
    )


HANDLERS = {
    "detect_game": handle_detect_game,
    "verify_edition": handle_verify_edition,
    "read_settings": handle_read_settings,
    "on_setting_changed": handle_on_setting_changed,
    "run_action": handle_run_action,
    "list_prompt_packs": handle_list_prompt_packs,
    "list_local_rooms": handle_list_local_rooms,
    "build_launch_plan": handle_build_launch_plan,
    "on_game_launched": handle_on_game_launched,
    "on_game_exited": handle_on_game_exited,
    "check_game_running": handle_check_game_running,
    "diagnose": handle_diagnose,
}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--json", dest="hook", required=True)
    args = parser.parse_args(argv)
    raw = sys.stdin.buffer.read().decode("utf-8-sig") if hasattr(sys.stdin, "buffer") else sys.stdin.read().lstrip("\ufeff")
    req = json.loads(raw) if raw.strip() else {}
    if req.get("protocolVersion") != PROTOCOL_VERSION or req.get("hook") != args.hook:
        _emit(_err("invalid_request", "Protocol or hook mismatch.", recoverable=False))
        return 0
    if args.hook == "prepare_install":
        handle_prepare_install(req)
        return 0
    handler = HANDLERS.get(args.hook)
    if handler is None:
        _emit(_err("unknown_hook", f"Unknown hook: {args.hook}", recoverable=False))
        return 0
    _emit(handler(req))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
