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
    ) -> list[str]:
        if not state.connected or not is_focused or is_game_running or is_capturing_binding:
            self._prev_buttons = set(state.buttons)
            self._repeat_dir = None
            return []

        cur = set(state.buttons)
        ax = abs(state.lx)
        ay = abs(state.ly)
        if ay >= ax and ay > self.stick_threshold:
            cur.add(DIR_UP if state.ly < 0 else DIR_DOWN)
        elif ax > ay and ax > self.stick_threshold:
            cur.add(DIR_LEFT if state.lx < 0 else DIR_RIGHT)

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
