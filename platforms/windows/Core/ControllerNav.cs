// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;

namespace Psylaunch
{
    public sealed class ControllerState
    {
        public bool Connected;
        public HashSet<string> Buttons = new HashSet<string>(StringComparer.Ordinal);
        public double LX;
        public double LY;
        public string Style = "none";
        public string DeviceName = "";

        public ControllerState() { }

        public ControllerState(
            bool connected,
            IEnumerable<string> buttons,
            double lx = 0.0,
            double ly = 0.0,
            string style = "none",
            string deviceName = "")
        {
            Connected = connected;
            if (buttons != null)
                foreach (var b in buttons) Buttons.Add(b);
            LX = lx;
            LY = ly;
            Style = string.IsNullOrEmpty(style) ? (connected ? "xbox" : "none") : style;
            DeviceName = deviceName ?? "";
        }
    }

    public sealed class ControllerNavProcessor
    {
        public const string SteamKeyboardUri = "steam://open/keyboard";
        static readonly string[] Dirs = { "up", "down", "left", "right" };

        readonly long _repeatDelayMs;
        readonly long _repeatIntervalMs;
        readonly double _stickThreshold;
        HashSet<string> _prevButtons = new HashSet<string>(StringComparer.Ordinal);
        string _repeatDir;
        long _repeatAtMs;

        public ControllerNavProcessor(long repeatDelayMs = 380, long repeatIntervalMs = 140, double stickThreshold = 0.55)
        {
            _repeatDelayMs = repeatDelayMs;
            _repeatIntervalMs = repeatIntervalMs;
            _stickThreshold = stickThreshold;
        }

        public static string DetectControllerStyle(string name = "", int vendorId = 0)
        {
            if (vendorId == 0x057E) return "nintendo";
            if (vendorId == 0x054C) return "playstation";
            string low = (name ?? "").ToLowerInvariant();
            if (!low.Contains("xbox") && (low.Contains("nintendo") || low.Contains("switch pro")
                || low.Contains("pro controller") || low.Contains("joy-con")
                || low.Contains("joycon") || low.Contains("horipad s")))
                return "nintendo";
            if (!low.Contains("xbox") && !low.Contains("microsoft") && (low.Contains("dualsense") || low.Contains("dualshock")
                || low.Contains("playstation") || low.Contains("sony") || low.Contains("ps4") || low.Contains("ps5")
                || low.StartsWith("wireless controller", StringComparison.Ordinal)))
                return "playstation";
            return "xbox";
        }

        public static bool IsSteamGamepadUI()
        {
            return Environment.GetEnvironmentVariable("SteamDeck") == "1"
                || Environment.GetEnvironmentVariable("SteamGamepadUI") == "1"
                || Environment.GetEnvironmentVariable("SteamTenfoot") == "1";
        }

        public void Reset()
        {
            _prevButtons.Clear();
            _repeatDir = null;
            _repeatAtMs = 0;
        }

        public List<string> Poll(
            ControllerState state,
            long nowMs,
            bool isFocused = true,
            bool isGameRunning = false,
            bool isCapturingBinding = false,
            bool nintendoConfirmEast = true)
        {
            var actions = new List<string>();
            var cur = state != null ? new HashSet<string>(state.Buttons, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            if (state != null)
            {
                double ax = Math.Abs(state.LX);
                double ay = Math.Abs(state.LY);
                if (ay >= ax && ay > _stickThreshold)
                    cur.Add(state.LY < 0 ? "up" : "down");
                else if (ax > ay && ax > _stickThreshold)
                    cur.Add(state.LX < 0 ? "left" : "right");
            }

            if (state == null || !state.Connected || !isFocused || isGameRunning || isCapturingBinding)
            {
                _prevButtons = cur;
                _repeatDir = null;
                return actions;
            }

            var pressed = new HashSet<string>(cur, StringComparer.Ordinal);
            pressed.ExceptWith(_prevButtons);
            _prevButtons = cur;

            var curDirs = new List<string>();
            string navPress = null;
            foreach (var d in Dirs)
            {
                if (cur.Contains(d)) curDirs.Add(d);
                if (navPress == null && pressed.Contains(d)) navPress = d;
            }

            if (navPress != null)
            {
                _repeatDir = navPress;
                _repeatAtMs = nowMs + _repeatDelayMs;
            }
            else if (_repeatDir != null && curDirs.Contains(_repeatDir) && nowMs >= _repeatAtMs)
            {
                navPress = _repeatDir;
                _repeatAtMs = nowMs + _repeatIntervalMs;
            }
            else if (curDirs.Count == 0)
            {
                _repeatDir = null;
            }

            if (pressed.Contains("lb")) actions.Add("page_prev");
            if (pressed.Contains("rb")) actions.Add("page_next");
            if (pressed.Contains("start")) actions.Add("launch");
            if (string.Equals(state.Style, "nintendo", StringComparison.OrdinalIgnoreCase) && nintendoConfirmEast)
            {
                if (pressed.Contains("b")) actions.Add("select");
                if (pressed.Contains("a")) actions.Add("back");
            }
            else
            {
                if (pressed.Contains("a")) actions.Add("select");
                if (pressed.Contains("b")) actions.Add("back");
            }
            if (navPress == "up") actions.Add("move_up");
            else if (navPress == "down") actions.Add("move_down");
            else if (navPress == "left") actions.Add("move_left");
            else if (navPress == "right") actions.Add("move_right");
            return actions;
        }
    }
}
