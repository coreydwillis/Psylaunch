#!/usr/bin/env python3
"""Synthetic MIT-licensed adapter for Mock Mind Tumbler implementing Psylaunch protocol v1."""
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
    return Path(data_dir) / "adapter_state.json"


def _load_state(data_dir: str) -> dict:
    p = _state_path(data_dir)
    if p.is_file():
        try:
            return json.loads(p.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            pass
    return {
        "cut_content_items": [
            {"id": "pack_courtyard", "name": "Beta Courtyard", "enabled": True},
            {"id": "pack_commentary", "name": "Unused Commentary", "enabled": False},
        ]
    }


def _save_state(data_dir: str, state: dict) -> None:
    p = _state_path(data_dir)
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(state, indent=2), encoding="utf-8")


def handle_detect_game(req: dict) -> dict:
    return _ok({"candidates": [{"path": str(Path(req["dataDir"]) / "synthetic_bt"), "source": "mock_bt", "label": "Mock Mind Tumbler"}]})


def handle_verify_edition(req: dict) -> dict:
    game_dir = req.get("gameDir")
    if not game_dir:
        return _ok({"status": "unknown", "editionId": None, "summary": "No game folder selected.", "missingFiles": ["mock_bt.pak"]})
    if (Path(game_dir) / "mock_bt.pak").is_file():
        return _ok({"status": "supported", "editionId": "mock_bt_std", "summary": "Verified synthetic Mock Mind Tumbler.", "missingFiles": []})
    return _ok({"status": "unsupported", "editionId": None, "summary": "Missing mock_bt.pak.", "missingFiles": ["mock_bt.pak"]})


def handle_prepare_install(req: dict) -> None:
    _emit({"protocolVersion": PROTOCOL_VERSION, "event": "progress", "fraction": 0.5, "step": "check", "message": "Checking mock assets"})
    _emit({"protocolVersion": PROTOCOL_VERSION, "event": "done", "ok": True, "result": {"prepared": True}})


def handle_read_settings(req: dict) -> dict:
    state = _load_state(req["dataDir"])
    return _ok({"settings": {"cut_content_items": state.get("cut_content_items", [])}})


def handle_on_setting_changed(req: dict) -> dict:
    payload = req.get("payload") or {}
    key = str(payload.get("settingKey") or "")
    if not key:
        return _err("missing_setting_key", "settingKey is required.")
    if key == "cut_content_items":
        state = _load_state(req["dataDir"])
        state["cut_content_items"] = payload.get("value") or []
        _save_state(req["dataDir"], state)
        return _ok({"applied": True, "message": "Saved cut content order.", "refreshSettings": False})
    return _ok({"applied": True, "message": f"Updated {key}.", "refreshSettings": False})


def handle_run_action(req: dict) -> dict:
    payload = req.get("payload") or {}
    action_id = str(payload.get("actionId") or "")
    if action_id == "refresh_cut_content":
        state = _load_state(req["dataDir"])
        items = list(state.get("cut_content_items") or [])
        if not any(i.get("id") == "pack_sketchbook" for i in items if isinstance(i, dict)):
            items.append({"id": "pack_sketchbook", "name": "Concept Sketchbook", "enabled": True})
        state["cut_content_items"] = items
        _save_state(req["dataDir"], state)
        return _ok({"message": "Scanned restored content packs.", "refreshSettings": True})
    return _err("unknown_action", f"Unknown action: {action_id}")


def handle_list_prompt_packs(req: dict) -> dict:
    return _ok({"packs": [{"value": "xbox", "label": "Xbox"}, {"value": "playstation", "label": "PlayStation"}]})


def handle_list_local_rooms(req: dict) -> dict:
    payload = req.get("payload") or {}
    pv = int(payload.get("protocolVersion") or 1)
    return _ok({
        "rooms": [
            {
                "code": "LAN-BT01",
                "hostName": "Camp LAN Host",
                "hostIp": "192.168.1.42",
                "port": 27777,
                "mode": "coop",
                "level": "CAMA",
                "players": 1,
                "maxPlayers": 4,
                "hasPassword": False,
                "protocolVersion": pv,
                "isLan": True,
            }
        ]
    })


def handle_build_launch_plan(req: dict) -> dict:
    settings = req.get("settings") or {}
    payload = req.get("payload") or {}
    game_dir = req.get("gameDir") or req["dataDir"]
    args = ["--mock-bt"]
    env = {"MOCK_BT": "1"}
    if settings.get("show_fps"):
        env["PSY_SHOW_FPS"] = "1"
    if settings.get("shared_brain"):
        env["BT_SHARED_BRAIN"] = "1"
    if settings.get("anti_aliasing") is not None:
        env["PSY_GFX_AA"] = str(settings["anti_aliasing"])
    mode = str(payload.get("launchMode") or "default")
    if mode == "multiplayer_host":
        hosting = payload.get("hosting") or {}
        args.extend(["--host", "--mode", str(hosting.get("mode") or "freeroam")])
    elif mode == "multiplayer_join":
        args.append("--join")
    return _ok({"executable": "mock-bt-bin", "args": args, "cwd": game_dir, "env": env, "preflightWarnings": []})


def handle_on_game_launched(req: dict) -> dict:
    return _ok({"acknowledged": True, "message": "Mock Brain Tumbler launch recorded."})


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
                "adapter": "mock-brain-tumbler",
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
