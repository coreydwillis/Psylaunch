// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;

namespace Psylaunch
{
    public static class InputNames
    {
        static readonly Dictionary<string, string> DisplayLabels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "Space", "Space" }, { "Enter", "Enter" }, { "Escape", "Esc" }, { "Tab", "Tab" },
            { "Backspace", "Backspace" }, { "Delete", "Delete" }, { "Insert", "Insert" },
            { "Home", "Home" }, { "End", "End" }, { "PageUp", "Page Up" }, { "PageDown", "Page Down" },
            { "ArrowUp", "Up" }, { "ArrowDown", "Down" }, { "ArrowLeft", "Left" }, { "ArrowRight", "Right" },
            { "ShiftLeft", "Left Shift" }, { "ShiftRight", "Right Shift" },
            { "ControlLeft", "Left Ctrl" }, { "ControlRight", "Right Ctrl" },
            { "AltLeft", "Left Alt" }, { "AltRight", "Right Alt" }, { "CapsLock", "Caps Lock" },
            { "Minus", "-" }, { "Equal", "=" }, { "BracketLeft", "[" }, { "BracketRight", "]" },
            { "Backslash", "\\" }, { "Semicolon", ";" }, { "Quote", "'" }, { "Backquote", "`" },
            { "Comma", "," }, { "Period", "." }, { "Slash", "/" },
            { "MouseLeft", "Left Mouse" }, { "MouseRight", "Right Mouse" },
            { "MouseMiddle", "Middle Mouse" }, { "MouseX1", "Mouse 4" }, { "MouseX2", "Mouse 5" },
            { "WheelUp", "Wheel Up" }, { "WheelDown", "Wheel Down" },
            { "WheelLeft", "Wheel Left" }, { "WheelRight", "Wheel Right" },
            { "GamepadSouth", "A / Cross" }, { "GamepadEast", "B / Circle" },
            { "GamepadWest", "X / Square" }, { "GamepadNorth", "Y / Triangle" },
            { "GamepadL1", "LB / L1" }, { "GamepadR1", "RB / R1" },
            { "GamepadL2", "LT / L2" }, { "GamepadR2", "RT / R2" },
            { "GamepadSelect", "View / Create" }, { "GamepadStart", "Menu / Options" },
            { "GamepadL3", "L3" }, { "GamepadR3", "R3" },
            { "GamepadDpadUp", "D-Pad Up" }, { "GamepadDpadDown", "D-Pad Down" },
            { "GamepadDpadLeft", "D-Pad Left" }, { "GamepadDpadRight", "D-Pad Right" },
        };

        static readonly Dictionary<int, string> WinVkToCanonical = new Dictionary<int, string>
        {
            { 0x08, "Backspace" }, { 0x09, "Tab" }, { 0x0D, "Enter" }, { 0x14, "CapsLock" },
            { 0x1B, "Escape" }, { 0x20, "Space" }, { 0x21, "PageUp" }, { 0x22, "PageDown" },
            { 0x23, "End" }, { 0x24, "Home" }, { 0x25, "ArrowLeft" }, { 0x26, "ArrowUp" },
            { 0x27, "ArrowRight" }, { 0x28, "ArrowDown" }, { 0x2D, "Insert" }, { 0x2E, "Delete" },
            { 0xA0, "ShiftLeft" }, { 0x10, "ShiftLeft" }, { 0xA1, "ShiftRight" },
            { 0xA2, "ControlLeft" }, { 0x11, "ControlLeft" }, { 0xA3, "ControlRight" },
            { 0xA4, "AltLeft" }, { 0x12, "AltLeft" }, { 0xA5, "AltRight" },
            { 0xBA, "Semicolon" }, { 0xBB, "Equal" }, { 0xBC, "Comma" }, { 0xBD, "Minus" },
            { 0xBE, "Period" }, { 0xBF, "Slash" }, { 0xC0, "Backquote" },
            { 0xDB, "BracketLeft" }, { 0xDC, "Backslash" }, { 0xDD, "BracketRight" }, { 0xDE, "Quote" },
        };

        public static string DeviceForInput(string canonical)
        {
            if (string.IsNullOrEmpty(canonical)) return "unknown";
            if (canonical.StartsWith("Mouse", StringComparison.Ordinal)) return "mouse";
            if (canonical.StartsWith("Wheel", StringComparison.Ordinal)) return "wheel";
            if (canonical.StartsWith("Gamepad", StringComparison.Ordinal)) return "gamepad";
            return "keyboard";
        }

        public static string SlotForDevice(string device)
        {
            return device == "gamepad" ? "gamepad" : "keyboard";
        }

        static readonly Dictionary<string, Dictionary<string, string>> StyleGamepadLabels =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                {
                    "xbox", new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "GamepadSouth", "A" }, { "GamepadEast", "B" }, { "GamepadWest", "X" }, { "GamepadNorth", "Y" },
                        { "GamepadL1", "LB" }, { "GamepadR1", "RB" }, { "GamepadL2", "LT" }, { "GamepadR2", "RT" },
                        { "GamepadSelect", "View" }, { "GamepadStart", "Menu" },
                        { "GamepadL3", "L3" }, { "GamepadR3", "R3" },
                    }
                },
                {
                    "playstation", new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "GamepadSouth", "Cross" }, { "GamepadEast", "Circle" }, { "GamepadWest", "Square" }, { "GamepadNorth", "Triangle" },
                        { "GamepadL1", "L1" }, { "GamepadR1", "R1" }, { "GamepadL2", "L2" }, { "GamepadR2", "R2" },
                        { "GamepadSelect", "Share / Create" }, { "GamepadStart", "Options" },
                        { "GamepadL3", "L3" }, { "GamepadR3", "R3" },
                    }
                },
                {
                    "nintendo", new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "GamepadSouth", "B" }, { "GamepadEast", "A" }, { "GamepadWest", "Y" }, { "GamepadNorth", "X" },
                        { "GamepadL1", "L" }, { "GamepadR1", "R" }, { "GamepadL2", "ZL" }, { "GamepadR2", "ZR" },
                        { "GamepadSelect", "Minus (-)" }, { "GamepadStart", "Plus (+)" },
                        { "GamepadL3", "LS" }, { "GamepadR3", "RS" },
                    }
                },
            };

        public static string DisplayLabel(string canonical, string style = "")
        {
            if (string.IsNullOrEmpty(canonical)) return "";
            if (canonical.StartsWith("Key", StringComparison.Ordinal) && canonical.Length == 4)
                return canonical.Substring(3);
            if (canonical.StartsWith("Digit", StringComparison.Ordinal) && canonical.Length == 6)
                return canonical.Substring(5);
            if (!string.IsNullOrEmpty(style))
            {
                Dictionary<string, string> smap;
                string slbl;
                if (StyleGamepadLabels.TryGetValue(style.Trim(), out smap) && smap.TryGetValue(canonical, out slbl))
                    return slbl;
            }
            string label;
            return DisplayLabels.TryGetValue(canonical, out label) ? label : canonical;
        }

        static readonly Dictionary<int, string> WinScanToCanonical = new Dictionary<int, string>
        {
            { 0x01, "Escape" },
            { 0x02, "Digit1" }, { 0x03, "Digit2" }, { 0x04, "Digit3" }, { 0x05, "Digit4" }, { 0x06, "Digit5" },
            { 0x07, "Digit6" }, { 0x08, "Digit7" }, { 0x09, "Digit8" }, { 0x0A, "Digit9" }, { 0x0B, "Digit0" },
            { 0x0C, "Minus" }, { 0x0D, "Equal" }, { 0x0E, "Backspace" }, { 0x0F, "Tab" },
            { 0x10, "KeyQ" }, { 0x11, "KeyW" }, { 0x12, "KeyE" }, { 0x13, "KeyR" }, { 0x14, "KeyT" },
            { 0x15, "KeyY" }, { 0x16, "KeyU" }, { 0x17, "KeyI" }, { 0x18, "KeyO" }, { 0x19, "KeyP" },
            { 0x1A, "BracketLeft" }, { 0x1B, "BracketRight" }, { 0x1C, "Enter" }, { 0x1D, "ControlLeft" },
            { 0x1E, "KeyA" }, { 0x1F, "KeyS" }, { 0x20, "KeyD" }, { 0x21, "KeyF" }, { 0x22, "KeyG" },
            { 0x23, "KeyH" }, { 0x24, "KeyJ" }, { 0x25, "KeyK" }, { 0x26, "KeyL" }, { 0x27, "Semicolon" },
            { 0x28, "Quote" }, { 0x29, "Backquote" }, { 0x2A, "ShiftLeft" }, { 0x2B, "Backslash" },
            { 0x2C, "KeyZ" }, { 0x2D, "KeyX" }, { 0x2E, "KeyC" }, { 0x2F, "KeyV" }, { 0x30, "KeyB" },
            { 0x31, "KeyN" }, { 0x32, "KeyM" }, { 0x33, "Comma" }, { 0x34, "Period" }, { 0x35, "Slash" },
            { 0x36, "ShiftRight" }, { 0x38, "AltLeft" }, { 0x39, "Space" }, { 0x3A, "CapsLock" },
            { 0x3B, "F1" }, { 0x3C, "F2" }, { 0x3D, "F3" }, { 0x3E, "F4" }, { 0x3F, "F5" }, { 0x40, "F6" },
            { 0x41, "F7" }, { 0x42, "F8" }, { 0x43, "F9" }, { 0x44, "F10" }, { 0x57, "F11" }, { 0x58, "F12" },
        };

        static readonly Dictionary<int, string> WinExtScanToCanonical = new Dictionary<int, string>
        {
            { 0x1C, "Enter" }, { 0x1D, "ControlRight" }, { 0x38, "AltRight" },
            { 0x47, "Home" }, { 0x48, "ArrowUp" }, { 0x49, "PageUp" },
            { 0x4B, "ArrowLeft" }, { 0x4D, "ArrowRight" },
            { 0x4F, "End" }, { 0x50, "ArrowDown" }, { 0x51, "PageDown" },
            { 0x52, "Insert" }, { 0x53, "Delete" },
        };

        public static string FromWindowsScanCode(int scanCode, bool extended)
        {
            string mapped;
            if (extended && WinExtScanToCanonical.TryGetValue(scanCode, out mapped))
                return mapped;
            return WinScanToCanonical.TryGetValue(scanCode, out mapped) ? mapped : null;
        }

        public static string FromWinFormsKey(int keyCode)
        {
            int vk = keyCode & 0xFFFF;
            if (vk >= 0x41 && vk <= 0x5A) return "Key" + (char)vk;
            if (vk >= 0x30 && vk <= 0x39) return "Digit" + (char)vk;
            if (vk >= 0x70 && vk <= 0x7B) return "F" + (vk - 0x6F);
            string mapped;
            return WinVkToCanonical.TryGetValue(vk, out mapped) ? mapped : null;
        }

        public static string FromWinFormsMouseButton(string buttonName)
        {
            switch ((buttonName ?? "").ToLowerInvariant())
            {
                case "left": return "MouseLeft";
                case "right": return "MouseRight";
                case "middle": return "MouseMiddle";
                case "xbutton1": return "MouseX1";
                case "xbutton2": return "MouseX2";
                default: return null;
            }
        }

        public static string FromWinFormsWheel(int delta)
        {
            if (delta > 0) return "WheelUp";
            if (delta < 0) return "WheelDown";
            return null;
        }

        static readonly Dictionary<string, string> LegacyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "space", "Space" }, { "enter", "Enter" }, { "return", "Enter" }, { "esc", "Escape" }, { "escape", "Escape" },
            { "tab", "Tab" }, { "backspace", "Backspace" }, { "del", "Delete" }, { "delete", "Delete" },
            { "ins", "Insert" }, { "insert", "Insert" }, { "home", "Home" }, { "end", "End" },
            { "pageup", "PageUp" }, { "page_up", "PageUp" }, { "pagedown", "PageDown" }, { "page_down", "PageDown" },
            { "up", "ArrowUp" }, { "arrowup", "ArrowUp" }, { "down", "ArrowDown" }, { "arrowdown", "ArrowDown" },
            { "left", "ArrowLeft" }, { "arrowleft", "ArrowLeft" }, { "right", "ArrowRight" }, { "arrowright", "ArrowRight" },
            { "shift", "ShiftLeft" }, { "lshift", "ShiftLeft" }, { "shiftleft", "ShiftLeft" }, { "leftshift", "ShiftLeft" },
            { "rshift", "ShiftRight" }, { "shiftright", "ShiftRight" }, { "rightshift", "ShiftRight" },
            { "ctrl", "ControlLeft" }, { "lctrl", "ControlLeft" }, { "controlleft", "ControlLeft" }, { "lcontrol", "ControlLeft" }, { "leftcontrol", "ControlLeft" },
            { "rctrl", "ControlRight" }, { "controlright", "ControlRight" }, { "rcontrol", "ControlRight" }, { "rightcontrol", "ControlRight" },
            { "alt", "AltLeft" }, { "lalt", "AltLeft" }, { "altleft", "AltLeft" }, { "lmenu", "AltLeft" }, { "leftalt", "AltLeft" },
            { "ralt", "AltRight" }, { "altright", "AltRight" }, { "rmenu", "AltRight" }, { "rightalt", "AltRight" },
            { "capslock", "CapsLock" }, { "caps_lock", "CapsLock" },
            { "mouse1", "MouseLeft" }, { "mouseleft", "MouseLeft" }, { "lbutton", "MouseLeft" },
            { "mouse2", "MouseRight" }, { "mouseright", "MouseRight" }, { "rbutton", "MouseRight" },
            { "mouse3", "MouseMiddle" }, { "mousemiddle", "MouseMiddle" }, { "mbutton", "MouseMiddle" },
            { "mouse4", "MouseX1" }, { "mousex1", "MouseX1" }, { "mouse5", "MouseX2" }, { "mousex2", "MouseX2" },
            { "wheelup", "WheelUp" }, { "wheeldown", "WheelDown" }, { "wheelleft", "WheelLeft" }, { "wheelright", "WheelRight" },
        };

        public static string ToCanonical(string raw)
        {
            string s = (raw ?? "").Trim();
            if (s.Length == 0) return "";
            if (DisplayLabels.ContainsKey(s)) return s;
            if (s.StartsWith("Key", StringComparison.Ordinal) && s.Length == 4 && s[3] >= 'A' && s[3] <= 'Z') return s;
            if (s.StartsWith("Digit", StringComparison.Ordinal) && s.Length == 6 && s[5] >= '0' && s[5] <= '9') return s;
            if (s.StartsWith("F", StringComparison.Ordinal) && s.Length >= 2 && s.Length <= 3)
            {
                int fn;
                if (int.TryParse(s.Substring(1), out fn) && fn >= 1 && fn <= 12) return s;
            }
            string low = s.ToLowerInvariant();
            if (low.Length == 1)
            {
                if (low[0] >= 'a' && low[0] <= 'z') return "Key" + char.ToUpperInvariant(low[0]);
                if (low[0] >= '0' && low[0] <= '9') return "Digit" + low[0];
            }
            if (low.StartsWith("f", StringComparison.Ordinal) && low.Length >= 2 && low.Length <= 3)
            {
                int fn;
                if (int.TryParse(low.Substring(1), out fn) && fn >= 1 && fn <= 12) return "F" + fn;
            }
            string mapped;
            if (LegacyMap.TryGetValue(low, out mapped)) return mapped;
            string pad = FromGamepadButton(s);
            if (!string.IsNullOrEmpty(pad)) return pad;
            return s;
        }

        public static string FromGamepadButton(string name)
        {
            string low = (name ?? "").Trim().ToLowerInvariant();
            switch (low)
            {
                case "a": case "south": case "cross": case "pada": case "nintendo_b": return "GamepadSouth";
                case "b": case "east": case "circle": case "padb": case "nintendo_a": return "GamepadEast";
                case "x": case "west": case "square": case "padx": case "nintendo_y": return "GamepadWest";
                case "y": case "north": case "triangle": case "pady": case "nintendo_x": return "GamepadNorth";
                case "lb": case "l1": case "l": case "leftshoulder": case "padlb": case "padl": return "GamepadL1";
                case "rb": case "r1": case "r": case "rightshoulder": case "padrb": case "padr": return "GamepadR1";
                case "lt": case "l2": case "zl": case "lefttrigger": case "padlt": case "padzl": return "GamepadL2";
                case "rt": case "r2": case "zr": case "righttrigger": case "padrt": case "padzr": return "GamepadR2";
                case "back": case "select": case "view": case "minus": case "share": case "create": case "padback": case "padminus": return "GamepadSelect";
                case "start": case "menu": case "options": case "plus": case "padstart": case "padplus": return "GamepadStart";
                case "ls": case "l3": case "leftstick": case "padlstick": return "GamepadL3";
                case "rs": case "r3": case "rightstick": case "padrstick": return "GamepadR3";
                case "dpad_up": case "paddpadup": return "GamepadDpadUp";
                case "dpad_down": case "paddpaddown": return "GamepadDpadDown";
                case "dpad_left": case "paddpadleft": return "GamepadDpadLeft";
                case "dpad_right": case "paddpadright": return "GamepadDpadRight";
                default:
                    return !string.IsNullOrEmpty(name) && name.StartsWith("Gamepad", StringComparison.Ordinal) && DisplayLabels.ContainsKey(name) ? name : null;
            }
        }

        static Dictionary<string, string> CanonicalizeSlotDict(IDictionary<string, string> src)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (src == null) return d;
            foreach (var kv in src) d[kv.Key] = ToCanonical(kv.Value);
            return d;
        }

        public static Dictionary<string, Dictionary<string, string>> NormalizeBindingsMap(object raw, IList<RebindActionSpec> actions = null)
        {
            var outMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            var dict = raw as IDictionary<string, object>;
            if (dict != null)
            {
                foreach (var kv in dict)
                {
                    if (kv.Value is string && ((string)kv.Value).Length > 0)
                    {
                        string val = ToCanonical((string)kv.Value);
                        string slot = SlotForDevice(DeviceForInput(val));
                        outMap[kv.Key] = new Dictionary<string, string>(StringComparer.Ordinal) { { slot, val } };
                    }
                    else if (kv.Value is IDictionary<string, object>)
                    {
                        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var skv in (IDictionary<string, object>)kv.Value)
                        {
                            if (skv.Value is string && ((string)skv.Value).Length > 0)
                                slots[skv.Key == "gamepad" ? "gamepad" : "keyboard"] = ToCanonical((string)skv.Value);
                        }
                        if (slots.Count > 0) outMap[kv.Key] = slots;
                    }
                }
            }
            if (actions != null)
            {
                foreach (var act in actions)
                {
                    if (!outMap.ContainsKey(act.Id) && act.DefaultBindings != null && act.DefaultBindings.Count > 0)
                        outMap[act.Id] = CanonicalizeSlotDict(act.DefaultBindings);
                }
            }
            return outMap;
        }

        public static Dictionary<string, Dictionary<string, string>> DefaultBindingsMap(IList<RebindActionSpec> actions)
        {
            var outMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (actions == null) return outMap;
            foreach (var act in actions)
                if (act.DefaultBindings != null && act.DefaultBindings.Count > 0)
                    outMap[act.Id] = CanonicalizeSlotDict(act.DefaultBindings);
            return outMap;
        }

        public static Dictionary<string, Dictionary<string, string>> ApplyPreset(IList<RebindActionSpec> actions, RebindPresetSpec preset)
        {
            var outMap = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (actions == null) return outMap;
            foreach (var act in actions)
            {
                Dictionary<string, string> p;
                if (preset != null && preset.Bindings != null && preset.Bindings.TryGetValue(act.Id, out p))
                    outMap[act.Id] = CanonicalizeSlotDict(p);
                else if (act.DefaultBindings != null && act.DefaultBindings.Count > 0)
                    outMap[act.Id] = CanonicalizeSlotDict(act.DefaultBindings);
            }
            return outMap;
        }

        public static Dictionary<string, Dictionary<string, string>> ApplyBinding(
            IDictionary<string, Dictionary<string, string>> bindings,
            IList<RebindActionSpec> actions,
            string actionId,
            string canonical,
            out string swappedWith,
            out string error)
        {
            swappedWith = null;
            error = null;
            canonical = ToCanonical(canonical);
            var actMap = new Dictionary<string, RebindActionSpec>(StringComparer.Ordinal);
            if (actions != null)
                foreach (var a in actions) actMap[a.Id] = a;
            RebindActionSpec act;
            actMap.TryGetValue(actionId, out act);
            string dev = DeviceForInput(canonical);
            if (dev == "unknown") { error = "unknown"; return new Dictionary<string, Dictionary<string, string>>(bindings); }
            if (act != null && act.AllowedDevices != null && !act.AllowedDevices.Contains(dev))
            {
                error = "disallowed";
                return new Dictionary<string, Dictionary<string, string>>(bindings);
            }
            string slot = SlotForDevice(dev);
            var updated = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var kv in bindings)
                updated[kv.Key] = new Dictionary<string, string>(kv.Value, StringComparer.Ordinal);
            Dictionary<string, string> curSlots;
            if (!updated.TryGetValue(actionId, out curSlots))
            {
                curSlots = new Dictionary<string, string>(StringComparer.Ordinal);
                updated[actionId] = curSlots;
            }
            string prevVal;
            curSlots.TryGetValue(slot, out prevVal);
            string group = act != null ? act.Group : "default";
            foreach (var kv in updated)
            {
                if (kv.Key == actionId) continue;
                RebindActionSpec otherAct;
                actMap.TryGetValue(kv.Key, out otherAct);
                string otherGroup = otherAct != null ? otherAct.Group : "default";
                if (otherGroup != group) continue;
                string otherVal;
                if (kv.Value.TryGetValue(slot, out otherVal) && otherVal == canonical && DeviceForInput(otherVal) == dev)
                {
                    if (!string.IsNullOrEmpty(prevVal)) kv.Value[slot] = prevVal;
                    else kv.Value.Remove(slot);
                    swappedWith = kv.Key;
                    break;
                }
            }
            curSlots[slot] = canonical;
            return updated;
        }

        public static Dictionary<string, Dictionary<string, string>> ClearBinding(
            IDictionary<string, Dictionary<string, string>> bindings,
            IList<RebindActionSpec> actions,
            string actionId,
            string slot)
        {
            if (actions != null)
            {
                foreach (var a in actions)
                {
                    if (a.Id == actionId && !a.AllowEmpty)
                        return new Dictionary<string, Dictionary<string, string>>(bindings);
                }
            }
            var updated = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            foreach (var kv in bindings)
                updated[kv.Key] = new Dictionary<string, string>(kv.Value, StringComparer.Ordinal);
            Dictionary<string, string> cur;
            if (updated.TryGetValue(actionId, out cur))
                cur.Remove(slot);
            return updated;
        }
    }
}
