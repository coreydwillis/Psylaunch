"""Cross-OS controller navigation state machine and Steam OSK helpers."""
from __future__ import annotations

import os
from dataclasses import dataclass, field


STEAM_KEYBOARD_URI = "steam://open/keyboard"

DIR_UP = "up"
DIR_DOWN = "down"
DIR_LEFT = "left"
DIR_RIGHT = "right"
DIRS = (DIR_UP, DIR_DOWN, DIR_LEFT, DIR_RIGHT)


@dataclass(frozen=True)
class ControllerState:
    connected: bool = False
    buttons: frozenset[str] = field(default_factory=frozenset)
    lx: float = 0.0
    ly: float = 0.0
    style: str = "none"
    device_name: str = ""


def detect_controller_style(name: str = "", vendor_id: int = 0) -> str:
    if vendor_id == 0x057E:
        return "nintendo"
    if vendor_id == 0x054C:
        return "playstation"
    low = (name or "").lower()
    if "xbox" not in low and any(tok in low for tok in ("nintendo", "switch pro", "pro controller", "joy-con", "joycon", "horipad s")):
        return "nintendo"
    if "xbox" not in low and "microsoft" not in low and (
        any(tok in low for tok in ("dualsense", "dualshock", "playstation", "sony", "ps4", "ps5"))
        or low.startswith("wireless controller")
    ):
        return "playstation"
    return "xbox"


def is_steam_gamepad_ui(env: dict[str, str] | None = None) -> bool:
    e = os.environ if env is None else env
    return (
        e.get("SteamDeck") == "1"
        or e.get("SteamGamepadUI") == "1"
        or e.get("SteamTenfoot") == "1"
    )


class ControllerNavProcessor:
    """Processes raw controller state into debounced navigation actions."""

    def __init__(self, repeat_delay_ms: int = 380, repeat_interval_ms: int = 140, stick_threshold: float = 0.55) -> None:
        self.repeat_delay_ms = repeat_delay_ms
        self.repeat_interval_ms = repeat_interval_ms
        self.stick_threshold = stick_threshold
        self._prev_buttons: set[str] = set()
        self._repeat_dir: str | None = None
        self._repeat_at_ms: int = 0

    def reset(self) -> None:
        self._prev_buttons.clear()
        self._repeat_dir = None
        self._repeat_at_ms = 0

    def poll(
        self,
        state: ControllerState,
        now_ms: int,
        is_focused: bool = True,
        is_game_running: bool = False,
        is_capturing_binding: bool = False,
        nintendo_confirm_east: bool = True,
    ) -> list[str]:
        cur = set(state.buttons)
        ax = abs(state.lx)
        ay = abs(state.ly)
        if ay >= ax and ay > self.stick_threshold:
            cur.add(DIR_UP if state.ly < 0 else DIR_DOWN)
        elif ax > ay and ax > self.stick_threshold:
            cur.add(DIR_LEFT if state.lx < 0 else DIR_RIGHT)

        if not state.connected or not is_focused or is_game_running or is_capturing_binding:
            self._prev_buttons = cur
            self._repeat_dir = None
            return []

        pressed = cur - self._prev_buttons
        self._prev_buttons = cur

        cur_dirs = [d for d in DIRS if d in cur]
        nav_press = next((d for d in DIRS if d in pressed), None)

        if nav_press is not None:
            self._repeat_dir = nav_press
            self._repeat_at_ms = now_ms + self.repeat_delay_ms
        elif self._repeat_dir is not None and self._repeat_dir in cur_dirs and now_ms >= self._repeat_at_ms:
            nav_press = self._repeat_dir
            self._repeat_at_ms = now_ms + self.repeat_interval_ms
        elif not cur_dirs:
            self._repeat_dir = None

        actions: list[str] = []
        if "lb" in pressed:
            actions.append("page_prev")
        if "rb" in pressed:
            actions.append("page_next")
        if "start" in pressed:
            actions.append("launch")
        if state.style == "nintendo" and nintendo_confirm_east:
            if "b" in pressed:
                actions.append("select")
            if "a" in pressed:
                actions.append("back")
        else:
            if "a" in pressed:
                actions.append("select")
            if "b" in pressed:
                actions.append("back")
        if nav_press == DIR_UP:
            actions.append("move_up")
        elif nav_press == DIR_DOWN:
            actions.append("move_down")
        elif nav_press == DIR_LEFT:
            actions.append("move_left")
        elif nav_press == DIR_RIGHT:
            actions.append("move_right")
        return actions
