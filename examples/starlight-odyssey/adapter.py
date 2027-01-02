#!/usr/bin/env python3
"""Clean-room MIT-licensed Game Adapter for the Starlight Odyssey showcase example."""
from __future__ import annotations

import argparse
import json
import sys
import time
from pathlib import Path

PROTOCOL_VERSION = 1
SECRET_KEYS = ("password", "token", "secret", "api_key", "authorization")


def _redact(text: str) -> str:
    lowered = text.lower()
    if any(k in lowered for k in SECRET_KEYS):
        return "[REDACTED]"
    return text


def _ok(result: dict) -> dict:
    return {"protocolVersion": PROTOCOL_VERSION, "ok": True, "result": result}


def _err(code: str, message: str, recoverable: bool = True) -> dict:
    return {
        "protocolVersion": PROTOCOL_VERSION,
        "ok": False,
        "error": {
            "code": code,
            "fallbackMessage": _redact(message),
            "recoverable": recoverable,
        },
    }


def _emit(obj: dict) -> None:
    sys.stdout.write(json.dumps(obj, separators=(",", ":")) + "\n")
    sys.stdout.flush()


def handle_detect_game(req: dict) -> dict:
    data_dir = Path(req["dataDir"])
    return _ok(
        {
            "candidates": [
                {
                    "path": str(data_dir / "synthetic_game"),
                    "source": "showcase_fixture",
                    "label": "Starlight Odyssey (Showcase)",
                }
            ]
        }
    )


def handle_verify_edition(req: dict) -> dict:
    game_dir = req.get("gameDir")
    if not game_dir:
        return _ok(
            {
                "status": "unknown",
                "editionId": None,
                "summary": "No game folder selected.",
                "missingFiles": ["starlight_core.pak"],
            }
        )
    marker = Path(game_dir) / "starlight_core.pak"
    if marker.is_file():
        return _ok(
            {
                "status": "supported",
                "editionId": "clean_room_sample",
                "summary": "Verified Starlight Odyssey showcase fixture.",
                "missingFiles": [],
            }
        )
    return _ok(
        {
            "status": "unsupported",
            "editionId": None,
            "summary": "Missing starlight_core.pak marker file.",
            "missingFiles": ["starlight_core.pak"],
        }
    )


def handle_prepare_install(req: dict) -> None:
    data_dir = Path(req["dataDir"])
    staging = data_dir / "prepare-staging"
    staging.mkdir(parents=True, exist_ok=True)
    steps = (
        (0.20, "scan", "Checking Starlight Odyssey marker files"),
        (0.55, "shaders", "Generating clean-room shader manifest"),
        (0.85, "verify", "Verifying resource pack order"),
        (1.00, "finish", "Preparation complete"),
    )
    payload = req.get("payload") or {}
    delay = float(payload.get("stepDelaySec") or 0.0)
    for fraction, step, message in steps:
        _emit(
            {
                "protocolVersion": PROTOCOL_VERSION,
                "event": "progress",
                "fraction": fraction,
                "step": step,
                "message": message,
            }
        )
        if delay > 0:
            time.sleep(delay)
    (staging / "prepared.ok").write_text("ok\n", encoding="utf-8")
    _emit(
        {
            "protocolVersion": PROTOCOL_VERSION,
            "event": "done",
            "ok": True,
            "result": {"prepared": True},
        }
    )


def handle_on_setting_changed(req: dict) -> dict:
    payload = req.get("payload") or {}
    key = str(payload.get("settingKey") or "")
    if not key:
        return _err("missing_setting_key", "settingKey is required.")
    if any(k in key.lower() for k in SECRET_KEYS):
        return _ok({"applied": True, "message": "Updated secret in memory.", "needsRestart": False})
    return _ok({"applied": True, "message": f"Updated {key}.", "needsRestart": False})


def handle_run_action(req: dict) -> dict:
    payload = req.get("payload") or {}
    action_id = str(payload.get("actionId") or "")
    if action_id == "prepare_recomp":
        return _ok({"message": "Preparation task finished.", "refreshSettings": False})
    return _err("unknown_action", f"Unknown action: {action_id}")


def handle_build_launch_plan(req: dict) -> dict:
    settings = req.get("settings") or {}
    game_dir = req.get("gameDir") or req["dataDir"]
    args = ["--showcase"]
    env = {"STARLIGHT_SHOWCASE": "1"}
    if settings.get("show_fps"):
        env["STARLIGHT_SHOW_FPS"] = "1"
    if settings.get("gamescope_compositor") and req["platform"] == "linux":
        args.append("--gamescope")
    return _ok(
        {
            "executable": "starlight-odyssey-bin",
            "args": args,
            "cwd": game_dir,
            "env": env,
            "preflightWarnings": [],
        }
    )


def handle_on_game_launched(req: dict) -> dict:
    return _ok({"acknowledged": True, "message": "Showcase launch recorded."})


def handle_on_game_exited(req: dict) -> dict:
    payload = req.get("payload") or {}
    code = int(payload.get("exitCode") or 0)
    return _ok(
        {
            "handled": True,
            "failureMessage": f"Showcase process exited with code {code}." if code != 0 else None,
            "suppressExitWarning": False,
            "refreshSettings": False,
        }
    )


def handle_check_game_running(req: dict) -> dict:
    return _ok({"running": False, "pid": None, "summary": "No game process active."})


def handle_diagnose(req: dict) -> dict:
    return _ok(
        {
            "diagnostics": {
                "adapter": "starlight-odyssey",
                "platform": str(req.get("platform") or ""),
            },
            "sections": [{"title": "Adapter Status", "body": "Starlight Odyssey adapter ready."}],
            "warnings": [],
        }
    )


HANDLERS = {
    "detect_game": handle_detect_game,
    "verify_edition": handle_verify_edition,
    "on_setting_changed": handle_on_setting_changed,
    "run_action": handle_run_action,
    "build_launch_plan": handle_build_launch_plan,
    "on_game_launched": handle_on_game_launched,
    "on_game_exited": handle_on_game_exited,
    "check_game_running": handle_check_game_running,
    "diagnose": handle_diagnose,
}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--json", dest="hook", required=True, help="Protocol hook name")
    args = parser.parse_args(argv)

    try:
        raw = sys.stdin.buffer.read().decode("utf-8-sig") if hasattr(sys.stdin, "buffer") else sys.stdin.read().lstrip("\ufeff")
        req = json.loads(raw) if raw.strip() else {}
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        _emit(_err("invalid_json", f"Could not parse request JSON: {exc}", recoverable=False))
        return 0

    if req.get("protocolVersion") != PROTOCOL_VERSION:
        _emit(_err("unsupported_protocol", "Unsupported protocolVersion.", recoverable=False))
        return 0
    if req.get("hook") != args.hook:
        _emit(_err("hook_mismatch", "CLI hook does not match request payload hook.", recoverable=False))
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
