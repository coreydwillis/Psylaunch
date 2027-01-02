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

        public static bool IsSteamVirtualPad(string name = "", int vendorId = 0)
        {
            if (vendorId == 0x28DE) return true;
            string low = (name ?? "").ToLowerInvariant();
            return low.Contains("steam virtual") || low.Contains("steam deck")
                || low.Contains("valve") || low.Contains("neptune") || low.Contains("virtual gamepad");
        }

        public static void ChoosePreferredController(IList<KeyValuePair<string, int>> devices, out string style, out string deviceName)
        {
            if (devices == null || devices.Count == 0)
            {
                style = "none";
                deviceName = "";
                return;
            }
            int bestPrio = -1;
            string bestStyle = "xbox";
            string bestName = "";
            for (int i = 0; i < devices.Count; i++)
            {
                string nm = devices[i].Key ?? "";
                int vid = devices[i].Value;
                bool virt = IsSteamVirtualPad(nm, vid);
                string st = virt ? "xbox" : DetectControllerStyle(nm, vid);
                int prio = (!virt && (st == "playstation" || st == "nintendo")) ? 3 : (!virt ? 2 : 1);
                if (prio > bestPrio)
                {
                    bestPrio = prio;
                    bestStyle = st;
                    bestName = nm;
                }
            }
            style = bestStyle;
            deviceName = bestName;
        }

        public static string BuildSdlGamecontrollerConfig(bool swapAbxy = false)
        {
            string swAb = swapAbxy ? "b:b1,a:b0" : "a:b1,b:b0";
            string swXy = swapAbxy ? "y:b3,x:b2" : "x:b3,y:b2";
            string[] mappings =
            {
                "030000004c050000c405000011010000,PS4 Controller,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
                "030000004c050000cc09000011010000,PS4 Controller v2,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
                "030000004c050000e60c000011010000,PS5 DualSense,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
                "030000007e0500000920000011010000,Nintendo Switch Pro Controller," + swAb + "," + swXy + ",back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b12,leftshoulder:b4,leftstick:b10,lefttrigger:b6,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b11,righttrigger:b7,rightx:a2,righty:a3,start:b9,",
                "030000005e040000120b000005050000,Xbox Series Controller,a:b0,b:b1,back:b6,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b8,leftshoulder:b4,leftstick:b9,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b10,righttrigger:a5,rightx:a3,righty:a4,start:b7,x:b2,y:b3,"
            };
            return string.Join("\n", mappings);
        }

        public static string MergeSdlGamecontrollerConfig(string existing, string extra)
        {
            var output = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] blocks = { existing ?? "", extra ?? "" };
            for (int b = 0; b < blocks.Length; b++)
            {
                string[] lines = blocks[b].Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    int comma = line.IndexOf(',');
                    string guid = (comma >= 0 ? line.Substring(0, comma) : line).Trim();
                    if (guid.Length > 0 && !seen.Add(guid)) continue;
                    output.Add(line);
                }
            }
            return string.Join("\n", output.ToArray());
        }

        public void Reset()
        {
            _prevButtons.Clear();
            _repeatDir = null;
            _repeatAtMs = 0;
        }

        HashSet<string> CurrentSet(ControllerState state)
        {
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
            return cur;
        }

        public void SyncHeldButtons(ControllerState state)
        {
            _prevButtons = CurrentSet(state);
            _repeatDir = null;
        }

        public static bool IsCancelInput(string canonical, string style = "xbox", bool nintendoConfirmEast = true)
        {
            if (string.Equals(canonical, "GamepadSelect", StringComparison.Ordinal)) return true;
            if (string.Equals(style, "nintendo", StringComparison.OrdinalIgnoreCase) && nintendoConfirmEast)
                return string.Equals(canonical, "GamepadSouth", StringComparison.Ordinal);
            return string.Equals(canonical, "GamepadEast", StringComparison.Ordinal);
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
            var cur = CurrentSet(state);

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
            if (pressed.Contains("select") && !actions.Contains("back"))
                actions.Add("back");
            if (navPress == "up") actions.Add("move_up");
            else if (navPress == "down") actions.Add("move_down");
            else if (navPress == "left") actions.Add("move_left");
            else if (navPress == "right") actions.Add("move_right");
            return actions;
        }
    }

    /// <summary>Consumer-callable reference gyro resting-bias re-learner and lean/aim integrator; not wired into the pre-launch UI loop.</summary>
    public sealed class GyroMotionProcessor
    {
        public const double CountsPerDps = 16.4;
        public const double MaxStepSeconds = 0.05;
        public const double RestDeltaDps = 2.0;
        public const double RestAbsMaxDps = 6.0;
        public const double RestNearBiasDps = 3.0;
        public const double DeadzoneDps = 0.8;
        public const int SteadyRelearnSamples = 6;

        public readonly double[] BiasDps = new double[3];
        public readonly double[] PrevRawDps = new double[3];
        public bool HasPrev { get; private set; }
        public bool BiasReady { get; private set; }
        public int SteadySamples { get; private set; }
        public double YawDeg { get; private set; }
        public double PitchDeg { get; private set; }
        public double RollDeg { get; private set; }
        public bool HasRoll { get; private set; }
        public int Samples { get; private set; }

        public void Reset()
        {
            for (int i = 0; i < 3; i++) { BiasDps[i] = 0.0; PrevRawDps[i] = 0.0; }
            HasPrev = false;
            BiasReady = false;
            SteadySamples = 0;
            YawDeg = 0.0;
            PitchDeg = 0.0;
            RollDeg = 0.0;
            HasRoll = false;
            Samples = 0;
        }

        public void Update(double gx, double gy, double gz, double ax, double ay, double az, double dt)
        {
            if (dt <= 0.0) return;
            double step = dt > MaxStepSeconds ? MaxStepSeconds : dt;
            double[] rawDps = { gx / CountsPerDps, gy / CountsPerDps, gz / CountsPerDps };

            bool isSteady = HasPrev
                && Math.Abs(rawDps[0] - PrevRawDps[0]) <= RestDeltaDps
                && Math.Abs(rawDps[1] - PrevRawDps[1]) <= RestDeltaDps
                && Math.Abs(rawDps[2] - PrevRawDps[2]) <= RestDeltaDps;
            bool withinAbsRest = Math.Abs(rawDps[0]) <= RestAbsMaxDps
                && Math.Abs(rawDps[1]) <= RestAbsMaxDps
                && Math.Abs(rawDps[2]) <= RestAbsMaxDps;
            bool withinNearBias = BiasReady
                && Math.Abs(rawDps[0] - BiasDps[0]) <= RestNearBiasDps
                && Math.Abs(rawDps[1] - BiasDps[1]) <= RestNearBiasDps
                && Math.Abs(rawDps[2] - BiasDps[2]) <= RestNearBiasDps;

            if (isSteady && (withinAbsRest || withinNearBias))
            {
                SteadySamples++;
                if (!BiasReady)
                {
                    for (int i = 0; i < 3; i++) BiasDps[i] = 0.5 * (PrevRawDps[i] + rawDps[i]);
                    BiasReady = true;
                }
                else if (withinNearBias)
                {
                    for (int i = 0; i < 3; i++) BiasDps[i] += (rawDps[i] - BiasDps[i]) * 0.02;
                }
                else if (withinAbsRest && SteadySamples >= SteadyRelearnSamples)
                {
                    for (int i = 0; i < 3; i++) BiasDps[i] += (rawDps[i] - BiasDps[i]) * 0.35;
                }
            }
            else
            {
                SteadySamples = 0;
            }

            for (int i = 0; i < 3; i++) PrevRawDps[i] = rawDps[i];
            HasPrev = true;

            double r0 = rawDps[0] - BiasDps[0];
            double r1 = rawDps[1] - BiasDps[1];
            if (Math.Abs(r0) < DeadzoneDps) r0 = 0.0;
            if (Math.Abs(r1) < DeadzoneDps) r1 = 0.0;
            PitchDeg += r0 * step;
            YawDeg -= r1 * step;

            double mag = Math.Sqrt(ax * ax + ay * ay + az * az);
            if (mag > 2048.0)
            {
                double ratio = ax / mag;
                if (ratio < -1.0) ratio = -1.0;
                if (ratio > 1.0) ratio = 1.0;
                double roll = -Math.Asin(ratio) * (180.0 / Math.PI);
                if (!HasRoll) { RollDeg = roll; HasRoll = true; }
                else { RollDeg += (roll - RollDeg) * 0.2; }
            }
            Samples++;
        }

        public void TakeAimDelta(out double yawDeg, out double pitchDeg)
        {
            yawDeg = YawDeg;
            pitchDeg = PitchDeg;
            YawDeg = 0.0;
            PitchDeg = 0.0;
        }

        public static double LeanAmount(double rollDeg, double sensitivity = 1.0, bool invert = false)
        {
            const double deadzoneDeg = 10.0;
            const double spanDeg = 30.0;
            double sens = sensitivity < 0.25 ? 0.25 : (sensitivity > 4.0 ? 4.0 : sensitivity);
            double mag = Math.Abs(rollDeg);
            if (mag <= deadzoneDeg) return 0.0;
            double amt = (mag - deadzoneDeg) / (spanDeg / sens);
            if (amt < 0.0) amt = 0.0;
            if (amt > 1.0) amt = 1.0;
            if (rollDeg < 0.0) amt = -amt;
            return invert ? -amt : amt;
        }
    }

    public sealed class RadialWheelSelector
    {
        public readonly int SlotCount;
        public readonly double Deadzone;
        public bool IsOpen { get; private set; }
        public int SelectedSlot { get; private set; }

        public RadialWheelSelector(int slotCount = 8, double deadzone = 0.5)
        {
            SlotCount = slotCount < 2 ? 2 : slotCount;
            Deadzone = deadzone;
            SelectedSlot = -1;
        }

        public RadialWheelSelector(RadialWheelTheme theme)
            : this(theme != null ? theme.SlotCount : 8, theme != null ? theme.Deadzone : 0.5)
        {
        }

        public static int SlotForStick(double rx, double ry, int slotCount = 8, double deadzone = 0.5)
        {
            if (rx * rx + ry * ry < deadzone * deadzone) return -1;
            double turns = Math.Atan2(rx, ry) / (2.0 * Math.PI);
            if (turns < 0.0) turns += 1.0;
            return ((int)(turns * slotCount + 0.5)) % slotCount;
        }

        public int Update(bool held, double rx, double ry)
        {
            if (held)
            {
                if (!IsOpen)
                {
                    IsOpen = true;
                    SelectedSlot = -1;
                }
                int slot = SlotForStick(rx, ry, SlotCount, Deadzone);
                if (slot >= 0) SelectedSlot = slot;
                return -1;
            }
            if (IsOpen)
            {
                int pick = SelectedSlot;
                IsOpen = false;
                SelectedSlot = -1;
                return pick;
            }
            return -1;
        }
    }
}
