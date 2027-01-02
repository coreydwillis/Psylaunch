"""Safe JSON-over-stdio Game Adapter runner with timeouts, NDJSON streaming, and secret redaction."""
from __future__ import annotations

import json
import os
import signal
import subprocess
import sys
import threading
import time
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable, Iterable

PROTOCOL_VERSION = 1
SENSITIVE_KEY_PARTS = ("password", "token", "secret", "api_key", "authorization")
_UNSUPPORTED_HOOK_CODES = frozenset({"unknown_hook", "unsupported_hook", "not_implemented"})


class AdapterError(RuntimeError):
    """Raised when launching or communicating with a Game Adapter fails."""


def redact_text(text: str, extra_secrets: list[str] | None = None) -> str:
    """Scrub known secret values from diagnostic or error text."""
    out = text or ""
    for secret in extra_secrets or []:
        if secret:
            out = out.replace(secret, "[REDACTED]")
    return out


def terminate_process_tree(proc: subprocess.Popen[Any], grace_sec: float = 0.3) -> None:
    """Terminate an adapter process and its full POSIX process group with SIGKILL fallback."""
    if os.name == "posix" and proc.pid > 0:
        try:
            os.killpg(proc.pid, signal.SIGTERM)
        except OSError:
            if proc.poll() is None:
                try:
                    proc.terminate()
                except OSError:
                    return
            else:
                return
        deadline = time.monotonic() + max(0.05, grace_sec)
        while time.monotonic() < deadline:
            if proc.poll() is None:
                try:
                    proc.wait(timeout=min(0.05, max(0.01, deadline - time.monotonic())))
                except subprocess.TimeoutExpired:
                    pass
            try:
                os.killpg(proc.pid, 0)
            except OSError:
                return
            if proc.poll() is not None:
                time.sleep(0.02)
        try:
            os.killpg(proc.pid, signal.SIGKILL)
        except OSError:
            if proc.poll() is None:
                try:
                    proc.kill()
                except OSError:
                    pass
        return
    if proc.poll() is not None:
        return
    try:
        proc.terminate()
        try:
            proc.wait(timeout=max(0.05, grace_sec))
        except subprocess.TimeoutExpired:
            proc.kill()
    except OSError:
        pass


@dataclass(frozen=True)
class AdapterResult:
    ok: bool
    result: dict[str, Any] | None = None
    error_code: str | None = None
    error_message: str | None = None
    recoverable: bool = True
    stderr: str = ""


@dataclass(frozen=True)
class LaunchPlan:
    executable: str
    args: list[str] = field(default_factory=list)
    cwd: str = ""
    env: dict[str, str] = field(default_factory=dict)
    preflight_warnings: list[str] = field(default_factory=list)
    secret_env: dict[str, str] = field(default_factory=dict)
    unset_env: list[str] = field(default_factory=list)
    gamescope: dict[str, Any] | None = None


class GameAdapterRunner:
    """Invokes a consumer Game Adapter via argv (shell=False) using protocol v1."""

    def __init__(
        self,
        command: list[str],
        manifest_dir: Path,
        platform: str = "linux",
        environment: str = "native",
        timeout_ms: int = 15000,
        supported_hooks: Iterable[str] | None = None,
    ) -> None:
        if not command:
            raise ValueError("Adapter command must be non-empty")
        self.command = list(command)
        self.manifest_dir = manifest_dir.resolve()
        self.platform = platform
        self.environment = environment
        self.timeout_ms = timeout_ms
        self.supported_hooks: frozenset[str] | None = (
            frozenset(str(h) for h in supported_hooks) if supported_hooks is not None else None
        )
        self._unsupported_hooks: set[str] = set()
        self._hooks_lock = threading.Lock()

    def _resolved_command(self, hook: str) -> list[str]:
        cmd = list(self.command)
        if cmd[0] in ("python3", "python") and sys.executable:
            cmd[0] = sys.executable
        elif "/" in cmd[0] and not Path(cmd[0]).is_absolute():
            cmd[0] = str((self.manifest_dir / cmd[0]).resolve())
        return [*cmd, "--json", hook]

    def _build_request(
        self,
        hook: str,
        game_dir: str | None,
        data_dir: str,
        settings: dict[str, Any] | None,
        payload: dict[str, Any] | None,
    ) -> str:
        req = {
            "protocolVersion": PROTOCOL_VERSION,
            "hook": hook,
            "platform": self.platform,
            "environment": self.environment,
            "gameDir": game_dir,
            "dataDir": data_dir,
            "settings": settings or {},
            "payload": payload or {},
        }
        return json.dumps(req)

    def invoke_optional(
        self,
        hook: str,
        *,
        game_dir: str | None = None,
        data_dir: str = "",
        settings: dict[str, Any] | None = None,
        payload: dict[str, Any] | None = None,
        secrets: list[str] | None = None,
        timeout_ms: int | None = None,
    ) -> AdapterResult | None:
        if self.supported_hooks is not None and hook not in self.supported_hooks:
            return None
        with self._hooks_lock:
            if hook in self._unsupported_hooks:
                return None
        try:
            res = self.invoke(
                hook,
                game_dir=game_dir,
                data_dir=data_dir,
                settings=settings,
                payload=payload,
                secrets=secrets,
                timeout_ms=timeout_ms,
            )
        except AdapterError:
            return None
        if not res.ok and res.error_code in _UNSUPPORTED_HOOK_CODES:
            with self._hooks_lock:
                self._unsupported_hooks.add(hook)
            return None
        return res

    def invoke(
        self,
        hook: str,
        *,
        game_dir: str | None = None,
        data_dir: str = "",
        settings: dict[str, Any] | None = None,
        payload: dict[str, Any] | None = None,
        secrets: list[str] | None = None,
        timeout_ms: int | None = None,
    ) -> AdapterResult:
        cmd = self._resolved_command(hook)
        body = self._build_request(hook, game_dir, data_dir, settings, payload)
        limit_sec = (self.timeout_ms if timeout_ms is None else timeout_ms) / 1000.0
        try:
            proc = subprocess.Popen(
                cmd,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                cwd=str(self.manifest_dir),
                shell=False,
                start_new_session=(os.name == "posix"),
            )
        except OSError as exc:
            raise AdapterError(f"Failed to start game adapter for {hook!r}: {redact_text(str(exc), secrets)}") from exc

        try:
            stdout, stderr = proc.communicate(input=body, timeout=limit_sec)
        except subprocess.TimeoutExpired as exc:
            terminate_process_tree(proc)
            try:
                proc.communicate(timeout=1.0)
            except (subprocess.TimeoutExpired, OSError):
                pass
            raise AdapterError(f"Game adapter hook {hook!r} timed out after {limit_sec:.2f}s") from exc
        except OSError as exc:
            terminate_process_tree(proc)
            raise AdapterError(f"Failed communicating with game adapter for {hook!r}: {redact_text(str(exc), secrets)}") from exc

        safe_stderr = redact_text(stderr or "", secrets)
        if proc.returncode != 0:
            raise AdapterError(
                f"Game adapter hook {hook!r} exited with code {proc.returncode}: {safe_stderr.strip()}"
            )
        try:
            envelope = json.loads(stdout)
        except json.JSONDecodeError as exc:
            raise AdapterError(f"Game adapter hook {hook!r} returned invalid JSON: {exc}") from exc
        if not isinstance(envelope, dict):
            raise AdapterError(f"Game adapter hook {hook!r} returned non-object JSON")

        return _parse_envelope(envelope, secrets, safe_stderr)

    def stream_prepare_install(
        self,
        *,
        game_dir: str | None = None,
        data_dir: str = "",
        settings: dict[str, Any] | None = None,
        payload: dict[str, Any] | None = None,
        secrets: list[str] | None = None,
        timeout_ms: int | None = None,
        cancel_event: threading.Event | None = None,
        on_progress: Callable[[float, str, str], None] | None = None,
    ) -> AdapterResult:
        cmd = self._resolved_command("prepare_install")
        body = self._build_request("prepare_install", game_dir, data_dir, settings, payload)
        limit_sec = (self.timeout_ms if timeout_ms is None else timeout_ms) / 1000.0

        if cancel_event is not None and cancel_event.is_set():
            return AdapterResult(ok=False, error_code="canceled", error_message="Preparation canceled", recoverable=True)

        try:
            proc = subprocess.Popen(
                cmd,
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.PIPE,
                text=True,
                cwd=str(self.manifest_dir),
                shell=False,
                start_new_session=(os.name == "posix"),
            )
        except OSError as exc:
            raise AdapterError(f"Failed to start game adapter for 'prepare_install': {redact_text(str(exc), secrets)}") from exc

        stderr_chunks: list[str] = []

        def _drain_stderr() -> None:
            if proc.stderr is not None:
                stderr_chunks.append(proc.stderr.read())

        stderr_thread = threading.Thread(target=_drain_stderr, daemon=True)
        stderr_thread.start()

        timed_out = False
        canceled = False
        stop_watch = threading.Event()

        def _kill_on_timeout() -> None:
            nonlocal timed_out
            timed_out = True
            terminate_process_tree(proc)

        def _watch_cancel() -> None:
            nonlocal canceled
            while not stop_watch.is_set():
                if cancel_event is not None and cancel_event.is_set():
                    canceled = True
                    terminate_process_tree(proc)
                    return
                stop_watch.wait(0.05)

        cancel_thread: threading.Thread | None = None
        if cancel_event is not None:
            cancel_thread = threading.Thread(target=_watch_cancel, daemon=True)
            cancel_thread.start()

        timer = threading.Timer(limit_sec, _kill_on_timeout)
        timer.start()
        done_event: dict[str, Any] | None = None
        try:
            if proc.stdin is not None:
                proc.stdin.write(body)
                proc.stdin.close()
            if proc.stdout is not None:
                for line in proc.stdout:
                    if cancel_event is not None and cancel_event.is_set():
                        canceled = True
                        terminate_process_tree(proc)
                        break
                    line = line.strip()
                    if not line:
                        continue
                    event = json.loads(line)
                    if not isinstance(event, dict):
                        raise AdapterError("prepare_install emitted non-object NDJSON")
                    ev_type = event.get("event")
                    if ev_type == "progress" and on_progress is not None:
                        on_progress(
                            float(event.get("fraction") or 0.0),
                            redact_text(str(event.get("message") or ""), secrets),
                            redact_text(str(event.get("step") or ""), secrets),
                        )
                    elif ev_type == "done":
                        done_event = event
            proc.wait()
        except json.JSONDecodeError as exc:
            terminate_process_tree(proc)
            proc.wait()
            if not (canceled or (cancel_event is not None and cancel_event.is_set())):
                raise AdapterError(f"prepare_install emitted invalid NDJSON: {exc}") from exc
        except AdapterError:
            terminate_process_tree(proc)
            proc.wait()
            raise
        finally:
            stop_watch.set()
            timer.cancel()
            if cancel_thread is not None:
                cancel_thread.join(timeout=1.0)
            stderr_thread.join(timeout=2.0)
            if proc.stdout is not None:
                proc.stdout.close()
            if proc.stderr is not None:
                proc.stderr.close()

        safe_stderr = redact_text("".join(stderr_chunks), secrets)
        if canceled or (cancel_event is not None and cancel_event.is_set()):
            return AdapterResult(
                ok=False,
                error_code="canceled",
                error_message="Preparation canceled",
                recoverable=True,
                stderr=safe_stderr,
            )
        if timed_out:
            raise AdapterError(f"Game adapter hook 'prepare_install' timed out after {limit_sec:.2f}s")
        if proc.returncode != 0:
            raise AdapterError(f"prepare_install exited with code {proc.returncode}: {safe_stderr.strip()}")
        if done_event is None:
            raise AdapterError("prepare_install ended without a terminal 'done' event")
        if done_event.get("protocolVersion") == PROTOCOL_VERSION and done_event.get("ok") is True:
            raw_res = done_event.get("result")
            res_dict = dict(raw_res) if isinstance(raw_res, dict) else {}
            if isinstance(res_dict.get("preflightWarnings"), list):
                res_dict["preflightWarnings"] = [redact_text(str(w), secrets) for w in res_dict["preflightWarnings"]]
            return AdapterResult(ok=True, result=res_dict, stderr=safe_stderr)
        return _parse_envelope(done_event, secrets, safe_stderr)


def _parse_envelope(envelope: dict[str, Any], secrets: list[str] | None, safe_stderr: str) -> AdapterResult:
    if envelope.get("protocolVersion") != PROTOCOL_VERSION:
        raise AdapterError(f"Unsupported adapter protocolVersion: {envelope.get('protocolVersion')!r}")
    ok_val = envelope.get("ok")
    if not isinstance(ok_val, bool):
        raise AdapterError("Adapter response 'ok' field must be a boolean")
    if ok_val:
        result = dict(envelope.get("result") or {})
        if isinstance(result.get("preflightWarnings"), list):
            result["preflightWarnings"] = [redact_text(str(w), secrets) for w in result["preflightWarnings"]]
        return AdapterResult(ok=True, result=result, stderr=safe_stderr)
    err = envelope.get("error") or {}
    return AdapterResult(
        ok=False,
        error_code=str(err.get("code") or "adapter_error"),
        error_message=redact_text(str(err.get("fallbackMessage") or "Adapter error"), secrets),
        recoverable=bool(err.get("recoverable", True)),
        stderr=safe_stderr,
    )
