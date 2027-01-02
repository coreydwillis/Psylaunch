"""Wave 3B unit tests: adapter lifecycle hooks, gamescope, pre-launch gate, locks, diagnose, and CLI flags."""
from __future__ import annotations

import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import textwrap
import time
import unittest
from contextlib import redirect_stderr

ROOT = Path(__file__).resolve().parents[3]
if str(ROOT / "platforms" / "linux") not in sys.path:
    sys.path.insert(0, str(ROOT / "platforms" / "linux"))

from psylaunch_core import (  # noqa: E402
    GameAdapterRunner,
    RuntimeSession,
    acquire_play_instance_lock,
    acquire_running_game_lock,
    gamescope_available,
    generate_problem_report,
    in_gamescope_session,
    is_game_running_externally,
    load_manifest,
    needs_pre_launch_prepare,
    record_pre_launch_stamp,
    resolve_macos_bundle_executable,
    terminate_process_tree,
    wrap_gamescope_command,
)
from psylaunch_gtk.__main__ import parse_args, run_headless_play  # noqa: E402


def _write_temp_adapter(directory: Path, body: str) -> Path:
    path = directory / "adapter.py"
    path.write_text(textwrap.dedent(body), encoding="utf-8")
    return path


class TestWave3BLifecycle(unittest.TestCase):
    def test_invoke_optional_caches_unknown_and_respects_supported_hooks(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            count_file = td_path / "calls.txt"
            adapter = _write_temp_adapter(
                td_path,
                f"""
                import json, sys
                from pathlib import Path
                cf = Path({str(count_file)!r})
                with cf.open("a", encoding="utf-8") as fh:
                    fh.write("call\\n")
                req = json.loads(sys.stdin.read())
                if req["hook"] == "diagnose":
                    print(json.dumps({{"protocolVersion": 1, "ok": True, "result": {{"diagnostics": {{"okKey": "okVal"}}}}}}))
                else:
                    print(json.dumps({{"protocolVersion": 1, "ok": False, "error": {{"code": "unknown_hook", "message": "nope"}}}}))
                """,
            )
            runner = GameAdapterRunner(
                command=[sys.executable, str(adapter)],
                platform="linux",
                environment="native",
                timeout_ms=5000,
                manifest_dir=td_path,
                supported_hooks=["diagnose", "check_game_running"],
            )
            # Not declared in supported_hooks -> never invoked.
            self.assertIsNone(runner.invoke_optional("on_game_launched", data_dir=str(td_path)))
            self.assertFalse(count_file.exists())

            # Declared and unsupported -> invoked once then cached.
            self.assertIsNone(runner.invoke_optional("check_game_running", data_dir=str(td_path)))
            self.assertIsNone(runner.invoke_optional("check_game_running", data_dir=str(td_path)))
            self.assertEqual(len(count_file.read_text(encoding="utf-8").splitlines()), 1)

            # Declared and supported -> returns result.
            res = runner.invoke_optional("diagnose", data_dir=str(td_path))
            self.assertIsNotNone(res)
            self.assertTrue(res.ok)
            self.assertEqual((res.result or {}).get("diagnostics"), {"okKey": "okVal"})

    def test_terminate_process_tree_kills_grandchild(self) -> None:
        if os.name != "posix":
            self.skipTest("POSIX process group test")
        with tempfile.TemporaryDirectory() as td:
            pid_file = Path(td) / "grandchild.pid"
            script = (
                "import subprocess, sys, time; from pathlib import Path; "
                f"p = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(30)']); "
                f"Path({str(pid_file)!r}).write_text(str(p.pid), encoding='utf-8'); "
                "time.sleep(30)"
            )
            proc = subprocess.Popen([sys.executable, "-c", script], start_new_session=True)
            deadline = time.monotonic() + 5.0
            while not pid_file.exists() and time.monotonic() < deadline:
                time.sleep(0.05)
            self.assertTrue(pid_file.exists(), "grandchild did not start")
            gc_pid = int(pid_file.read_text(encoding="utf-8").strip())
            terminate_process_tree(proc, grace_sec=0.2)
            proc.wait(timeout=5.0)
            time.sleep(0.1)
            alive = True
            try:
                os.kill(gc_pid, 0)
            except OSError:
                alive = False
            self.assertFalse(alive, f"grandchild PID {gc_pid} survived terminate_process_tree")

    def test_terminate_process_tree_kills_grandchild_after_root_exit(self) -> None:
        if os.name != "posix":
            self.skipTest("POSIX process group test")
        with tempfile.TemporaryDirectory() as td:
            pid_file = Path(td) / "grandchild.pid"
            script = (
                "import subprocess, sys; from pathlib import Path; "
                f"p = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(30)'], stdout=sys.stdout); "
                f"Path({str(pid_file)!r}).write_text(str(p.pid), encoding='utf-8')"
            )
            proc = subprocess.Popen([sys.executable, "-c", script], stdout=subprocess.PIPE, start_new_session=True)
            deadline = time.monotonic() + 5.0
            while (not pid_file.exists() or proc.poll() is None) and time.monotonic() < deadline:
                time.sleep(0.05)
            self.assertTrue(pid_file.exists(), "grandchild did not start")
            self.assertIsNotNone(proc.poll(), "root process did not exit first")
            gc_pid = int(pid_file.read_text(encoding="utf-8").strip())
            try:
                terminate_process_tree(proc, grace_sec=0.2)
                time.sleep(0.1)
                alive = True
                try:
                    os.kill(gc_pid, 0)
                except OSError:
                    alive = False
                self.assertFalse(alive, f"grandchild PID {gc_pid} survived terminate_process_tree after root exit")
            finally:
                if proc.stdout is not None:
                    proc.stdout.close()
                proc.wait(timeout=5.0)

    def test_resolve_macos_bundle_executable(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            app = td_path / "Sample.app"
            macos = app / "Contents" / "MacOS"
            macos.mkdir(parents=True)
            exe = macos / "SampleGame"
            exe.write_bytes(b"#!/bin/sh\n")
            plist = app / "Contents" / "Info.plist"
            plist.write_text(
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<plist version="1.0"><dict>'
                '<key>CFBundleExecutable</key><string>SampleGame</string>'
                '</dict></plist>',
                encoding="utf-8",
            )
            self.assertEqual(resolve_macos_bundle_executable(app).resolve(), exe.resolve())

            # Traversal rejected immediately even with a single binary.
            plist.write_text(
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<plist version="1.0"><dict>'
                '<key>CFBundleExecutable</key><string>../../outside</string>'
                '</dict></plist>',
                encoding="utf-8",
            )
            self.assertIsNone(resolve_macos_bundle_executable(app))

            # Malformed existing plist rejected even with a single binary.
            plist.write_text("<plist><broken", encoding="utf-8")
            self.assertIsNone(resolve_macos_bundle_executable(app))

            # Missing plist falls back to the single executable in Contents/MacOS.
            plist.unlink()
            self.assertEqual(resolve_macos_bundle_executable(app).resolve(), exe.resolve())

            # Traversal plist with ambiguous executables returns None.
            (macos / "OtherGame").write_bytes(b"#!/bin/sh\n")
            plist.write_text(
                '<?xml version="1.0" encoding="UTF-8"?>'
                '<plist version="1.0"><dict>'
                '<key>CFBundleExecutable</key><string>../../outside</string>'
                '</dict></plist>',
                encoding="utf-8",
            )
            self.assertIsNone(resolve_macos_bundle_executable(app))

            # Missing plist with ambiguous executables returns None.
            plist.unlink()
            self.assertIsNone(resolve_macos_bundle_executable(app))

    def test_gamescope_helpers(self) -> None:
        self.assertFalse(in_gamescope_session(environ={"GAMESCOPE_WAYLAND_DISPLAY": "gamescope-0"}, platform_name="linux"))
        self.assertTrue(
            in_gamescope_session(
                environ={"GAMESCOPE_WAYLAND_DISPLAY": "gamescope-0", "WAYLAND_DISPLAY": "wayland-0"},
                platform_name="linux",
            )
        )
        self.assertFalse(in_gamescope_session(environ={}, platform_name="linux"))
        self.assertFalse(
            in_gamescope_session(
                environ={"GAMESCOPE_WAYLAND_DISPLAY": "gamescope-0", "WAYLAND_DISPLAY": "wayland-0"},
                platform_name="macos",
            )
        )
        self.assertTrue(gamescope_available(which_fn=lambda n: "/usr/bin/gamescope" if n == "gamescope" else None, platform_name="linux"))
        self.assertFalse(gamescope_available(which_fn=lambda _n: None, platform_name="linux"))

        cfg = {
            "enabled": True,
            "width": 1280,
            "height": 800,
            "outputWidth": 1920,
            "outputHeight": 1080,
            "forceGrabCursor": True,
            "fullscreen": True,
            "extraArgs": ["-r", "60"],
            "innerEnv": {"FOO": "bar"},
        }
        cmd, args, env = wrap_gamescope_command(
            "/opt/game/run",
            ["--flag"],
            {"BASE": "1"},
            cfg,
            environ={},
            which_fn=lambda n: "/usr/bin/gamescope" if n == "gamescope" else None,
            platform_name="linux",
        )
        self.assertEqual(cmd, "/usr/bin/gamescope")
        self.assertEqual(args, ["-w", "1280", "-h", "800", "-W", "1920", "-H", "1080", "--force-grab-cursor", "-f", "-r", "60", "--", "env", "FOO=bar", "/opt/game/run", "--flag"])
        self.assertEqual(env.get("SDL_VIDEODRIVER"), "x11")
        self.assertNotIn("FOO", env)

        # Nested gamescope avoids double-wrapping and applies innerEnv directly.
        cmd2, args2, env2 = wrap_gamescope_command(
            "/opt/game/run",
            ["--flag"],
            {"BASE": "1"},
            cfg,
            environ={"GAMESCOPE_WAYLAND_DISPLAY": "gamescope-0", "WAYLAND_DISPLAY": "wayland-0"},
            which_fn=lambda n: "/usr/bin/gamescope",
            platform_name="linux",
        )
        self.assertEqual(cmd2, "/opt/game/run")
        self.assertEqual(args2, ["--flag"])
        self.assertEqual(env2.get("FOO"), "bar")

        # Unavailable binary falls back cleanly.
        cmd3, args3, env3 = wrap_gamescope_command(
            "/opt/game/run",
            ["--flag"],
            {},
            cfg,
            environ={},
            which_fn=lambda _n: None,
            platform_name="linux",
        )
        self.assertEqual(cmd3, "/opt/game/run")
        self.assertEqual(args3, ["--flag"])
        self.assertEqual(env3.get("FOO"), "bar")

    def test_unset_env_and_gamescope_secret_leak_check(self) -> None:
        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            data_dir = td_path / "data"
            game_dir = td_path / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"")
            session = RuntimeSession(manifest, data_dir, game_dir)
            session.set_value("access_token", "TopSecret999", save=True)
            adapter = _write_temp_adapter(
                td_path,
                """
                import json, sys
                req = json.loads(sys.stdin.read())
                if req["hook"] == "build_launch_plan":
                    mode = req.get("payload", {}).get("launchMode", "")
                    if mode == "leak_unset":
                        res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "unsetEnv": ["TopSecret999"]}
                    elif mode == "leak_gs":
                        res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "gamescope": {"enabled": True, "innerEnv": {"X": "TopSecret999"}}}
                    else:
                        res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "unsetEnv": ["BAD_VAR"], "gamescope": {"enabled": True, "width": 1280, "height": 720}}
                    print(json.dumps({"protocolVersion": 1, "ok": True, "result": res}))
                else:
                    print(json.dumps({"protocolVersion": 1, "ok": False, "error": {"code": "unknown_hook", "message": "unused"}}))
                """,
            )
            runner = GameAdapterRunner([sys.executable, str(adapter)], td_path, "linux", "native", 5000)
            plan = session.assemble_launch_plan(runner, launch_mode="default")
            self.assertEqual(plan.unset_env, ["BAD_VAR"])
            self.assertEqual((plan.gamescope or {}).get("enabled"), True)
            with self.assertRaises(RuntimeError):
                session.assemble_launch_plan(runner, launch_mode="leak_unset")
            with self.assertRaises(RuntimeError):
                session.assemble_launch_plan(runner, launch_mode="leak_gs")

    def test_pre_launch_prepare_stamp(self) -> None:
        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native")
        manifest.capabilities["recomp"] = {
            "enabled": True,
            "prepareBeforeLaunch": True,
            "stampFile": "recomp.stamp",
            "watchFiles": ["data.bin"],
        }
        with tempfile.TemporaryDirectory() as td:
            data_dir = Path(td) / "data"
            game_dir = Path(td) / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            watched = game_dir / "data.bin"
            watched.write_bytes(b"v1")
            self.assertTrue(needs_pre_launch_prepare(manifest, data_dir, game_dir))
            record_pre_launch_stamp(manifest, data_dir, game_dir)
            self.assertFalse(needs_pre_launch_prepare(manifest, data_dir, game_dir))
            watched.write_bytes(b"version-2")
            self.assertTrue(needs_pre_launch_prepare(manifest, data_dir, game_dir))

    def test_problem_report_includes_filtered_diagnose(self) -> None:
        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            data_dir = td_path / "data"
            game_dir = td_path / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            adapter = _write_temp_adapter(
                td_path,
                """
                import json, sys
                _ = json.loads(sys.stdin.read())
                print(json.dumps({
                    "protocolVersion": 1,
                    "ok": True,
                    "result": {
                        "diagnostics": {"renderer": "vulkan", "apiToken": "HIDDEN_VAL", "note": "uses SECRET_TOK"},
                        "warnings": ["Shader cache outdated"],
                        "sections": [{"title": "GPU", "body": "Test Adapter"}]
                    }
                }))
                """,
            )
            runner = GameAdapterRunner([sys.executable, str(adapter)], td_path, "linux", "native", 5000)
            report = generate_problem_report(
                manifest,
                data_dir=data_dir,
                game_dir=game_dir,
                extra_secrets=["SECRET_TOK"],
                adapter_runner=runner,
            )
            self.assertIn("== Adapter Diagnostics ==", report)
            self.assertIn("renderer: vulkan", report)
            self.assertNotIn("apiToken", report)
            self.assertNotIn("HIDDEN_VAL", report)
            self.assertNotIn("SECRET_TOK", report)
            self.assertIn("WARNING: Shader cache outdated", report)
            self.assertIn("--- GPU ---", report)

    def test_locks_and_external_running_detection(self) -> None:
        if os.name != "posix":
            self.skipTest("POSIX flock test")
        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native")
        with tempfile.TemporaryDirectory() as td:
            dd = Path(td) / "data"
            gd = Path(td) / "game"
            dd.mkdir()
            gd.mkdir()
            play_fh = acquire_play_instance_lock(dd)
            self.assertIsNotNone(play_fh)
            try:
                self.assertIsNone(acquire_play_instance_lock(dd))
            finally:
                play_fh.close()
            self.assertFalse(is_game_running_externally(dd, gd, manifest, is_demo=True, min_scan_interval_sec=0))
            run_fh = acquire_running_game_lock(dd)
            self.assertIsNotNone(run_fh)
            try:
                self.assertFalse(is_game_running_externally(dd, gd, manifest, is_demo=True, min_scan_interval_sec=0))
                self.assertTrue(is_game_running_externally(dd, gd, manifest, is_demo=False, min_scan_interval_sec=0))
            finally:
                run_fh.close()

    def test_headless_play_hooks_unset_env_single_instance_and_cli_flags(self) -> None:
        parsed = parse_args(["--demo", "demo-game", "--host", "--launch-mode", "custom_mode"])
        self.assertTrue(parsed.host)
        self.assertEqual(parsed.launch_mode, "custom_mode")

        manifest = load_manifest(ROOT / "demo-game", platform="linux", environment="native")
        manifest.capabilities["recomp"] = {
            "enabled": True,
            "prepareBeforeLaunch": True,
            "stampFile": "recomp.stamp",
            "watchFiles": ["skyline_data.pak"],
        }
        with tempfile.TemporaryDirectory() as td:
            td_path = Path(td)
            data_dir = td_path / "data"
            game_dir = td_path / "game"
            data_dir.mkdir()
            game_dir.mkdir()
            (game_dir / "skyline_data.pak").write_bytes(b"pak")
            events_log = td_path / "events.jsonl"
            fake_game = td_path / "fake_game.py"
            fake_game.write_text(
                "import os, sys\n"
                "assert 'SHOULD_BE_UNSET' not in os.environ\n"
                "sys.exit(int(os.environ.get('FAKE_EXIT', '0')))\n",
                encoding="utf-8",
            )
            fake_game.chmod(0o755)
            adapter = _write_temp_adapter(
                td_path,
                f"""
                import json, sys
                from pathlib import Path
                req = json.loads(sys.stdin.read())
                hook = req["hook"]
                with Path({str(events_log)!r}).open("a", encoding="utf-8") as fh:
                    fh.write(json.dumps({{"hook": hook, "payload": req.get("payload", {{}})}}) + "\\n")
                if hook == "prepare_install":
                    print(json.dumps({{"protocolVersion": 1, "event": "progress", "fraction": 1.0, "step": "finish", "message": "done"}}))
                    print(json.dumps({{"protocolVersion": 1, "event": "done", "ok": True, "result": {{"prepared": True}}}}))
                elif hook == "build_launch_plan":
                    mode = req.get("payload", {{}}).get("launchMode", "default")
                    exit_code = "3" if mode == "fail_warn" else ("4" if mode == "fail_quiet" else "0")
                    print(json.dumps({{"protocolVersion": 1, "ok": True, "result": {{
                        "executable": {sys.executable!r},
                        "args": [{str(fake_game)!r}],
                        "cwd": {str(game_dir)!r},
                        "env": {{"FAKE_EXIT": exit_code}},
                        "unsetEnv": ["SHOULD_BE_UNSET"],
                    }}}}))
                elif hook == "on_game_launched":
                    print(json.dumps({{"protocolVersion": 1, "ok": True, "result": {{"acknowledged": True}}}}))
                elif hook == "on_game_exited":
                    ec = req.get("payload", {{}}).get("exitCode", 0)
                    res = {{"handled": True}}
                    if ec == 4:
                        res["suppressExitWarning"] = True
                    print(json.dumps({{"protocolVersion": 1, "ok": True, "result": res}}))
                else:
                    print(json.dumps({{"protocolVersion": 1, "ok": False, "error": {{"code": "unknown_hook", "message": "n/a"}}}}))
                """,
            )
            runner = GameAdapterRunner([sys.executable, str(adapter)], td_path, "linux", "native", 5000)
            session = RuntimeSession(manifest, data_dir, game_dir)
            os.environ["SHOULD_BE_UNSET"] = "1"
            try:
                err_buf = io.StringIO()
                with redirect_stderr(err_buf):
                    rc = run_headless_play(session, runner, dry_run=False, launch_plan_out=None, launch_mode="default", is_demo=True)
                self.assertEqual(rc, 0)
                events = [json.loads(line)["hook"] for line in events_log.read_text(encoding="utf-8").splitlines()]
                self.assertIn("prepare_install", events)
                self.assertIn("on_game_launched", events)
                self.assertIn("on_game_exited", events)
                self.assertTrue((data_dir / "recomp.stamp").is_file())

                # Non-zero exit emits stderr warning unless suppressed.
                err_warn = io.StringIO()
                with redirect_stderr(err_warn):
                    rc_warn = run_headless_play(session, runner, dry_run=False, launch_plan_out=None, launch_mode="fail_warn", is_demo=True)
                self.assertEqual(rc_warn, 3)
                self.assertIn("3", err_warn.getvalue())

                err_quiet = io.StringIO()
                with redirect_stderr(err_quiet):
                    rc_quiet = run_headless_play(session, runner, dry_run=False, launch_plan_out=None, launch_mode="fail_quiet", is_demo=True)
                self.assertEqual(rc_quiet, 4)
                self.assertNotIn("unexpectedly", err_quiet.getvalue())

                # Active play-instance lock causes duplicate --play to return 0 cleanly.
                lock_fh = acquire_play_instance_lock(data_dir)
                self.assertIsNotNone(lock_fh)
                try:
                    err_dup = io.StringIO()
                    with redirect_stderr(err_dup):
                        rc_dup = run_headless_play(session, runner, dry_run=False, launch_plan_out=None, is_demo=True)
                    self.assertEqual(rc_dup, 0)
                    self.assertIn("already running", err_dup.getvalue().lower())
                finally:
                    lock_fh.close()
            finally:
                os.environ.pop("SHOULD_BE_UNSET", None)


if __name__ == "__main__":
    unittest.main()
