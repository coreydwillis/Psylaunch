"""Canonical cross-OS input names, OS converters, and rebind conflict resolution."""
from __future__ import annotations

from typing import Any

# Linux evdev physical keycode (GDK hardware_keycode - 8) -> canonical input name
_EVDEV_TO_CANONICAL: dict[int, str] = {
    1: "Escape",
    2: "Digit1", 3: "Digit2", 4: "Digit3", 5: "Digit4", 6: "Digit5",
    7: "Digit6", 8: "Digit7", 9: "Digit8", 10: "Digit9", 11: "Digit0",
    12: "Minus", 13: "Equal", 14: "Backspace", 15: "Tab",
    16: "KeyQ", 17: "KeyW", 18: "KeyE", 19: "KeyR", 20: "KeyT",
    21: "KeyY", 22: "KeyU", 23: "KeyI", 24: "KeyO", 25: "KeyP",
    26: "BracketLeft", 27: "BracketRight", 28: "Enter", 29: "ControlLeft",
    30: "KeyA", 31: "KeyS", 32: "KeyD", 33: "KeyF", 34: "KeyG",
    35: "KeyH", 36: "KeyJ", 37: "KeyK", 38: "KeyL", 39: "Semicolon",
    40: "Quote", 41: "Backquote", 42: "ShiftLeft", 43: "Backslash",
    44: "KeyZ", 45: "KeyX", 46: "KeyC", 47: "KeyV", 48: "KeyB",
    49: "KeyN", 50: "KeyM", 51: "Comma", 52: "Period", 53: "Slash",
    54: "ShiftRight", 56: "AltLeft", 57: "Space", 58: "CapsLock",
    59: "F1", 60: "F2", 61: "F3", 62: "F4", 63: "F5", 64: "F6",
    65: "F7", 66: "F8", 67: "F9", 68: "F10", 87: "F11", 88: "F12",
    97: "ControlRight", 100: "AltRight",
    102: "Home", 103: "ArrowUp", 104: "PageUp",
    105: "ArrowLeft", 106: "ArrowRight", 107: "End",
    108: "ArrowDown", 109: "PageDown", 110: "Insert", 111: "Delete",
}

_GDK_KEYVAL_TO_CANONICAL: dict[str, str] = {
    "space": "Space", "return": "Enter", "kp_enter": "Enter",
    "escape": "Escape", "tab": "Tab", "iso_left_tab": "Tab",
    "backspace": "Backspace", "delete": "Delete", "insert": "Insert",
    "home": "Home", "end": "End", "page_up": "PageUp", "page_down": "PageDown",
    "up": "ArrowUp", "down": "ArrowDown", "left": "ArrowLeft", "right": "ArrowRight",
    "shift_l": "ShiftLeft", "shift_r": "ShiftRight",
    "control_l": "ControlLeft", "control_r": "ControlRight",
    "alt_l": "AltLeft", "alt_r": "AltRight", "caps_lock": "CapsLock",
    "minus": "Minus", "equal": "Equal", "bracketleft": "BracketLeft",
    "bracketright": "BracketRight", "backslash": "Backslash",
    "semicolon": "Semicolon", "apostrophe": "Quote", "grave": "Backquote",
    "comma": "Comma", "period": "Period", "slash": "Slash",
}

_MOUSE_BUTTONS: dict[int, str] = {
    1: "MouseLeft",
    2: "MouseMiddle",
    3: "MouseRight",
    8: "MouseX1",
    9: "MouseX2",
}

_DISPLAY_LABELS: dict[str, str] = {
    "Space": "Space", "Enter": "Enter", "Escape": "Esc", "Tab": "Tab",
    "Backspace": "Backspace", "Delete": "Delete", "Insert": "Insert",
    "Home": "Home", "End": "End", "PageUp": "Page Up", "PageDown": "Page Down",
    "ArrowUp": "Up", "ArrowDown": "Down", "ArrowLeft": "Left", "ArrowRight": "Right",
    "ShiftLeft": "Left Shift", "ShiftRight": "Right Shift",
    "ControlLeft": "Left Ctrl", "ControlRight": "Right Ctrl",
    "AltLeft": "Left Alt", "AltRight": "Right Alt", "CapsLock": "Caps Lock",
    "Minus": "-", "Equal": "=", "BracketLeft": "[", "BracketRight": "]",
    "Backslash": "\\", "Semicolon": ";", "Quote": "'", "Backquote": "`",
    "Comma": ",", "Period": ".", "Slash": "/",
    "MouseLeft": "Left Mouse", "MouseRight": "Right Mouse",
    "MouseMiddle": "Middle Mouse", "MouseX1": "Mouse 4", "MouseX2": "Mouse 5",
    "WheelUp": "Wheel Up", "WheelDown": "Wheel Down",
    "WheelLeft": "Wheel Left", "WheelRight": "Wheel Right",
    "GamepadSouth": "A / Cross", "GamepadEast": "B / Circle",
    "GamepadWest": "X / Square", "GamepadNorth": "Y / Triangle",
    "GamepadL1": "LB / L1", "GamepadR1": "RB / R1",
    "GamepadL2": "LT / L2", "GamepadR2": "RT / R2",
    "GamepadSelect": "View / Create", "GamepadStart": "Menu / Options",
    "GamepadL3": "L3", "GamepadR3": "R3",
    "GamepadDpadUp": "D-Pad Up", "GamepadDpadDown": "D-Pad Down",
    "GamepadDpadLeft": "D-Pad Left", "GamepadDpadRight": "D-Pad Right",
}


_STYLE_GAMEPAD_LABELS: dict[str, dict[str, str]] = {
    "xbox": {
        "GamepadSouth": "A", "GamepadEast": "B", "GamepadWest": "X", "GamepadNorth": "Y",
        "GamepadL1": "LB", "GamepadR1": "RB", "GamepadL2": "LT", "GamepadR2": "RT",
        "GamepadSelect": "View", "GamepadStart": "Menu",
        "GamepadL3": "L3", "GamepadR3": "R3",
    },
    "playstation": {
        "GamepadSouth": "Cross", "GamepadEast": "Circle", "GamepadWest": "Square", "GamepadNorth": "Triangle",
        "GamepadL1": "L1", "GamepadR1": "R1", "GamepadL2": "L2", "GamepadR2": "R2",
        "GamepadSelect": "Share / Create", "GamepadStart": "Options",
        "GamepadL3": "L3", "GamepadR3": "R3",
    },
    "nintendo": {
        "GamepadSouth": "B", "GamepadEast": "A", "GamepadWest": "Y", "GamepadNorth": "X",
        "GamepadL1": "L", "GamepadR1": "R", "GamepadL2": "ZL", "GamepadR2": "ZR",
        "GamepadSelect": "Minus (-)", "GamepadStart": "Plus (+)",
        "GamepadL3": "LS", "GamepadR3": "RS",
    },
}


def device_for_input(canonical: str) -> str:
    if not canonical:
        return "unknown"
    if canonical.startswith("Mouse"):
        return "mouse"
    if canonical.startswith("Wheel"):
        return "wheel"
    if canonical.startswith("Gamepad"):
        return "gamepad"
    return "keyboard"


def slot_for_device(device: str) -> str:
    return "gamepad" if device == "gamepad" else "keyboard"


def display_label(canonical: str, style: str = "") -> str:
    if not canonical:
        return ""
    if canonical.startswith("Key") and len(canonical) == 4:
        return canonical[3:]
    if canonical.startswith("Digit") and len(canonical) == 6:
        return canonical[5:]
    if style:
        smap = _STYLE_GAMEPAD_LABELS.get(style.strip().lower())
        if smap and canonical in smap:
            return smap[canonical]
    return _DISPLAY_LABELS.get(canonical, canonical)


def from_gdk_key(keyval: int = 0, keycode: int = 0, name: str = "") -> str | None:
    if keycode > 8:
        evdev = keycode - 8
        if evdev in _EVDEV_TO_CANONICAL:
            return _EVDEV_TO_CANONICAL[evdev]
    low = (name or "").strip().lower()
    if len(low) == 1:
        if "a" <= low <= "z":
            return f"Key{low.upper()}"
        if "0" <= low <= "9":
            return f"Digit{low}"
    if low in _GDK_KEYVAL_TO_CANONICAL:
        return _GDK_KEYVAL_TO_CANONICAL[low]
    if low.startswith("f") and low[1:].isdigit():
        num = int(low[1:])
        if 1 <= num <= 12:
            return f"F{num}"
    return None


def from_gdk_mouse_button(button: int) -> str | None:
    return _MOUSE_BUTTONS.get(int(button))


def from_gdk_scroll(dx: float, dy: float) -> str | None:
    if abs(dy) >= abs(dx) and dy != 0:
        return "WheelUp" if dy < 0 else "WheelDown"
    if dx != 0:
        return "WheelLeft" if dx < 0 else "WheelRight"
    return None


def to_canonical(raw: str) -> str:
    s = (raw or "").strip()
    if not s:
        return ""
    if s in _DISPLAY_LABELS or (s.startswith("Key") and len(s) == 4 and "A" <= s[3] <= "Z") or (
        s.startswith("Digit") and len(s) == 6 and "0" <= s[5] <= "9"
    ) or (s.startswith("F") and s[1:].isdigit() and 1 <= int(s[1:]) <= 12):
        return s
    low = s.lower()
    if len(low) == 1:
        if "a" <= low <= "z":
            return f"Key{low.upper()}"
        if "0" <= low <= "9":
            return f"Digit{low}"
    if low.startswith("f") and low[1:].isdigit():
        num = int(low[1:])
        if 1 <= num <= 12:
            return f"F{num}"
    legacy_map = {
        "space": "Space", "enter": "Enter", "return": "Enter", "esc": "Escape", "escape": "Escape",
        "tab": "Tab", "backspace": "Backspace", "del": "Delete", "delete": "Delete",
        "ins": "Insert", "insert": "Insert", "home": "Home", "end": "End",
        "pageup": "PageUp", "page_up": "PageUp", "pagedown": "PageDown", "page_down": "PageDown",
        "up": "ArrowUp", "arrowup": "ArrowUp", "down": "ArrowDown", "arrowdown": "ArrowDown",
        "left": "ArrowLeft", "arrowleft": "ArrowLeft", "right": "ArrowRight", "arrowright": "ArrowRight",
        "shift": "ShiftLeft", "lshift": "ShiftLeft", "shiftleft": "ShiftLeft", "leftshift": "ShiftLeft",
        "rshift": "ShiftRight", "shiftright": "ShiftRight", "rightshift": "ShiftRight",
        "ctrl": "ControlLeft", "lctrl": "ControlLeft", "controlleft": "ControlLeft", "lcontrol": "ControlLeft", "leftcontrol": "ControlLeft",
        "rctrl": "ControlRight", "controlright": "ControlRight", "rcontrol": "ControlRight", "rightcontrol": "ControlRight",
        "alt": "AltLeft", "lalt": "AltLeft", "altleft": "AltLeft", "lmenu": "AltLeft", "leftalt": "AltLeft",
        "ralt": "AltRight", "altright": "AltRight", "rmenu": "AltRight", "rightalt": "AltRight",
        "capslock": "CapsLock", "caps_lock": "CapsLock",
        "mouse1": "MouseLeft", "mouseleft": "MouseLeft", "lbutton": "MouseLeft",
        "mouse2": "MouseRight", "mouseright": "MouseRight", "rbutton": "MouseRight",
        "mouse3": "MouseMiddle", "mousemiddle": "MouseMiddle", "mbutton": "MouseMiddle",
        "mouse4": "MouseX1", "mousex1": "MouseX1", "mouse5": "MouseX2", "mousex2": "MouseX2",
        "wheelup": "WheelUp", "wheeldown": "WheelDown", "wheelleft": "WheelLeft", "wheelright": "WheelRight",
    }
    if low in legacy_map:
        return legacy_map[low]
    pad = from_gamepad_button(s)
    if pad:
        return pad
    return s


def from_gamepad_button(name: str) -> str | None:
    low = (name or "").strip().lower()
    mapping = {
        "a": "GamepadSouth", "south": "GamepadSouth", "cross": "GamepadSouth", "pada": "GamepadSouth", "nintendo_b": "GamepadSouth",
        "b": "GamepadEast", "east": "GamepadEast", "circle": "GamepadEast", "padb": "GamepadEast", "nintendo_a": "GamepadEast",
        "x": "GamepadWest", "west": "GamepadWest", "square": "GamepadWest", "padx": "GamepadWest", "nintendo_y": "GamepadWest",
        "y": "GamepadNorth", "north": "GamepadNorth", "triangle": "GamepadNorth", "pady": "GamepadNorth", "nintendo_x": "GamepadNorth",
        "lb": "GamepadL1", "l1": "GamepadL1", "l": "GamepadL1", "leftshoulder": "GamepadL1", "padlb": "GamepadL1", "padl": "GamepadL1",
        "rb": "GamepadR1", "r1": "GamepadR1", "r": "GamepadR1", "rightshoulder": "GamepadR1", "padrb": "GamepadR1", "padr": "GamepadR1",
        "lt": "GamepadL2", "l2": "GamepadL2", "zl": "GamepadL2", "lefttrigger": "GamepadL2", "padlt": "GamepadL2", "padzl": "GamepadL2",
        "rt": "GamepadR2", "r2": "GamepadR2", "zr": "GamepadR2", "righttrigger": "GamepadR2", "padrt": "GamepadR2", "padzr": "GamepadR2",
        "back": "GamepadSelect", "select": "GamepadSelect", "view": "GamepadSelect", "minus": "GamepadSelect", "share": "GamepadSelect", "create": "GamepadSelect", "padback": "GamepadSelect", "padminus": "GamepadSelect",
        "start": "GamepadStart", "menu": "GamepadStart", "options": "GamepadStart", "plus": "GamepadStart", "padstart": "GamepadStart", "padplus": "GamepadStart",
        "ls": "GamepadL3", "l3": "GamepadL3", "leftstick": "GamepadL3", "padlstick": "GamepadL3",
        "rs": "GamepadR3", "r3": "GamepadR3", "rightstick": "GamepadR3", "padrstick": "GamepadR3",
        "dpad_up": "GamepadDpadUp", "paddpadup": "GamepadDpadUp",
        "dpad_down": "GamepadDpadDown", "paddpaddown": "GamepadDpadDown",
        "dpad_left": "GamepadDpadLeft", "paddpadleft": "GamepadDpadLeft",
        "dpad_right": "GamepadDpadRight", "paddpadright": "GamepadDpadRight",
    }
    if name in _DISPLAY_LABELS and name.startswith("Gamepad"):
        return name
    return mapping.get(low)


def normalize_bindings_map(raw: Any, actions: tuple[Any, ...] | list[Any] = ()) -> dict[str, dict[str, str]]:
    out: dict[str, dict[str, str]] = {}
    if isinstance(raw, dict):
        for k, v in raw.items():
            aid = str(k)
            if isinstance(v, str) and v:
                canon = to_canonical(v)
                slot = slot_for_device(device_for_input(canon))
                out[aid] = {slot: canon}
            elif isinstance(v, dict):
                slots: dict[str, str] = {}
                for sk, sv in v.items():
                    if isinstance(sv, str) and sv:
                        canon = to_canonical(sv)
                        ns = "gamepad" if sk == "gamepad" else "keyboard"
                        slots[ns] = canon
                if slots:
                    out[aid] = slots
    for act in actions:
        if act.id not in out and act.default_bindings:
            out[act.id] = {sk: to_canonical(sv) for sk, sv in act.default_bindings.items()}
    return out


def default_bindings_map(actions: tuple[Any, ...] | list[Any]) -> dict[str, dict[str, str]]:
    return {
        act.id: {sk: to_canonical(sv) for sk, sv in act.default_bindings.items()}
        for act in actions if act.default_bindings
    }


def apply_preset(actions: tuple[Any, ...] | list[Any], preset: Any) -> dict[str, dict[str, str]]:
    out: dict[str, dict[str, str]] = {}
    for act in actions:
        p = preset.bindings.get(act.id)
        if p:
            out[act.id] = {sk: to_canonical(sv) for sk, sv in p.items()}
        elif act.default_bindings:
            out[act.id] = {sk: to_canonical(sv) for sk, sv in act.default_bindings.items()}
    return out


def apply_binding(
    bindings: dict[str, dict[str, str]],
    actions: tuple[Any, ...] | list[Any],
    action_id: str,
    canonical: str,
) -> tuple[dict[str, dict[str, str]], str | None, str | None]:
    """Apply canonical input to action_id; swap conflicts only within same device, group & slot."""
    canonical = to_canonical(canonical)
    act_map = {a.id: a for a in actions}
    act = act_map.get(action_id)
    dev = device_for_input(canonical)
    if dev == "unknown":
        return bindings, None, "unknown"
    if act is not None and dev not in act.allowed_devices:
        return bindings, None, "disallowed"
    slot = slot_for_device(dev)
    updated = {k: dict(v) for k, v in bindings.items()}
    cur_slots = updated.setdefault(action_id, {})
    prev_val = cur_slots.get(slot)
    swapped_id: str | None = None
    group = act.group if act is not None else "default"
    for other_id, other_slots in updated.items():
        if other_id == action_id:
            continue
        other_act = act_map.get(other_id)
        other_group = other_act.group if other_act is not None else "default"
        if other_group != group:
            continue
        other_val = other_slots.get(slot)
        if other_val == canonical and device_for_input(other_val) == dev:
            if prev_val and device_for_input(prev_val) == dev:
                other_slots[slot] = prev_val
            elif prev_val:
                other_slots[slot] = prev_val
            else:
                other_slots.pop(slot, None)
            swapped_id = other_id
            break
    cur_slots[slot] = canonical
    return updated, swapped_id, None


def clear_binding(
    bindings: dict[str, dict[str, str]],
    actions: tuple[Any, ...] | list[Any],
    action_id: str,
    slot: str,
) -> dict[str, dict[str, str]]:
    act_map = {a.id: a for a in actions}
    act = act_map.get(action_id)
    if act is not None and not act.allow_empty:
        return bindings
    updated = {k: dict(v) for k, v in bindings.items()}
    if action_id in updated:
        updated[action_id].pop(slot, None)
    return updated
