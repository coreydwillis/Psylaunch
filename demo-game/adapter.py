#!/usr/bin/env python3
"""Synthetic MIT-licensed mock Game Adapter implementing Psylaunch protocol v1."""
from __future__ import annotations

import argparse
import json
import sys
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
                    "source": "demo_fixture",
                    "label": "Skyline Sample (Synthetic)",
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
                "missingFiles": ["skyline_data.pak"],
            }
        )
    marker = Path(game_dir) / "skyline_data.pak"
    if marker.is_file():
        return _ok(
            {
                "status": "supported",
                "editionId": "reference_demo",
                "summary": "Verified synthetic demo fixture.",
                "missingFiles": [],
            }
        )
    return _ok(
        {
            "status": "unsupported",
            "editionId": None,
            "summary": "Missing skyline_data.pak marker file.",
            "missingFiles": ["skyline_data.pak"],
        }
    )


def handle_prepare_install(req: dict) -> None:
    for fraction, step, message in (
        (0.25, "check", "Inspecting synthetic fixture files"),
        (0.75, "prepare", "Generating mock cache metadata"),
        (1.0, "finish", "Preparation complete"),
    ):
        _emit(
            {
                "protocolVersion": PROTOCOL_VERSION,
                "event": "progress",
                "fraction": fraction,
                "step": step,
                "message": message,
            }
        )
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
    if action_id == "verify_files":
        return _ok({"message": "Synthetic demo files verified.", "refreshSettings": False})
    return _err("unknown_action", f"Unknown action: {action_id}")


def handle_build_launch_plan(req: dict) -> dict:
    settings = req.get("settings") or {}
    payload = req.get("payload") or {}
    secrets = payload.get("secrets") or req.get("secrets") or {}
    game_dir = req.get("gameDir") or req["dataDir"]
    args = ["--demo"]
    env = {"SKYLINE_DEMO": "1"}
    warnings: list[str] = []
    if settings.get("show_fps"):
        env["SKYLINE_SHOW_FPS"] = "1"
    if settings.get("gamescope_mode") and req["platform"] == "linux":
        args.append("--gamescope")

    launch_mode = str(payload.get("launchMode") or "default")
    if launch_mode == "multiplayer_join":
        args.append("--join")
        invite = payload.get("invite")
        if isinstance(invite, dict) and invite.get("code"):
            args.extend(["--invite", str(invite["code"])])
    elif launch_mode == "multiplayer_host":
        args.append("--host")
        hosting = payload.get("hosting") or {}
        mode = hosting.get("mode")
        if mode:
            args.extend(["--mode", str(mode)])
        world = hosting.get("world")
        if world:
            args.extend(["--world", str(world)])
        rules = hosting.get("rules") or {}
        if isinstance(rules, dict):
            for key in sorted(rules.keys()):
                if any(s in str(key).lower() for s in SECRET_KEYS):
                    continue
                args.append(f"--rule-{key}={rules[key]}")
            if rules.get("friendly_fire") is True:
                warnings.append("Friendly fire is enabled for this session.")
        if any(bool(v) for v in secrets.values()):
            env["SKYLINE_HAS_SECRET"] = "1"

    return _ok(
        {
            "executable": "skyline-sample-bin",
            "args": args,
            "cwd": game_dir,
            "env": env,
            "preflightWarnings": warnings,
        }
    )


def handle_on_game_launched(req: dict) -> dict:
    return _ok({"acknowledged": True, "message": "Demo launch recorded."})


def handle_on_game_exited(req: dict) -> dict:
    payload = req.get("payload") or {}
    code = int(payload.get("exitCode") or 0)
    return _ok(
        {
            "handled": True,
            "failureMessage": f"Demo process exited with code {code}." if code != 0 else None,
            "suppressExitWarning": False,
            "refreshSettings": False,
        }
    )


def handle_check_game_running(req: dict) -> dict:
    return _ok({"running": False, "pid": None, "summary": "No demo process active."})


def handle_diagnose(req: dict) -> dict:
    return _ok(
        {
            "diagnostics": {
                "adapter": "demo-game",
                "platform": str(req.get("platform") or ""),
            },
            "sections": [{"title": "Adapter Status", "body": "Synthetic demo adapter ready."}],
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
        if hasattr(sys.stdin, "buffer"):
            raw = sys.stdin.buffer.read().decode("utf-8-sig")
        else:
            raw = sys.stdin.read().lstrip("\ufeff")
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
