import Foundation

public enum InputNames {
    private static let macKeyCodeMap: [UInt16: String] = [
        0: "KeyA", 1: "KeyS", 2: "KeyD", 3: "KeyF", 4: "KeyH", 5: "KeyG",
        6: "KeyZ", 7: "KeyX", 8: "KeyC", 9: "KeyV", 11: "KeyB", 12: "KeyQ",
        13: "KeyW", 14: "KeyE", 15: "KeyR", 16: "KeyY", 17: "KeyT",
        18: "Digit1", 19: "Digit2", 20: "Digit3", 21: "Digit4", 22: "Digit6",
        23: "Digit5", 24: "Equal", 25: "Digit9", 26: "Digit7", 27: "Minus",
        28: "Digit8", 29: "Digit0", 30: "BracketRight", 31: "KeyO", 32: "KeyU",
        33: "BracketLeft", 34: "KeyI", 35: "KeyP", 36: "Enter", 37: "KeyL",
        38: "KeyJ", 39: "Quote", 40: "KeyK", 41: "Semicolon", 42: "Backslash",
        43: "Comma", 44: "Slash", 45: "KeyN", 46: "KeyM", 47: "Period",
        48: "Tab", 49: "Space", 50: "Backquote", 51: "Backspace", 53: "Escape",
        56: "ShiftLeft", 57: "CapsLock", 58: "AltLeft", 59: "ControlLeft",
        60: "ShiftRight", 61: "AltRight", 62: "ControlRight",
        96: "F5", 97: "F6", 98: "F7", 99: "F3", 100: "F8", 101: "F9",
        103: "F11", 109: "F10", 111: "F12", 114: "Insert", 115: "Home",
        116: "PageUp", 117: "Delete", 118: "F4", 119: "End", 120: "F2",
        121: "PageDown", 122: "F1",
        123: "ArrowLeft", 124: "ArrowRight", 125: "ArrowDown", 126: "ArrowUp",
    ]

    private static let displayLabels: [String: String] = [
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
    ]

    public static func deviceForInput(_ canonical: String) -> String {
        if canonical.isEmpty { return "unknown" }
        if canonical.hasPrefix("Mouse") { return "mouse" }
        if canonical.hasPrefix("Wheel") { return "wheel" }
        if canonical.hasPrefix("Gamepad") { return "gamepad" }
        return "keyboard"
    }

    public static func slotForDevice(_ device: String) -> String {
        return device == "gamepad" ? "gamepad" : "keyboard"
    }

    public static func displayLabel(_ canonical: String) -> String {
        if canonical.isEmpty { return "" }
        if canonical.hasPrefix("Key") && canonical.count == 4 { return String(canonical.dropFirst(3)) }
        if canonical.hasPrefix("Digit") && canonical.count == 6 { return String(canonical.dropFirst(5)) }
        return displayLabels[canonical] ?? canonical
    }

    public static func fromMacKeyCode(_ keyCode: UInt16) -> String? {
        return macKeyCodeMap[keyCode]
    }

    public static func fromMacMouseButton(_ buttonNumber: Int) -> String? {
        switch buttonNumber {
        case 0: return "MouseLeft"
        case 1: return "MouseRight"
        case 2: return "MouseMiddle"
        case 3: return "MouseX1"
        case 4: return "MouseX2"
        default: return nil
        }
    }

    public static func fromMacScroll(deltaY: Double, deltaX: Double = 0) -> String? {
        if abs(deltaY) >= abs(deltaX) && deltaY != 0 {
            return deltaY > 0 ? "WheelUp" : "WheelDown"
        }
        if deltaX != 0 {
            return deltaX > 0 ? "WheelLeft" : "WheelRight"
        }
        return nil
    }

    public static func fromGamepadButton(_ name: String) -> String? {
        let low = name.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        switch low {
        case "a", "south", "cross": return "GamepadSouth"
        case "b", "east", "circle": return "GamepadEast"
        case "x", "west", "square": return "GamepadWest"
        case "y", "north", "triangle": return "GamepadNorth"
        case "lb", "l1", "leftshoulder": return "GamepadL1"
        case "rb", "r1", "rightshoulder": return "GamepadR1"
        case "lt", "l2", "lefttrigger": return "GamepadL2"
        case "rt", "r2", "righttrigger": return "GamepadR2"
        case "back", "select", "view": return "GamepadSelect"
        case "start", "menu", "options": return "GamepadStart"
        case "ls", "l3", "leftstick": return "GamepadL3"
        case "rs", "r3", "rightstick": return "GamepadR3"
        case "dpad_up": return "GamepadDpadUp"
        case "dpad_down": return "GamepadDpadDown"
        case "dpad_left": return "GamepadDpadLeft"
        case "dpad_right": return "GamepadDpadRight"
        default:
            return name.hasPrefix("Gamepad") && displayLabels[name] != nil ? name : nil
        }
    }

    public static func normalizeBindingsMap(_ raw: Any?, actions: [RebindActionSpec] = []) -> [String: [String: String]] {
        var out: [String: [String: String]] = [:]
        if let dict = raw as? [String: Any] {
            for (k, v) in dict {
                if let s = v as? String, !s.isEmpty {
                    let slot = slotForDevice(deviceForInput(s))
                    out[k] = [slot: s]
                } else if let d = v as? [String: Any] {
                    var slots: [String: String] = [:]
                    for (sk, sv) in d {
                        if let s = sv as? String, !s.isEmpty {
                            slots[sk == "gamepad" ? "gamepad" : "keyboard"] = s
                        }
                    }
                    if !slots.isEmpty { out[k] = slots }
                }
            }
        }
        for act in actions where out[act.id] == nil && !act.defaultBindings.isEmpty {
            out[act.id] = act.defaultBindings
        }
        return out
    }

    public static func defaultBindingsMap(_ actions: [RebindActionSpec]) -> [String: [String: String]] {
        var out: [String: [String: String]] = [:]
        for act in actions where !act.defaultBindings.isEmpty {
            out[act.id] = act.defaultBindings
        }
        return out
    }

    public static func applyPreset(_ actions: [RebindActionSpec], preset: RebindPresetSpec) -> [String: [String: String]] {
        var out: [String: [String: String]] = [:]
        for act in actions {
            if let p = preset.bindings[act.id] {
                out[act.id] = p
            } else if !act.defaultBindings.isEmpty {
                out[act.id] = act.defaultBindings
            }
        }
        return out
    }

    public static func applyBinding(
        _ bindings: [String: [String: String]],
        actions: [RebindActionSpec],
        actionId: String,
        canonical: String
    ) -> (bindings: [String: [String: String]], swappedWith: String?, error: String?) {
        let actMap = Dictionary(uniqueKeysWithValues: actions.map { ($0.id, $0) })
        let act = actMap[actionId]
        let dev = deviceForInput(canonical)
        if dev == "unknown" { return (bindings, nil, "unknown") }
        if let act = act, !act.allowedDevices.contains(dev) {
            return (bindings, nil, "disallowed")
        }
        let slot = slotForDevice(dev)
        var updated = bindings
        var curSlots = updated[actionId] ?? [:]
        let prevVal = curSlots[slot]
        var swapped: String? = nil
        let group = act?.group ?? "default"
        for (otherId, var otherSlots) in updated where otherId != actionId {
            let otherGroup = actMap[otherId]?.group ?? "default"
            if otherGroup != group { continue }
            if otherSlots[slot] == canonical {
                if let prev = prevVal, !prev.isEmpty {
                    otherSlots[slot] = prev
                } else {
                    otherSlots.removeValue(forKey: slot)
                }
                updated[otherId] = otherSlots
                swapped = otherId
                break
            }
        }
        curSlots[slot] = canonical
        updated[actionId] = curSlots
        return (updated, swapped, nil)
    }

    public static func clearBinding(
        _ bindings: [String: [String: String]],
        actions: [RebindActionSpec],
        actionId: String,
        slot: String
    ) -> [String: [String: String]] {
        if let act = actions.first(where: { $0.id == actionId }), !act.allowEmpty {
            return bindings
        }
        var updated = bindings
        if var cur = updated[actionId] {
            cur.removeValue(forKey: slot)
            updated[actionId] = cur
        }
        return updated
    }
}
