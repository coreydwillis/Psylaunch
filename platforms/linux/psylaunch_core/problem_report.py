"""Declarative redacted Problem Report generator across platforms."""
from __future__ import annotations

import os
import platform
import re
import threading
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

from .manifest import ResolvedManifest, resolve_safe_path

_DEFAULT_RULES: tuple[tuple[re.Pattern[str], str], ...] = (
    (re.compile(r"([\\/]+(?:Users|home|run[\\/]+media|media)[\\/]+)[^\\/]+", re.IGNORECASE), "(user)"),
    (re.compile(r"()\b[a-z][a-z0-9+.-]*://(?:join|invite|room)/\S+", re.IGNORECASE), "<INVITE>"),
    (re.compile(r"()\b(?!https?://)[a-z][a-z0-9+.-]*://[^\s/]+/[A-Za-z0-9_-]{1,32}(?:#\S+)?", re.IGNORECASE), "<INVITE>"),
    (re.compile(r"()(?<![\w-])[\w-]{2,32}@[\w.-]+:\d{1,5}(?:#\S+)?", re.IGNORECASE), "<INVITE>"),
    (re.compile(r"()\bPSY(?:-[0-9A-F]{4}){3}\b", re.IGNORECASE), "<INVITE>"),
    (re.compile(r"()\b(?:https?://)?(?:discord\.gg|discord(?:app)?\.com/invite|discord-\d+:/)/\S+", re.IGNORECASE), "<INVITE>"),
    (re.compile(r"((?:password|passwd|token|secret|api[_-]?key|room[_-]?code|authorization)\w*\s*[=:]\s*)[^\s(](?:[^\r\n()]*[^\s()])?", re.IGNORECASE), "(password)"),
    (re.compile(r"()[\w.+-]+@[\w-]+(?:\.[\w-]+)+", re.IGNORECASE), "<EMAIL>"),
    (re.compile(r"()(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?(?!\d|\.\d)"), "<IP>"),
    (re.compile(r"()(?<![\w:])(?=[0-9a-f:]*\d)(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?::(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?(?![\w:])", re.IGNORECASE), "<IP>"),
    (re.compile(r"()(?<![\w:])(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{1,4}(?![\w:])", re.IGNORECASE), "<IP>"),
    (re.compile(r"()\b7656119\d{10}\b"), "<STEAM_ID>"),
)

_SENSITIVE_KEY_PARTS = ("password", "passwd", "token", "secret", "api_key", "apikey", "authorization", "room_code", "roomcode", "invite")
MAX_LOG_BYTES = 2 * 1024 * 1024


def _replace_exact_path(text: str, raw_path: str, token: str) -> str:
    clean = raw_path.rstrip("/\\")
    if len(clean) <= 3:
        return text
    pattern = re.compile(re.escape(clean) + r"(?=[\\/\s'\":;,)]|$)", re.IGNORECASE)
    return pattern.sub(token, text)


def redact_report_text(
    text: str,
    *,
    home: str = "",
    game_dir: str = "",
    data_dir: str = "",
    extra_secrets: list[str] | None = None,
    custom_patterns: list[str] | None = None,
) -> str:
    """Scrub local paths, usernames, IPs, invites, tokens, and custom regex matches."""
    out = (text or "").replace("\r", "")
    if data_dir:
        out = _replace_exact_path(out, data_dir, "<DATA_DIR>")
    if game_dir:
        out = _replace_exact_path(out, game_dir, "<GAME_DIR>")
    if home:
        out = _replace_exact_path(out, home, "<HOME>")

    for secret in extra_secrets or []:
        if secret:
            out = out.replace(secret, "[REDACTED]")

    compiled_custom: list[re.Pattern[str]] = []
    for raw_pat in custom_patterns or []:
        if isinstance(raw_pat, str) and raw_pat:
            try:
                compiled_custom.append(re.compile(raw_pat, re.IGNORECASE))
            except re.error:
                continue

    lines: list[str] = []
    for line in out.split("\n"):
        for pat in compiled_custom:
            line = pat.sub("[REDACTED]", line)
        for pat, replacement in _DEFAULT_RULES:
            line = pat.sub(lambda m, rep=replacement: m.group(1) + rep, line)
        lines.append(line)
    return "\n".join(lines)


def _tail_file(path: Path, max_lines: int) -> str | None:
    try:
        with path.open("rb") as fh:
            fh.seek(0, 2)
            size = fh.tell()
            fh.seek(max(0, size - MAX_LOG_BYTES))
            text = fh.read().decode("utf-8", errors="replace")
    except OSError:
        return None
    lines = text.replace("\r", "").strip("\n").split("\n")
    if len(lines) > max_lines:
        return "\n".join([f"({len(lines) - max_lines} earlier lines left out)", *lines[-max_lines:]])
    return "\n".join(lines)


def _collect_env_secrets() -> list[str]:
    secrets: list[str] = []
    for key, val in os.environ.items():
        low = key.lower()
        if any(part in low for part in _SENSITIVE_KEY_PARTS) and len(val) >= 4:
            secrets.append(val)
    return secrets


def generate_problem_report(
    manifest: ResolvedManifest,
    *,
    data_dir: Path,
    game_dir: Path | None,
    edition_status: str = "unknown",
    edition_label: str = "",
    settings: dict[str, Any] | None = None,
    extra_secrets: list[str] | None = None,
    home_dir: Path | None = None,
    adapter_runner: Any = None,
) -> str:
    """Build a redacted plain-text diagnostic report driven by capabilities.problemReport."""
    pr_cap = manifest.capabilities.get("problemReport") or {}
    custom_patterns = [str(p) for p in (pr_cap.get("redactPatterns") or []) if isinstance(p, str)]
    max_lines = int(pr_cap.get("maxLogLines") or 500)
    log_files = [str(p) for p in (pr_cap.get("logFiles") or []) if isinstance(p, str)]
    home_str = str(home_dir or Path.home())

    all_secrets = list(extra_secrets or [])
    all_secrets.extend(_collect_env_secrets())

    lines: list[str] = [
        f"{manifest.product_name} Problem Report",
        "",
        "Local paths, usernames, IP addresses, invites, passwords, and secrets were removed.",
        "Review this file before sharing it.",
        "",
        f"Product: {manifest.product_name} v{manifest.product_version}",
        f"Platform: {manifest.platform} ({manifest.environment})",
        f"System: {platform.system()} {platform.release()} {platform.machine()}",
        f"Edition: {edition_status}" + (f" ({edition_label})" if edition_label else ""),
        "",
        "== Settings ==",
    ]

    if settings:
        shown = 0
        for key in sorted(settings):
            low = key.lower()
            ctrl = manifest.controls_by_id.get(key)
            if (ctrl is not None and ctrl.type == "secret") or any(p in low for p in _SENSITIVE_KEY_PARTS):
                continue
            val = settings[key]
            if isinstance(val, bool):
                lines.append(f"{key}: {'on' if val else 'off'}")
                shown += 1
            elif isinstance(val, (int, float)):
                lines.append(f"{key}: {val}")
                shown += 1
            elif isinstance(val, str) and len(val) <= 64 and "/" not in val and "\\" not in val:
                lines.append(f"{key}: {val}")
                shown += 1
        if shown == 0:
            lines.append("None")
    else:
        lines.append("None")

    if adapter_runner is not None and hasattr(adapter_runner, "invoke_optional"):
        diag_res = adapter_runner.invoke_optional(
            "diagnose",
            game_dir=str(game_dir) if game_dir else None,
            data_dir=str(data_dir),
            settings=settings or {},
            secrets=all_secrets,
        )
        if diag_res is not None and diag_res.ok and isinstance(diag_res.result, dict):
            diag_body = diag_res.result
            diag_lines: list[str] = []
            diag_map = diag_body.get("diagnostics")
            if isinstance(diag_map, dict):
                for dk in sorted(diag_map.keys()):
                    low_dk = str(dk).lower()
                    if any(p in low_dk for p in _SENSITIVE_KEY_PARTS):
                        continue
                    diag_lines.append(f"{dk}: {diag_map[dk]}")
            diag_warnings = diag_body.get("warnings")
            if isinstance(diag_warnings, list):
                for w in diag_warnings:
                    if w is not None and str(w).strip():
                        diag_lines.append(f"WARNING: {str(w).strip()}")
            diag_sections = diag_body.get("sections")
            if isinstance(diag_sections, list):
                for sec in diag_sections:
                    if isinstance(sec, dict) and sec.get("title"):
                        diag_lines.append(f"--- {sec['title']} ---")
                        diag_lines.append(str(sec.get("body") or ""))
            if diag_lines:
                lines.extend(["", "== Adapter Diagnostics ==", *diag_lines])

    seen_logs = {rel.lower() for rel in log_files}
    effective_logs = list(log_files)
    for builtin_log in ("launcher.log", "crash.log"):
        if builtin_log not in seen_logs and (data_dir / builtin_log).is_file():
            seen_logs.add(builtin_log)
            effective_logs.append(builtin_log)

    for rel in effective_logs:
        try:
            candidate = resolve_safe_path(data_dir, rel, "problemReport.logFiles")
        except Exception:
            continue
        content = _tail_file(candidate, max_lines)
        if content is not None:
            lines.extend(["", f"== {rel} ==", content or "Empty"])

    raw = "\n".join(lines) + "\n"
    return redact_report_text(
        raw,
        home=home_str,
        game_dir=str(game_dir) if game_dir else "",
        data_dir=str(data_dir),
        extra_secrets=all_secrets,
        custom_patterns=custom_patterns,
    )


def write_problem_report(dest_path: Path, report_text: str) -> Path:
    dest_path.parent.mkdir(parents=True, exist_ok=True)
    tmp = dest_path.with_name(dest_path.name + ".tmp")
    tmp.write_text(report_text, encoding="utf-8")
    os.replace(tmp, dest_path)
    return dest_path


class LauncherLogger:
    """Thread-safe, redacted, size-rotating logger writing launcher.log and crash.log in data_dir."""

    DEFAULT_MAX_BYTES = 512 * 1024

    def __init__(
        self,
        data_dir: Path | str,
        game_dir: Path | str | None = None,
        *,
        home_dir: Path | str | None = None,
        extra_secrets: list[str] | None = None,
        custom_patterns: list[str] | None = None,
        max_bytes: int = DEFAULT_MAX_BYTES,
    ) -> None:
        self.data_dir = Path(data_dir).resolve()
        self._game_dir = str(game_dir) if game_dir else ""
        self._home_dir = str(home_dir or Path.home())
        self._extra_secrets = list(extra_secrets or [])
        self._custom_patterns = list(custom_patterns or [])
        self._max_bytes = max(1024, int(max_bytes))
        self._lock = threading.Lock()

    @property
    def log_path(self) -> Path:
        return self.data_dir / "launcher.log"

    @property
    def crash_log_path(self) -> Path:
        return self.data_dir / "crash.log"

    def set_context(self, game_dir: Path | str | None, extra_secrets: list[str] | None = None) -> None:
        with self._lock:
            self._game_dir = str(game_dir) if game_dir else ""
            if extra_secrets is not None:
                self._extra_secrets = list(extra_secrets)

    def info(self, message: str) -> None:
        self.log("INFO", message)

    def warn(self, message: str) -> None:
        self.log("WARN", message)

    def error(self, message: str) -> None:
        self.log("ERROR", message)

    def log(self, level: str, message: str) -> None:
        self._write_entry(self.log_path, level, message)

    def log_crash(self, context: str, detail: str) -> None:
        body = f"{context}\n{detail}" if context else (detail or "")
        self._write_entry(self.crash_log_path, "FATAL", body)
        first = next((ln for ln in (detail or "").splitlines() if ln.strip()), "")
        self._write_entry(self.log_path, "ERROR", f"Unhandled crash ({context or 'unknown'}): {first}")

    def _rotate_if_needed(self, path: Path) -> None:
        try:
            if path.is_file() and path.stat().st_size >= self._max_bytes:
                backup = path.with_name(path.name + ".1")
                if backup.exists():
                    backup.unlink(missing_ok=True)
                os.replace(path, backup)
        except OSError:
            pass

    def _write_entry(self, path: Path, level: str, message: str) -> None:
        with self._lock:
            try:
                self.data_dir.mkdir(parents=True, exist_ok=True)
                self._rotate_if_needed(path)
                secrets = [*self._extra_secrets, *_collect_env_secrets()]
                redacted = redact_report_text(
                    message or "",
                    home=self._home_dir,
                    game_dir=self._game_dir,
                    data_dir=str(self.data_dir),
                    extra_secrets=secrets,
                    custom_patterns=self._custom_patterns,
                )
                ts = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
                line = f"{ts} [{(level or 'INFO').upper()}] {redacted.rstrip()}\n"
                with path.open("a", encoding="utf-8") as fh:
                    fh.write(line)
            except OSError:
                pass
