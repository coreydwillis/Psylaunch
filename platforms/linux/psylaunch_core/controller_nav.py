"""Cross-OS controller navigation state machine and Steam OSK helpers."""
from __future__ import annotations

import math
import os
import struct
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


def is_steam_virtual_pad(name: str = "", vendor_id: int = 0) -> bool:
    if vendor_id == 0x28DE:
        return True
    low = (name or "").lower()
    return any(tok in low for tok in ("steam virtual", "steam deck", "valve", "neptune", "virtual gamepad"))


def choose_preferred_controller(devices: list[tuple[str, int]] | tuple[tuple[str, int], ...]) -> tuple[str, str]:
    """Choose the preferred controller family and name, ranking external PS/Switch pads above Steam Deck virtual pads."""
    if not devices:
        return "none", ""
    best_prio = -1
    best_style = "xbox"
    best_name = ""
    for name, vid in devices:
        virt = is_steam_virtual_pad(name, vid)
        st = "xbox" if virt else detect_controller_style(name, vid)
        if not virt and st in ("playstation", "nintendo"):
            prio = 3
        elif not virt:
            prio = 2
        else:
            prio = 1
        if prio > best_prio:
            best_prio = prio
            best_style = st
            best_name = name or ""
    return best_style, best_name


def build_sdl_gamecontroller_config(swap_abxy: bool = False) -> str:
    """Return curated SDL_GAMECONTROLLERCONFIG entries for DualShock 4, DualSense, Switch Pro, and Xbox."""
    sw_ab = "b:b1,a:b0" if swap_abxy else "a:b1,b:b0"
    sw_xy = "y:b3,x:b2" if swap_abxy else "x:b3,y:b2"
    mappings = (
        "030000004c050000c405000011010000,PS4 Controller,"
        "a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,"
        "leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,"
        "rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
        "030000004c050000cc09000011010000,PS4 Controller v2,"
        "a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,"
        "leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,"
        "rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
        "030000004c050000e60c000011010000,PS5 DualSense,"
        "a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,"
        "leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,"
        "rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
        f"030000007e0500000920000011010000,Nintendo Switch Pro Controller,"
        f"{sw_ab},{sw_xy},back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b12,"
        "leftshoulder:b4,leftstick:b10,lefttrigger:b6,leftx:a0,lefty:a1,"
        "rightshoulder:b5,rightstick:b11,righttrigger:b7,rightx:a2,righty:a3,start:b9,",
        "030000005e040000120b000005050000,Xbox Series Controller,"
        "a:b0,b:b1,back:b6,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b8,"
        "leftshoulder:b4,leftstick:b9,lefttrigger:a2,leftx:a0,lefty:a1,"
        "rightshoulder:b5,rightstick:b10,righttrigger:a5,rightx:a3,righty:a4,start:b7,x:b2,y:b3,",
    )
    return "\n".join(mappings)


def merge_sdl_gamecontroller_config(existing: str | None, extra: str) -> str:
    """Merge SDL_GAMECONTROLLERCONFIG lines while deduplicating by lowercase GUID prefix."""
    out: list[str] = []
    seen_guids: set[str] = set()
    for block in (existing or "", extra or ""):
        for raw_line in block.replace("\r\n", "\n").split("\n"):
            line = raw_line.strip()
            if not line:
                continue
            guid = line.split(",", 1)[0].strip().lower()
            if guid and guid in seen_guids:
                continue
            if guid:
                seen_guids.add(guid)
            out.append(line)
    return "\n".join(out)


def _i16_le(buf: bytes | bytearray, off: int) -> int:
    return int(struct.unpack_from("<h", buf, off)[0])


def parse_sony_imu(
    buf: bytes | bytearray,
    is_dualsense: bool,
    is_bt: bool,
) -> tuple[tuple[int, int, int], tuple[int, int, int]] | None:
    """Consumer-callable helper: parse raw (gyro, accel) triplets from DualShock 4 or DualSense HID reports.

    Not wired into the pre-launch GTK joystick navigation loop; games and adapters call this directly.
    """
    if not buf:
        return None
    length = len(buf)
    rep_id = buf[0]
    if is_dualsense:
        if rep_id == 0x01 and not is_bt and length >= 11:
            hdr = 1
        elif rep_id == 0x31:
            hdr = 2
        else:
            return None
        if length < hdr + 27:
            return None
        g_off = hdr + 15
        a_off = hdr + 21
    else:
        if rep_id == 0x01 and not is_bt:
            hdr = 1
        elif rep_id == 0x11:
            hdr = 3
        else:
            return None
        if length < hdr + 24:
            return None
        g_off = hdr + 12
        a_off = hdr + 18
    gyro = (_i16_le(buf, g_off), _i16_le(buf, g_off + 2), _i16_le(buf, g_off + 4))
    accel = (_i16_le(buf, a_off), _i16_le(buf, a_off + 2), _i16_le(buf, a_off + 4))
    return gyro, accel


def parse_nintendo_imu(
    buf: bytes | bytearray,
) -> tuple[tuple[int, int, int], tuple[int, int, int]] | None:
    """Consumer-callable helper: parse the first raw (gyro, accel) frame from Switch Pro report 0x30.

    Not wired into the pre-launch GTK joystick navigation loop; games and adapters call this directly.
    """
    if not buf or len(buf) < 25 or buf[0] != 0x30:
        return None
    accel = (_i16_le(buf, 13), _i16_le(buf, 15), _i16_le(buf, 17))
    gyro = (_i16_le(buf, 19), _i16_le(buf, 21), _i16_le(buf, 23))
    return gyro, accel


class GyroMotionProcessor:
    """Consumer-callable reference gyro resting-bias re-learner and lean/aim integrator.

    Shared across the three cores for game/adapter reuse and contract testing; the pre-launch
    launcher shell itself forwards persisted gyro settings rather than driving game aim.
    """

    COUNTS_PER_DPS = 16.4
    MAX_STEP_SECONDS = 0.05
    REST_DELTA_DPS = 2.0
    REST_ABS_MAX_DPS = 6.0
    REST_NEAR_BIAS_DPS = 3.0
    DEADZONE_DPS = 0.8
    STEADY_RELEARN_SAMPLES = 6

    def __init__(self) -> None:
        self.bias_dps: list[float] = [0.0, 0.0, 0.0]
        self.prev_raw_dps: list[float] = [0.0, 0.0, 0.0]
        self.has_prev: bool = False
        self.bias_ready: bool = False
        self.steady_samples: int = 0
        self.yaw_deg: float = 0.0
        self.pitch_deg: float = 0.0
        self.roll_deg: float = 0.0
        self.has_roll: bool = False
        self.samples: int = 0

    def reset(self) -> None:
        self.bias_dps = [0.0, 0.0, 0.0]
        self.prev_raw_dps = [0.0, 0.0, 0.0]
        self.has_prev = False
        self.bias_ready = False
        self.steady_samples = 0
        self.yaw_deg = 0.0
        self.pitch_deg = 0.0
        self.roll_deg = 0.0
        self.has_roll = False
        self.samples = 0

    def update(self, gx: float, gy: float, gz: float, ax: float, ay: float, az: float, dt: float) -> None:
        if dt <= 0.0:
            return
        step = min(float(dt), self.MAX_STEP_SECONDS)
        raw_dps = [gx / self.COUNTS_PER_DPS, gy / self.COUNTS_PER_DPS, gz / self.COUNTS_PER_DPS]
        is_steady = self.has_prev and all(abs(raw_dps[i] - self.prev_raw_dps[i]) <= self.REST_DELTA_DPS for i in range(3))
        within_abs_rest = all(abs(raw_dps[i]) <= self.REST_ABS_MAX_DPS for i in range(3))
        within_near_bias = self.bias_ready and all(abs(raw_dps[i] - self.bias_dps[i]) <= self.REST_NEAR_BIAS_DPS for i in range(3))
        if is_steady and (within_abs_rest or within_near_bias):
            self.steady_samples += 1
            if not self.bias_ready:
                for i in range(3):
                    self.bias_dps[i] = 0.5 * (self.prev_raw_dps[i] + raw_dps[i])
                self.bias_ready = True
            elif within_near_bias:
                for i in range(3):
                    self.bias_dps[i] += (raw_dps[i] - self.bias_dps[i]) * 0.02
            elif within_abs_rest and self.steady_samples >= self.STEADY_RELEARN_SAMPLES:
                for i in range(3):
                    self.bias_dps[i] += (raw_dps[i] - self.bias_dps[i]) * 0.35
        else:
            self.steady_samples = 0

        self.prev_raw_dps = raw_dps
        self.has_prev = True

        rates = [0.0, 0.0, 0.0]
        for i in range(3):
            r = raw_dps[i] - self.bias_dps[i]
            rates[i] = 0.0 if abs(r) < self.DEADZONE_DPS else r
        self.pitch_deg += rates[0] * step
        self.yaw_deg -= rates[1] * step

        mag = math.sqrt(ax * ax + ay * ay + az * az)
        if mag > 2048.0:
            ratio = max(-1.0, min(1.0, ax / mag))
            roll = -math.asin(ratio) * (180.0 / math.pi)
            if not self.has_roll:
                self.roll_deg = roll
                self.has_roll = True
            else:
                self.roll_deg += (roll - self.roll_deg) * 0.2
        self.samples += 1

    def take_aim_delta(self) -> tuple[float, float]:
        yaw = self.yaw_deg
        pitch = self.pitch_deg
        self.yaw_deg = 0.0
        self.pitch_deg = 0.0
        return yaw, pitch

    @staticmethod
    def lean_amount(roll_deg: float, sensitivity: float = 1.0, invert: bool = False) -> float:
        deadzone_deg = 10.0
        span_deg = 30.0
        sens = max(0.25, min(4.0, float(sensitivity)))
        mag = abs(roll_deg)
        if mag <= deadzone_deg:
            return 0.0
        amt = max(0.0, min(1.0, (mag - deadzone_deg) / (span_deg / sens)))
        if roll_deg < 0.0:
            amt = -amt
        return -amt if invert else amt


class RadialWheelSelector:
    """Clean-room radial weapon wheel slot math and hold/point/release state."""

    def __init__(self, slot_count: int = 8, deadzone: float = 0.5) -> None:
        self.slot_count = max(2, int(slot_count))
        self.deadzone = float(deadzone)
        self.is_open = False
        self.selected_slot = -1

    @classmethod
    def from_theme(cls, theme: Any) -> "RadialWheelSelector":
        return cls(slot_count=int(theme.slot_count), deadzone=float(theme.deadzone))

    @staticmethod
    def slot_for_stick(rx: float, ry: float, slot_count: int = 8, deadzone: float = 0.5) -> int:
        if rx * rx + ry * ry < deadzone * deadzone:
            return -1
        turns = (math.atan2(rx, ry) / (2.0 * math.pi)) % 1.0
        return int(turns * slot_count + 0.5) % slot_count

    def update(self, held: bool, rx: float, ry: float) -> int:
        if held:
            if not self.is_open:
                self.is_open = True
                self.selected_slot = -1
            slot = self.slot_for_stick(rx, ry, self.slot_count, self.deadzone)
            if slot >= 0:
                self.selected_slot = slot
            return -1
        if self.is_open:
            pick = self.selected_slot
            self.is_open = False
            self.selected_slot = -1
            return pick
        return -1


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

    def _current_set(self, state: ControllerState) -> set[str]:
        cur = set(state.buttons)
        ax = abs(state.lx)
        ay = abs(state.ly)
        if ay >= ax and ay > self.stick_threshold:
            cur.add(DIR_UP if state.ly < 0 else DIR_DOWN)
        elif ax > ay and ax > self.stick_threshold:
            cur.add(DIR_LEFT if state.lx < 0 else DIR_RIGHT)
        return cur

    def sync_held_buttons(self, state: ControllerState) -> None:
        """Record currently held buttons without emitting navigation actions."""
        self._prev_buttons = self._current_set(state)
        self._repeat_dir = None

    @staticmethod
    def is_cancel_input(canonical: str, style: str = "xbox", nintendo_confirm_east: bool = True) -> bool:
        """True when a canonical gamepad button acts as Back/Cancel for modals."""
        if canonical == "GamepadSelect":
            return True
        if (style or "").lower() == "nintendo" and nintendo_confirm_east:
            return canonical == "GamepadSouth"
        return canonical == "GamepadEast"

    def poll(
        self,
        state: ControllerState,
        now_ms: int,
        is_focused: bool = True,
        is_game_running: bool = False,
        is_capturing_binding: bool = False,
        nintendo_confirm_east: bool = True,
    ) -> list[str]:
        cur = self._current_set(state)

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
        if "select" in pressed and "back" not in actions:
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
