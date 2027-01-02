"""Unified CLI entrypoint for the Psylaunch Linux GTK 4 + libadwaita shell."""
from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
import threading
from pathlib import Path
from typing import Any

REPO_ROOT = Path(__file__).resolve().parents[3]
if str(Path(__file__).resolve().parents[1]) not in sys.path:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from psylaunch_core import (  # noqa: E402
    GameAdapterRunner,
    LauncherLogger,
    LauncherState,
    RuntimeSession,
    load_manifest,
    resolve_launch_executable,
)
from psylaunch_core.manifest import DEFAULT_STD_PATH  # noqa: E402


def detect_environment() -> str:
    if Path("/.flatpak-info").is_file():
        return "flatpak"
    if os.environ.get("SteamDeck") == "1":
        return "steam_deck"
    return "native"


def build_adapter_runner(manifest) -> GameAdapterRunner | None:
    if not manifest.adapter or not manifest.adapter.get("command"):
        return None
    cmd = [str(c) for c in manifest.adapter["command"]]
    timeout_ms = int(manifest.adapter.get("timeoutMs") or 15000)
    raw_hooks = manifest.adapter.get("hooks")
    supported_hooks = [str(h) for h in raw_hooks] if isinstance(raw_hooks, list) else None
    return GameAdapterRunner(
        command=cmd,
        platform=manifest.platform,
        environment=manifest.environment,
        timeout_ms=timeout_ms,
        manifest_dir=manifest.manifest_dir,
        supported_hooks=supported_hooks,
    )


def prepare_runtime_dirs(
    manifest,
    *,
    is_demo: bool,
    data_dir_arg: str | None,
    game_dir_arg: str | None,
    temp_holder: list[tempfile.TemporaryDirectory[str]],
    runner: Any = None,
    non_interactive: bool = False,
) -> tuple[Path, Path]:
    from psylaunch_core import LauncherState, discover_game_installs

    if data_dir_arg:
        data_dir = Path(data_dir_arg).resolve()
        data_dir.mkdir(parents=True, exist_ok=True)
    elif is_demo:
        td = tempfile.TemporaryDirectory(prefix="psylaunch-demo-")
        temp_holder.append(td)
        data_dir = Path(td.name).resolve()
    else:
        xdg = os.environ.get("XDG_DATA_HOME") or str(Path.home() / ".local" / "share")
        pid = str(manifest.product.get("id") or "psylaunch")
        data_dir = (Path(xdg) / "psylaunch" / pid).resolve()
        data_dir.mkdir(parents=True, exist_ok=True)

    if game_dir_arg:
        game_dir = Path(game_dir_arg).resolve()
    elif is_demo:
        game_dir = (data_dir / "synthetic_game").resolve()
        game_dir.mkdir(parents=True, exist_ok=True)
        inst_cap = manifest.capabilities.get("installer") or {}
        for marker in inst_cap.get("fileMarkers") or []:
            mp = game_dir / str(marker)
            mp.parent.mkdir(parents=True, exist_ok=True)
            if not mp.exists():
                mp.write_bytes(b"")
    else:
        state = LauncherState(data_dir)
        if state.game_dir:
            game_dir = Path(state.game_dir)
        elif non_interactive:
            verified = discover_game_installs(manifest, adapter_runner=runner, data_dir=data_dir)
            if len(verified) == 1:
                game_dir = verified[0].path.resolve()
                state.set_game_dir(str(game_dir))
            else:
                game_dir = (data_dir / "game").resolve()
        else:
            game_dir = (data_dir / "game").resolve()
    return data_dir, game_dir


def resolve_theme(args: argparse.Namespace, data_dir: Path | None = None) -> str:
    if args.dark:
        return "dark"
    if args.light:
        return "light"
    if args.theme:
        return args.theme
    if data_dir is not None:
        from psylaunch_core import LauncherState

        return LauncherState(data_dir).appearance
    return "system"


def _invite_to_payload(invite: Any) -> dict[str, Any] | None:
    if invite is None:
        return None
    return {
        "scheme": getattr(invite, "scheme", ""),
        "server": getattr(invite, "server", ""),
        "code": getattr(invite, "code", ""),
        "fingerprint": getattr(invite, "fingerprint", ""),
    }


def _write_headless_session_if_needed(
    session: RuntimeSession,
    launch_mode: str,
    invite: dict[str, Any] | None,
    *,
    is_demo: bool = False,
) -> bool:
    from psylaunch_core import PsyNetFiles

    if is_demo:
        return False
    payload = session.build_launch_session_payload(launch_mode, invite=invite)
    if payload is None:
        return False
    PsyNetFiles.write_session(session.data_dir, payload)
    return True


def run_headless_play(
    session: RuntimeSession,
    runner: GameAdapterRunner | None,
    *,
    dry_run: bool,
    launch_plan_out: str | None,
    on_launched: Any = None,
    launch_mode: str = "default",
    invite: dict[str, Any] | None = None,
    is_demo: bool = False,
    logger: LauncherLogger | None = None,
) -> int:
    import time
    from psylaunch_core import (
        PreparationCoordinator,
        PsyNetFiles,
        acquire_play_instance_lock,
        acquire_running_game_lock,
        is_game_running_externally,
        is_multiplayer_launch_mode,
        needs_pre_launch_prepare,
        record_pre_launch_stamp,
        recover_interrupted_addon,
        restore_suspended_mods,
        suspend_mods_for_mp,
        wrap_gamescope_command,
    )
    from psylaunch_core.manifest import ui_text

    play_lock = None
    wrote_session = False
    suspended_mods = False
    try:
        if not dry_run:
            play_lock = acquire_play_instance_lock(session.data_dir)
            if play_lock is None or is_game_running_externally(
                session.data_dir, session.game_dir, session.manifest, runner, is_demo=is_demo
            ):
                if logger is not None:
                    logger.info("launcher.play.already_running")
                sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.already_running") + "\n")
                return 0
            try:
                rec = recover_interrupted_addon(session.data_dir, session.game_dir)
                if rec is not None:
                    sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.addons.staged_recovered", id=rec.id, count=rec.recovered_count) + "\n")
            except Exception as exc:
                sys.stderr.write(f"{exc}\n")
                return 1
            try:
                rest = restore_suspended_mods(session, is_game_running=False)
                if rest.restored_count > 0:
                    sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.mods.mp_restored", count=rest.restored_count) + "\n")
            except Exception as exc:
                sys.stderr.write(f"{exc}\n")
                return 1
            if runner is not None and needs_pre_launch_prepare(session.manifest, session.data_dir, session.game_dir):
                sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.rebuilding") + "\n")
                coord = PreparationCoordinator(session.data_dir, session.game_dir)
                prep = coord.run(
                    runner,
                    settings=session.all_settings_snapshot(include_secrets=False),
                    payload={"reason": "pre_launch", "launchMode": launch_mode},
                    secrets=session.collect_secret_values(),
                )
                if not prep.ok:
                    sys.stderr.write((prep.error_message or ui_text(session.manifest.ui_strings, "ui.prep.failed")) + "\n")
                    return 1
                record_pre_launch_stamp(session.manifest, session.data_dir, session.game_dir)
                if prep.result.get("refreshSettings") is True:
                    session.reload_all_stores()
            if is_multiplayer_launch_mode(launch_mode):
                susp = suspend_mods_for_mp(session)
                if susp.suspended_count > 0:
                    suspended_mods = True
                    sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.mods.mp_suspended") + "\n")

        plan = session.assemble_launch_plan(runner, launch_mode=launch_mode, invite=invite)
        payload: dict[str, Any] = {
            "executable": plan.executable,
            "args": plan.args,
            "cwd": plan.cwd,
            "env": plan.env,
            "preflightWarnings": plan.preflight_warnings,
        }
        if plan.unset_env:
            payload["unsetEnv"] = plan.unset_env
        if plan.gamescope is not None:
            payload["gamescope"] = plan.gamescope
        if launch_plan_out:
            out_path = Path(launch_plan_out)
            out_path.parent.mkdir(parents=True, exist_ok=True)
            out_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
        if dry_run:
            if not launch_plan_out:
                sys.stdout.write(json.dumps(payload, indent=2) + "\n")
            return 0

        for warning in plan.preflight_warnings:
            sys.stderr.write(f"Warning: {warning}\n")

        exe = resolve_launch_executable(plan.executable, plan.cwd)
        if not exe or not (Path(exe).is_file() and os.access(exe, os.X_OK)):
            sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.exe_not_found", executable=plan.executable) + "\n")
            return 1

        env = os.environ.copy()
        for key in plan.unset_env:
            env.pop(key, None)
        env.update(plan.env)
        if "PSYLAUNCH_DATA_DIR" not in plan.env:
            env["PSYLAUNCH_DATA_DIR"] = str(session.data_dir)
        if "PSYNET_SESSION_PATH" not in plan.env:
            env["PSYNET_SESSION_PATH"] = str(session.data_dir / "psynet-session.json")
        if "PSYNET_STATUS_PATH" not in plan.env:
            env["PSYNET_STATUS_PATH"] = str(session.data_dir / "psynet-status.json")
        env.update(plan.secret_env)

        launch_exe, launch_args, env = wrap_gamescope_command(
            exe, plan.args, env, plan.gamescope, platform_name=session.manifest.platform
        )
        wrote_session = _write_headless_session_if_needed(session, launch_mode, invite, is_demo=is_demo)

        run_lock = None if is_demo else acquire_running_game_lock(session.data_dir)
        if not is_demo and os.name == "posix" and run_lock is None:
            if wrote_session:
                PsyNetFiles.delete_session(session.data_dir)
                wrote_session = False
            if logger is not None:
                logger.info("launcher.play.already_running")
            sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.already_running") + "\n")
            return 0
        pass_fds = (run_lock.fileno(),) if run_lock is not None else ()
        started_at = time.monotonic()
        try:
            proc = subprocess.Popen(
                [launch_exe, *launch_args],
                cwd=plan.cwd,
                env=env,
                start_new_session=(os.name == "posix"),
                pass_fds=pass_fds,
            )
        finally:
            if run_lock is not None:
                run_lock.close()

        if on_launched is not None:
            on_launched()
        if runner is not None:
            runner.invoke_optional(
                "on_game_launched",
                game_dir=str(session.game_dir),
                data_dir=str(session.data_dir),
                settings=session.all_settings_snapshot(include_secrets=False),
                payload={"pid": int(proc.pid), "launchMode": launch_mode, "executable": exe},
                secrets=session.collect_secret_values(),
            )
        exit_code = int(proc.wait())
        duration_ms = max(0, int((time.monotonic() - started_at) * 1000))
        suppress_warning = False
        failure_msg = ""
        if runner is not None:
            exit_res = runner.invoke_optional(
                "on_game_exited",
                game_dir=str(session.game_dir),
                data_dir=str(session.data_dir),
                settings=session.all_settings_snapshot(include_secrets=False),
                payload={
                    "pid": int(proc.pid),
                    "exitCode": exit_code,
                    "launchMode": launch_mode,
                    "durationMs": duration_ms,
                },
                secrets=session.collect_secret_values(),
            )
            if exit_res is not None and exit_res.ok and isinstance(exit_res.result, dict):
                suppress_warning = exit_res.result.get("suppressExitWarning") is True
                raw_fail = exit_res.result.get("failureMessage")
                if isinstance(raw_fail, str) and raw_fail.strip():
                    failure_msg = raw_fail.strip()
        if not suppress_warning:
            if failure_msg:
                sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.exited_failed", reason=failure_msg) + "\n")
            elif exit_code != 0:
                sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.launch.exited_nonzero", code=str(exit_code)) + "\n")
        return exit_code
    finally:
        if suspended_mods:
            try:
                rest = restore_suspended_mods(session, is_game_running=False)
                if rest.restored_count > 0:
                    sys.stderr.write(ui_text(session.manifest.ui_strings, "ui.mods.mp_restored", count=rest.restored_count) + "\n")
            except Exception as exc:
                sys.stderr.write(f"{exc}\n")
        if wrote_session:
            try:
                PsyNetFiles.delete_session(session.data_dir)
            except Exception:
                pass
        if play_lock is not None:
            try:
                play_lock.close()
            except Exception:
                pass


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Psylaunch native GTK 4 + libadwaita launcher shell")
    parser.add_argument("--manifest", help="Path to game manifest directory")
    parser.add_argument("--demo", help="Path to demo manifest directory (uses isolated temp data and synthetic game dir)")
    parser.add_argument("--data-dir", help="Explicit launcher data directory")
    parser.add_argument("--game-dir", help="Explicit game directory")
    parser.add_argument("--std-catalog", help="Optional override path for core/std_controls.json")
    parser.add_argument("--environment", choices=("native", "flatpak", "steam_deck"), help="Override runtime environment")
    parser.add_argument("--theme", choices=("system", "light", "dark"), default=None, help="UI theme override")
    parser.add_argument("--locale", default=None, help="UI locale override (e.g. en, de, ja)")
    parser.add_argument("--light", action="store_true", help="Force light theme")
    parser.add_argument("--dark", action="store_true", help="Force dark theme")
    parser.add_argument("--play", action="store_true", help="Launch headlessly without opening the window")
    parser.add_argument("--dry-run", action="store_true", help="With --play, emit launch plan JSON without executing")
    parser.add_argument("--launch-plan-out", help="Write assembled launch plan JSON to this path")
    parser.add_argument("--launch-mode", default=None, help="Override launch mode passed to build_launch_plan")
    parser.add_argument("--host", action="store_true", help="Start in hosting mode (multiplayer_host)")
    parser.add_argument("--dump-ui-tree", metavar="PATH", help="Build UI, dump canonical UI-tree JSON, and exit")
    parser.add_argument("--snapshot", metavar="DIR", help="Render PNG snapshots and layout report JSON, then exit")
    parser.add_argument("--join", help="Join invite code or custom URI")
    parser.add_argument("uri", nargs="?", help="Optional custom URI invite")
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    raw_argv = argv if argv is not None else sys.argv[1:]
    args = parse_args(raw_argv)
    is_demo = bool(args.demo)
    manifest_arg = args.demo or args.manifest
    if manifest_arg:
        manifest_dir = Path(manifest_arg).resolve()
    else:
        exe_dir = Path(sys.argv[0]).resolve().parent if sys.argv and sys.argv[0] else Path.cwd()
        candidates = [exe_dir, exe_dir / "resources", Path("/app/share/psylaunch")]
        env_res = os.environ.get("PSYLAUNCH_RESOURCES", "").strip()
        if env_res:
            candidates.insert(0, Path(env_res))
        found = next((c for c in candidates if (c / "launcher.json").is_file()), None)
        if found is None:
            print("Error: packaged launcher.json not found. Pass --manifest <dir> or --demo <dir>.", file=sys.stderr)
            return 1
        manifest_dir = found.resolve()

    if args.std_catalog:
        std_path = Path(args.std_catalog).resolve()
    else:
        std_candidates = [manifest_dir / "std_controls.json", manifest_dir / "core" / "std_controls.json", DEFAULT_STD_PATH]
        std_path = next((p for p in std_candidates if p.is_file()), DEFAULT_STD_PATH)
    env_name = args.environment or detect_environment()

    req_locale = args.locale
    if not req_locale:
        if args.data_dir:
            req_locale = LauncherState(Path(args.data_dir)).language
        elif not is_demo:
            try:
                raw_m = json.loads((manifest_dir / "launcher.json").read_text(encoding="utf-8"))
                pid = str((raw_m.get("product") or {}).get("id") or "psylaunch")
                xdg = os.environ.get("XDG_DATA_HOME") or str(Path.home() / ".local" / "share")
                default_dd = (Path(xdg) / "psylaunch" / pid).resolve()
                if default_dd.is_dir():
                    req_locale = LauncherState(default_dd).language
            except Exception:
                pass
    manifest = load_manifest(manifest_dir, platform="linux", environment=env_name, std_catalog_path=std_path, locale=req_locale)
    runner = build_adapter_runner(manifest)

    from psylaunch_core.join_ipc import extract_invite_arg

    scheme = str(manifest.product.get("uriScheme") or "").strip()
    allowed_schemes = [scheme] if scheme else None
    cli_invite = extract_invite_arg(raw_argv, allowed_schemes=allowed_schemes)
    invite_payload = _invite_to_payload(cli_invite)
    if args.launch_mode:
        launch_mode = str(args.launch_mode)
    elif args.host:
        launch_mode = "multiplayer_host"
    elif invite_payload is not None:
        launch_mode = "multiplayer_join"
    else:
        launch_mode = "default"

    temp_holder: list[tempfile.TemporaryDirectory[str]] = []
    try:
        non_interactive = bool(args.play or args.dump_ui_tree or args.snapshot)
        data_dir, game_dir = prepare_runtime_dirs(
            manifest,
            is_demo=is_demo,
            data_dir_arg=args.data_dir,
            game_dir_arg=args.game_dir,
            temp_holder=temp_holder,
            runner=runner,
            non_interactive=non_interactive,
        )
        theme = resolve_theme(args, data_dir)
        session = RuntimeSession(manifest, data_dir=data_dir, game_dir=game_dir, adapter_runner=runner)
        logger = LauncherLogger(data_dir, game_dir=game_dir, extra_secrets=session.collect_secret_values())
        logger.info(f"launcher.startup platform=linux version={manifest.product_version} demo={is_demo}")
        _prev_excepthook = sys.excepthook
        _prev_threading_excepthook = threading.excepthook

        def _log_excepthook(exc_type, exc_value, exc_tb):
            if exc_value is not None:
                import traceback
                logger.set_context(session.game_dir, extra_secrets=session.collect_secret_values())
                logger.log_crash("sys.excepthook", "".join(traceback.format_exception(exc_type, exc_value, exc_tb)))
            _prev_excepthook(exc_type, exc_value, exc_tb)

        def _log_threading_excepthook(args_obj):
            if getattr(args_obj, "exc_value", None) is not None:
                import traceback
                logger.set_context(session.game_dir, extra_secrets=session.collect_secret_values())
                logger.log_crash(
                    "threading.excepthook",
                    "".join(traceback.format_exception(args_obj.exc_type, args_obj.exc_value, args_obj.exc_traceback)),
                )
            _prev_threading_excepthook(args_obj)

        sys.excepthook = _log_excepthook
        threading.excepthook = _log_threading_excepthook

        if not is_demo:
            from psylaunch_core import UpdateTransactionManager
            from psylaunch_core.manifest import ui_text

            tx_mgr = UpdateTransactionManager(data_dir)
            tx_mgr.confirm_watchdog_started()
            failed_note = tx_mgr.take_failed_update_note()
            tx_status = tx_mgr.on_startup_check()
            if tx_status == "rolled_back" or failed_note is not None:
                sys.stderr.write(ui_text(manifest.ui_strings, "ui.update.rolled_back") + "\n")
            elif tx_status == "rollback_failed":
                repo = str(manifest.product.get("repository") or "coreydwillis/Psylaunch")
                sys.stderr.write(ui_text(manifest.ui_strings, "ui.update.rollback_failed", repo=repo, state_path=str(tx_mgr.state_path)) + "\n")
                return 1

        if args.play:
            return run_headless_play(
                session,
                runner,
                dry_run=bool(args.dry_run),
                launch_plan_out=args.launch_plan_out,
                on_launched=(tx_mgr.mark_startup_healthy if not is_demo else None),
                launch_mode=launch_mode,
                invite=invite_payload,
                is_demo=is_demo,
                logger=logger,
            )

        # Defer GTK import so headless --play works without X11/Wayland or PyGObject
        from .window import run_gtk_app

        env_install = os.environ.get("PSYLAUNCH_INSTALL_DIR", "").strip()
        if env_install:
            install_path: Path | None = Path(env_install).resolve()
        elif getattr(sys, "frozen", False):
            install_path = Path(sys.executable).resolve().parent
        else:
            install_path = None

        return run_gtk_app(
            session=session,
            runner=runner,
            theme=theme,
            dump_ui_tree=args.dump_ui_tree,
            snapshot_dir=args.snapshot,
            is_demo=is_demo,
            install_path=install_path,
            raw_argv=raw_argv,
            cli_invite=cli_invite,
            open_hosting=bool(args.host or launch_mode == "multiplayer_host"),
        )
    finally:
        for td in temp_holder:
            td.cleanup()


if __name__ == "__main__":
    raise SystemExit(main())
