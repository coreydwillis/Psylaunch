"""Linux Flatpak sandbox inspection and org.freedesktop.portal.Flatpak in-app self-update."""
from __future__ import annotations

import configparser
import threading
from pathlib import Path
from typing import Any, Callable, Mapping

PORTAL = "org.freedesktop.portal.Flatpak"
RUNNING, EMPTY, DONE, FAILED = 0, 1, 2, 3


class FlatpakNoUpdateError(RuntimeError):
    """Raised when the Flatpak remote reports no newer build for the installed branch."""


def is_flatpak(root: Path = Path("/")) -> bool:
    return (root / ".flatpak-info").is_file()


def flatpak_branch(root: Path = Path("/")) -> str:
    info = configparser.ConfigParser(interpolation=None, strict=False)
    try:
        info.read_string((root / ".flatpak-info").read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, configparser.Error):
        return "stable"
    branch = info.get("Instance", "branch", fallback="stable").strip()
    return branch or "stable"


def flatpak_app_id(root: Path = Path("/")) -> str:
    info = configparser.ConfigParser(interpolation=None, strict=False)
    try:
        info.read_string((root / ".flatpak-info").read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, configparser.Error):
        return ""
    return info.get("Application", "name", fallback="").strip()


def flatpak_progress_percent(info: Mapping[str, Any]) -> int:
    try:
        n_ops = max(1, int(info.get("n_ops") or 1))
        op = max(0, int(info.get("op") or 0))
        prog = max(0, int(info.get("progress") or 0))
    except (TypeError, ValueError):
        return 0
    return min(100, (op * 100 + prog) // n_ops)


def flatpak_error_ui_key(error_name: str) -> str | None:
    name = str(error_name or "")
    if name.endswith(".NotSupported"):
        return "ui.update.flatpak_not_supported"
    if name.endswith(".AccessDenied"):
        return "ui.update.flatpak_access_denied"
    return None


def install_flatpak_update(
    on_progress: Callable[[int], None] | None = None,
    *,
    cancel_event: threading.Event | None = None,
    portal_runner: Callable[[Callable[[int], None] | None, threading.Event | None], None] | None = None,
) -> None:
    """Ask the Flatpak portal to update this app in place. Call from a background thread."""
    if portal_runner is not None:
        portal_runner(on_progress, cancel_event)
        return

    from gi.repository import Gio, GLib
    from .updater import UpdateCanceledError

    if cancel_event is not None and cancel_event.is_set():
        raise UpdateCanceledError("Update canceled")

    context = GLib.MainContext.new()
    context.push_thread_default()
    bus = None
    monitor: str | None = None
    iface = f"{PORTAL}.UpdateMonitor"
    result: dict[str, Any] = {}
    sub_id: int | None = None
    timeout_source: Any = None
    canceled = False
    try:
        bus = Gio.DBusConnection.new_for_address_sync(
            Gio.dbus_address_get_for_bus_sync(Gio.BusType.SESSION, None),
            Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT | Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION,
            None,
            None,
        )
        loop = GLib.MainLoop.new(context, False)

        def on_signal(_bus, _sender, _path, _iface, _signal, params) -> None:
            info = params.unpack()[0]
            if info.get("status", RUNNING) != RUNNING:
                result.update(info)
                loop.quit()
            elif on_progress is not None:
                on_progress(flatpak_progress_percent(info))

        def on_closed(*_args) -> None:
            if "status" not in result:
                result.update(status=FAILED, error_message="The connection to Flatpak was lost.")
            loop.quit()

        def call(path: str, target_iface: str, method: str, args: GLib.Variant) -> tuple:
            return bus.call_sync(
                PORTAL,
                path,
                target_iface,
                method,
                args,
                None,
                Gio.DBusCallFlags.NONE,
                -1,
                None,
            ).unpack()

        def poll_cancel(_user_data: Any = None) -> bool:
            nonlocal canceled
            if cancel_event is not None and cancel_event.is_set():
                canceled = True
                loop.quit()
                return False
            return True

        def record_dbus_error(exc: Exception) -> None:
            remote_name = ""
            if Gio.DBusError.is_remote_error(exc):
                remote_name = Gio.DBusError.get_remote_error(exc) or ""
            result.update(status=FAILED, error=remote_name, error_message=str(exc))

        try:
            monitor = call(
                "/org/freedesktop/portal/Flatpak",
                PORTAL,
                "CreateUpdateMonitor",
                GLib.Variant("(a{sv})", ({},)),
            )[0]
            sub_id = bus.signal_subscribe(PORTAL, iface, "Progress", monitor, None, Gio.DBusSignalFlags.NONE, on_signal)
            bus.connect("closed", on_closed)
            if cancel_event is not None:
                timeout_source = GLib.timeout_source_new(150)
                timeout_source.set_callback(poll_cancel)
                timeout_source.attach(context)
            call(monitor, iface, "Update", GLib.Variant("(sa{sv})", ("", {})))
            loop.run()
        except GLib.Error as exc:
            record_dbus_error(exc)
    finally:
        if timeout_source is not None:
            try:
                timeout_source.destroy()
            except Exception:
                pass
        if bus is not None and not bus.is_closed():
            if sub_id is not None:
                try:
                    bus.signal_unsubscribe(sub_id)
                except Exception:
                    pass
            if monitor is not None:
                try:
                    bus.call_sync(
                        PORTAL,
                        monitor,
                        iface,
                        "Close",
                        GLib.Variant("()", ()),
                        None,
                        Gio.DBusCallFlags.NONE,
                        -1,
                        None,
                    )
                except Exception:
                    pass
            try:
                bus.close_sync(None)
            except Exception:
                pass
        context.pop_thread_default()

    if canceled:
        raise UpdateCanceledError("Update canceled")
    status = result.get("status", FAILED)
    if status == EMPTY:
        raise FlatpakNoUpdateError("ui.update.flatpak_no_update")
    if status == FAILED:
        err_key = flatpak_error_ui_key(str(result.get("error") or ""))
        if err_key is not None:
            raise RuntimeError(err_key)
        raise RuntimeError(str(result.get("error_message") or "Flatpak update failed."))


def restart_flatpak(
    command: list[str],
    *,
    spawn_runner: Callable[[list[str]], None] | None = None,
) -> None:
    """Spawn the updated Flatpak version and let the caller quit immediately."""
    if not command:
        raise ValueError("Flatpak restart command is required.")
    if spawn_runner is not None:
        spawn_runner(list(command))
        return

    from gi.repository import Gio, GLib

    latest_version = 2
    argv = ["sh", "-c", 'sleep 1; exec "$@"', "sh", *command]
    args = GLib.Variant(
        "(ayaaya{uh}a{ss}ua{sv})",
        (b"/\0", [arg.encode("utf-8") + b"\0" for arg in argv], {}, {}, latest_version, {}),
    )
    Gio.bus_get_sync(Gio.BusType.SESSION, None).call_sync(
        PORTAL,
        "/org/freedesktop/portal/Flatpak",
        PORTAL,
        "Spawn",
        args,
        None,
        Gio.DBusCallFlags.NONE,
        -1,
        None,
    )
