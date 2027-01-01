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

        public static string DisplayLabel(string canonical)
        {
            if (string.IsNullOrEmpty(canonical)) return "";
            if (canonical.StartsWith("Key", StringComparison.Ordinal) && canonical.Length == 4)
                return canonical.Substring(3);
            if (canonical.StartsWith("Digit", StringComparison.Ordinal) && canonical.Length == 6)
                return canonical.Substring(5);
            string label;
            return DisplayLabels.TryGetValue(canonical, out label) ? label : canonical;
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

        public static string FromGamepadButton(string name)
        {
            string low = (name ?? "").Trim().ToLowerInvariant();
            switch (low)
            {
                case "a": case "south": case "cross": return "GamepadSouth";
                case "b": case "east": case "circle": return "GamepadEast";
                case "x": case "west": case "square": return "GamepadWest";
                case "y": case "north": case "triangle": return "GamepadNorth";
                case "lb": case "l1": case "leftshoulder": return "GamepadL1";
                case "rb": case "r1": case "rightshoulder": return "GamepadR1";
                case "lt": case "l2": case "lefttrigger": return "GamepadL2";
                case "rt": case "r2": case "righttrigger": return "GamepadR2";
                case "back": case "select": case "view": return "GamepadSelect";
                case "start": case "menu": case "options": return "GamepadStart";
                case "ls": case "l3": case "leftstick": return "GamepadL3";
                case "rs": case "r3": case "rightstick": return "GamepadR3";
                case "dpad_up": return "GamepadDpadUp";
                case "dpad_down": return "GamepadDpadDown";
                case "dpad_left": return "GamepadDpadLeft";
                case "dpad_right": return "GamepadDpadRight";
                default:
                    return !string.IsNullOrEmpty(name) && name.StartsWith("Gamepad", StringComparison.Ordinal) && DisplayLabels.ContainsKey(name) ? name : null;
            }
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
                        string val = (string)kv.Value;
                        string slot = SlotForDevice(DeviceForInput(val));
                        outMap[kv.Key] = new Dictionary<string, string>(StringComparer.Ordinal) { { slot, val } };
                    }
                    else if (kv.Value is IDictionary<string, object>)
                    {
                        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (var skv in (IDictionary<string, object>)kv.Value)
                        {
                            if (skv.Value is string && ((string)skv.Value).Length > 0)
                                slots[skv.Key == "gamepad" ? "gamepad" : "keyboard"] = (string)skv.Value;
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
                        outMap[act.Id] = new Dictionary<string, string>(act.DefaultBindings, StringComparer.Ordinal);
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
                    outMap[act.Id] = new Dictionary<string, string>(act.DefaultBindings, StringComparer.Ordinal);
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
                    outMap[act.Id] = new Dictionary<string, string>(p, StringComparer.Ordinal);
                else if (act.DefaultBindings != null && act.DefaultBindings.Count > 0)
                    outMap[act.Id] = new Dictionary<string, string>(act.DefaultBindings, StringComparer.Ordinal);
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
                if (kv.Value.TryGetValue(slot, out otherVal) && otherVal == canonical)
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
