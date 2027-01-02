"""Cancellable First-Run Preparation / Recomp coordinator with cleanup and redacted failure log export."""
from __future__ import annotations

import shutil
import threading
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Callable, Mapping

from .adapter import AdapterError, GameAdapterRunner
from .problem_report import _collect_env_secrets, redact_report_text


def cleanup_partial_outputs(data_dir: Path) -> None:
    """Remove staging directory and leftover partial .new / .tmp files inside data_dir."""
    staging = data_dir / "prepare-staging"
    if staging.exists():
        shutil.rmtree(staging, ignore_errors=True)
    if not data_dir.is_dir():
        return
    try:
        for entry in data_dir.iterdir():
            if entry.is_file() and (entry.name.endswith(".new") or entry.name.endswith(".tmp") or entry.name.endswith(".part")):
                entry.unlink(missing_ok=True)
    except OSError:
        pass


@dataclass
class PreparationResult:
    ok: bool
    canceled: bool = False
    error_message: str = ""
    result: dict[str, Any] = field(default_factory=dict)
    log_text: str = ""


@dataclass
class PreparationCompletion:
    message: str = ""
    validated_game_dir: str = ""
    invalid_game_dir: bool = False
    refresh_settings: bool = False


def resolve_preparation_completion(res: PreparationResult | Mapping[str, Any], manifest: Any) -> PreparationCompletion:
    from .installer import resolve_chosen_game_dir

    if isinstance(res, Mapping):
        payload: Mapping[str, Any] = res
    else:
        payload = res.result if isinstance(res.result, dict) else {}
    raw_msg = payload.get("message")
    message = raw_msg.strip() if isinstance(raw_msg, str) else ""
    refresh_settings = bool(payload.get("refreshSettings")) if isinstance(payload.get("refreshSettings"), bool) else False
    raw_dir = payload.get("gameDir")
    if not isinstance(raw_dir, str) or raw_dir == "":
        raw_dir = payload.get("installedGameDir")
    validated = ""
    invalid = False
    if isinstance(raw_dir, str) and raw_dir != "":
        if any(ord(ch) < 0x20 or ord(ch) == 0x7F for ch in raw_dir):
            invalid = True
        else:
            cand = raw_dir.strip()
            if not cand:
                invalid = True
            else:
                cand_path = Path(cand)
                if not cand_path.is_dir():
                    invalid = True
                else:
                    resolved = resolve_chosen_game_dir(cand_path, manifest)
                    if resolved is not None:
                        validated = str(resolved)
                    else:
                        invalid = True
    return PreparationCompletion(
        message=message,
        validated_game_dir=validated,
        invalid_game_dir=invalid,
        refresh_settings=refresh_settings,
    )


class PreparationCoordinator:
    """Runs streaming prepare_install with Hide/Cancel support and redacted failure logs."""

    def __init__(
        self,
        data_dir: Path,
        game_dir: Path | None,
        home_dir: Path | None = None,
        custom_patterns: list[str] | None = None,
        allow_cancel: bool = True,
    ) -> None:
        self.data_dir = data_dir
        self.game_dir = game_dir
        self.home_dir = home_dir or Path.home()
        self.custom_patterns = list(custom_patterns or [])
        self.allow_cancel = bool(allow_cancel)
        self._cancel_event = threading.Event()
        self._log_lines: list[str] = []
        self._lock = threading.Lock()

    def cancel(self) -> None:
        if not self.allow_cancel:
            return
        self._cancel_event.set()

    def _append_log(self, line: str) -> None:
        with self._lock:
            self._log_lines.append(line)

    def current_log(self, extra_secrets: list[str] | None = None) -> str:
        with self._lock:
            raw = "\n".join(self._log_lines) + ("\n" if self._log_lines else "")
        merged_secrets = [*_collect_env_secrets(), *(extra_secrets or [])]
        return redact_report_text(
            raw,
            home=str(self.home_dir),
            game_dir=str(self.game_dir) if self.game_dir else "",
            data_dir=str(self.data_dir),
            extra_secrets=merged_secrets,
            custom_patterns=self.custom_patterns,
        )

    def export_failure_log(self, dest_path: Path, extra_secrets: list[str] | None = None) -> Path:
        dest_path.parent.mkdir(parents=True, exist_ok=True)
        dest_path.write_text(self.current_log(extra_secrets=extra_secrets), encoding="utf-8")
        return dest_path

    def run(
        self,
        runner: GameAdapterRunner,
        *,
        settings: dict[str, Any] | None = None,
        payload: dict[str, Any] | None = None,
        secrets: list[str] | None = None,
        timeout_ms: int | None = None,
        on_progress: Callable[[float, str, str], None] | None = None,
    ) -> PreparationResult:
        self._cancel_event.clear()
        with self._lock:
            self._log_lines.clear()

        def _handle_progress(frac: float, msg: str, step: str) -> None:
            pct = max(0, min(100, int(round(frac * 100))))
            self._append_log(f"[{pct}%] {step}: {msg}" if step else f"[{pct}%] {msg}")
            if on_progress is not None:
                on_progress(frac, msg, step)

        try:
            res = runner.stream_prepare_install(
                game_dir=str(self.game_dir) if self.game_dir else None,
                data_dir=str(self.data_dir),
                settings=settings,
                payload=payload,
                secrets=secrets,
                timeout_ms=timeout_ms if timeout_ms is not None else 600_000,
                cancel_event=self._cancel_event,
                on_progress=_handle_progress,
            )
        except AdapterError as exc:
            cleanup_partial_outputs(self.data_dir)
            self._append_log(f"ERROR: {exc}")
            return PreparationResult(
                ok=False,
                canceled=self._cancel_event.is_set(),
                error_message=str(exc),
                log_text=self.current_log(extra_secrets=secrets),
            )

        if res.stderr:
            self._append_log(res.stderr.strip())

        if not res.ok:
            is_canceled = res.error_code == "canceled" or self._cancel_event.is_set()
            cleanup_partial_outputs(self.data_dir)
            msg = res.error_message or ("Preparation canceled" if is_canceled else "Preparation failed")
            self._append_log(f"{'CANCELED' if is_canceled else 'FAILED'}: {msg}")
            return PreparationResult(
                ok=False,
                canceled=is_canceled,
                error_message=msg,
                log_text=self.current_log(extra_secrets=secrets),
            )

        return PreparationResult(
            ok=True,
            canceled=False,
            result=dict(res.result or {}),
            log_text="",
        )
