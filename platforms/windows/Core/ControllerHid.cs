// MIT License - Copyright (c) 2026 Psylaunch contributors
// Clean-room Sony (DualShock 4 / DualSense) and Nintendo Switch (Pro / Joy-Con) HID matchers and report parsers.
// Compiles as C# 7.3 with System.dll and System.Core.dll only.
using System;
using System.Collections.Generic;

namespace Psylaunch
{
    public sealed class HidPadReport
    {
        public string Style = "none";
        public HashSet<string> NavButtons = new HashSet<string>(StringComparer.Ordinal);
        public List<string> CanonicalButtons = new List<string>();
        public float LX;
        public float LY;
    }

    public static class ControllerHid
    {
        public const ushort VendorSony = 0x054C;
        public const ushort VendorNintendo = 0x057E;

        public static bool IsBluetoothPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string low = path.ToLowerInvariant();
            return low.Contains("vid&0002054c")
                || low.Contains("vid&0002057e")
                || low.Contains("bth")
                || low.Contains("{00001124-0000-1000-8000-00805f9b34fb}");
        }

        public static bool IsSonyDevicePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string low = path.ToLowerInvariant();
            if (!low.Contains("054c")) return false;
            return low.Contains("05c4") || low.Contains("09cc") || low.Contains("0ba0")
                || low.Contains("0ce6") || low.Contains("0df2");
        }

        public static bool IsKnownSonyPid(ushort pid, out bool isDualSense)
        {
            isDualSense = (pid == 0x0CE6 || pid == 0x0DF2);
            return isDualSense || pid == 0x05C4 || pid == 0x09CC || pid == 0x0BA0;
        }

        public static bool IsDualSensePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string low = path.ToLowerInvariant();
            return low.Contains("0ce6") || low.Contains("0df2");
        }

        public static string SonyDeviceName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "PlayStation Controller";
            string low = path.ToLowerInvariant();
            string conn = IsBluetoothPath(low) ? " (Bluetooth)" : " (USB)";
            if (low.Contains("0df2")) return "DualSense Edge" + conn;
            if (low.Contains("0ce6")) return "DualSense" + conn;
            if (low.Contains("09cc")) return "DualShock 4 v2" + conn;
            if (low.Contains("05c4")) return "DualShock 4 v1" + conn;
            if (low.Contains("0ba0")) return "DualShock 4 (Wireless Adapter)";
            return "PlayStation Controller" + conn;
        }

        public static bool IsNintendoDevicePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string low = path.ToLowerInvariant();
            if (!low.Contains("057e")) return false;
            return low.Contains("2009") || low.Contains("2006") || low.Contains("2007")
                || low.Contains("200e") || low.Contains("2017") || low.Contains("2019");
        }

        public static bool IsKnownNintendoPid(ushort pid)
        {
            return pid == 0x2009 || pid == 0x2006 || pid == 0x2007
                || pid == 0x200E || pid == 0x2017 || pid == 0x2019;
        }

        public static bool IsGamepadUsage(ushort usagePage, ushort usage)
        {
            return usagePage == 0x01 && (usage == 0x04 || usage == 0x05);
        }

        public static string NintendoDeviceName(string path)
        {
            if (string.IsNullOrEmpty(path)) return "Nintendo Controller";
            string low = path.ToLowerInvariant();
            string conn = IsBluetoothPath(low) ? " (Bluetooth)" : " (USB)";
            if (low.Contains("2009")) return "Nintendo Switch Pro Controller" + conn;
            if (low.Contains("200e")) return "Nintendo Joy-Con Charging Grip" + conn;
            if (low.Contains("2006")) return "Nintendo Joy-Con (L)" + conn;
            if (low.Contains("2007")) return "Nintendo Joy-Con (R)" + conn;
            if (low.Contains("2017")) return "Nintendo SNES Controller" + conn;
            if (low.Contains("2019")) return "Nintendo N64 Controller" + conn;
            return "Nintendo Controller" + conn;
        }

        public static bool ParseSonyReport(byte[] buf, int len, bool isDualSense, bool isBluetooth, out HidPadReport report)
        {
            report = null;
            if (buf == null || len < 10) return false;
            int off;
            byte dpadByte;
            byte btnByte;
            float lx;
            float ly;

            if (isDualSense)
            {
                if (buf[0] == 0x01 && len >= 10)
                {
                    off = 1;
                    lx = (buf[off + 0] - 128) / 128f;
                    ly = (buf[off + 1] - 128) / 128f;
                    if (isBluetooth || len == 10)
                    {
                        dpadByte = buf[off + 4];
                        btnByte = buf[off + 5];
                    }
                    else if (len >= 11)
                    {
                        dpadByte = buf[off + 7];
                        btnByte = buf[off + 8];
                    }
                    else
                    {
                        return false;
                    }
                }
                else if (buf[0] == 0x31 && len >= 12)
                {
                    off = 2;
                    lx = (buf[off + 0] - 128) / 128f;
                    ly = (buf[off + 1] - 128) / 128f;
                    dpadByte = buf[off + 7];
                    btnByte = buf[off + 8];
                }
                else
                {
                    return false;
                }
            }
            else
            {
                if (buf[0] == 0x01 && len >= 10) off = 1;
                else if (buf[0] == 0x11 && len >= 12) off = 3;
                else return false;
                lx = (buf[off + 0] - 128) / 128f;
                ly = (buf[off + 1] - 128) / 128f;
                dpadByte = buf[off + 4];
                btnByte = buf[off + 5];
            }

            report = new HidPadReport { Style = "playstation", LX = ClampUnit(lx), LY = ClampUnit(ly) };
            DecodeSonyHatAndButtons(dpadByte, btnByte, report);
            return true;
        }

        static void DecodeSonyHatAndButtons(byte b0, byte b1, HidPadReport r)
        {
            int hat = b0 & 0x0F;
            if (hat == 0 || hat == 1 || hat == 7) { r.NavButtons.Add("up"); r.CanonicalButtons.Add("GamepadDpadUp"); }
            if (hat == 3 || hat == 4 || hat == 5) { r.NavButtons.Add("down"); r.CanonicalButtons.Add("GamepadDpadDown"); }
            if (hat == 5 || hat == 6 || hat == 7) { r.NavButtons.Add("left"); r.CanonicalButtons.Add("GamepadDpadLeft"); }
            if (hat == 1 || hat == 2 || hat == 3) { r.NavButtons.Add("right"); r.CanonicalButtons.Add("GamepadDpadRight"); }
            if ((b0 & 0x10) != 0) r.CanonicalButtons.Add("GamepadWest");       // Square
            if ((b0 & 0x20) != 0) { r.NavButtons.Add("a"); r.CanonicalButtons.Add("GamepadSouth"); } // Cross
            if ((b0 & 0x40) != 0) { r.NavButtons.Add("b"); r.CanonicalButtons.Add("GamepadEast"); }  // Circle
            if ((b0 & 0x80) != 0) r.CanonicalButtons.Add("GamepadNorth");      // Triangle
            if ((b1 & 0x01) != 0) { r.NavButtons.Add("lb"); r.CanonicalButtons.Add("GamepadL1"); }
            if ((b1 & 0x02) != 0) { r.NavButtons.Add("rb"); r.CanonicalButtons.Add("GamepadR1"); }
            if ((b1 & 0x04) != 0) r.CanonicalButtons.Add("GamepadL2");
            if ((b1 & 0x08) != 0) r.CanonicalButtons.Add("GamepadR2");
            if ((b1 & 0x10) != 0) { r.NavButtons.Add("select"); r.CanonicalButtons.Add("GamepadSelect"); } // Share / Create
            if ((b1 & 0x20) != 0) { r.NavButtons.Add("start"); r.CanonicalButtons.Add("GamepadStart"); } // Options
            if ((b1 & 0x40) != 0) r.CanonicalButtons.Add("GamepadL3");
            if ((b1 & 0x80) != 0) r.CanonicalButtons.Add("GamepadR3");
        }

        public static bool ParseNintendoReport(byte[] buf, int len, out HidPadReport report)
        {
            report = null;
            if (buf == null || len < 1) return false;

            // Simple Bluetooth HID report 0x3F (12 bytes typical):
            // [0]=0x3F, [1]=btnLo (B/A/Y/X/L/R/ZL/ZR), [2]=btnHi (Minus/Plus/LS/RS/Home/Capture),
            // [3]=hat (0..7 clockwise from N, 8 neutral), [4..5]=LX u16 LE, [6..7]=LY u16 LE
            if (buf[0] == 0x3F && len >= 8)
            {
                byte b1 = buf[1];
                byte b2 = buf[2];
                byte hat = buf[3];
                int rawLx = buf[4] | (buf[5] << 8);
                int rawLy = buf[6] | (buf[7] << 8);
                var r = new HidPadReport
                {
                    Style = "nintendo",
                    LX = ClampUnit((rawLx - 32768) / 32768f),
                    LY = ClampUnit((rawLy - 32768) / 32768f),
                };
                if ((b1 & 0x01) != 0) { r.NavButtons.Add("a"); r.CanonicalButtons.Add("GamepadSouth"); } // Switch B (bottom)
                if ((b1 & 0x02) != 0) { r.NavButtons.Add("b"); r.CanonicalButtons.Add("GamepadEast"); }  // Switch A (right)
                if ((b1 & 0x04) != 0) r.CanonicalButtons.Add("GamepadWest");                             // Switch Y (left)
                if ((b1 & 0x08) != 0) r.CanonicalButtons.Add("GamepadNorth");                            // Switch X (top)
                if ((b1 & 0x10) != 0) { r.NavButtons.Add("lb"); r.CanonicalButtons.Add("GamepadL1"); }   // L
                if ((b1 & 0x20) != 0) { r.NavButtons.Add("rb"); r.CanonicalButtons.Add("GamepadR1"); }   // R
                if ((b1 & 0x40) != 0) r.CanonicalButtons.Add("GamepadL2");                               // ZL
                if ((b1 & 0x80) != 0) r.CanonicalButtons.Add("GamepadR2");                               // ZR
                if ((b2 & 0x01) != 0) { r.NavButtons.Add("select"); r.CanonicalButtons.Add("GamepadSelect"); } // Minus
                if ((b2 & 0x02) != 0) { r.NavButtons.Add("start"); r.CanonicalButtons.Add("GamepadStart"); } // Plus
                if ((b2 & 0x04) != 0) r.CanonicalButtons.Add("GamepadL3");                               // LS
                if ((b2 & 0x08) != 0) r.CanonicalButtons.Add("GamepadR3");                               // RS
                if (hat == 0 || hat == 1 || hat == 7) { r.NavButtons.Add("up"); r.CanonicalButtons.Add("GamepadDpadUp"); }
                if (hat == 3 || hat == 4 || hat == 5) { r.NavButtons.Add("down"); r.CanonicalButtons.Add("GamepadDpadDown"); }
                if (hat == 5 || hat == 6 || hat == 7) { r.NavButtons.Add("left"); r.CanonicalButtons.Add("GamepadDpadLeft"); }
                if (hat == 1 || hat == 2 || hat == 3) { r.NavButtons.Add("right"); r.CanonicalButtons.Add("GamepadDpadRight"); }
                report = r;
                return true;
            }

            // Full USB/Bluetooth standard input report 0x30 (plus 0x21 subcommand reply and 0x31 NFC/IR mode):
            // [3]=right (Y,X,B,A,SR,SL,R,ZR), [4]=shared (Minus,Plus,RStick,LStick,Home,Capture),
            // [5]=left (Down,Up,Right,Left,SR,SL,L,ZL), [6..8]=12-bit packed left stick (Y inverted relative to screen down)
            if ((buf[0] == 0x30 || buf[0] == 0x21 || buf[0] == 0x31) && len >= 9)
            {
                byte br = buf[3];
                byte bs = buf[4];
                byte bl = buf[5];
                int rawLx = buf[6] | ((buf[7] & 0x0F) << 8);
                int rawLy = (buf[7] >> 4) | (buf[8] << 4);
                var r = new HidPadReport
                {
                    Style = "nintendo",
                    LX = ClampUnit((rawLx - 2048) / 1400f),
                    LY = ClampUnit(-(rawLy - 2048) / 1400f),
                };
                if ((br & 0x01) != 0) r.CanonicalButtons.Add("GamepadWest");                             // Y (left)
                if ((br & 0x02) != 0) r.CanonicalButtons.Add("GamepadNorth");                            // X (top)
                if ((br & 0x04) != 0) { r.NavButtons.Add("a"); r.CanonicalButtons.Add("GamepadSouth"); } // B (bottom)
                if ((br & 0x08) != 0) { r.NavButtons.Add("b"); r.CanonicalButtons.Add("GamepadEast"); }  // A (right)
                if ((br & 0x40) != 0) { r.NavButtons.Add("rb"); r.CanonicalButtons.Add("GamepadR1"); }   // R
                if ((br & 0x80) != 0) r.CanonicalButtons.Add("GamepadR2");                               // ZR
                if ((bs & 0x01) != 0) { r.NavButtons.Add("select"); r.CanonicalButtons.Add("GamepadSelect"); } // Minus
                if ((bs & 0x02) != 0) { r.NavButtons.Add("start"); r.CanonicalButtons.Add("GamepadStart"); } // Plus
                if ((bs & 0x04) != 0) r.CanonicalButtons.Add("GamepadR3");                               // RS
                if ((bs & 0x08) != 0) r.CanonicalButtons.Add("GamepadL3");                               // LS
                if ((bl & 0x01) != 0) { r.NavButtons.Add("down"); r.CanonicalButtons.Add("GamepadDpadDown"); }
                if ((bl & 0x02) != 0) { r.NavButtons.Add("up"); r.CanonicalButtons.Add("GamepadDpadUp"); }
                if ((bl & 0x04) != 0) { r.NavButtons.Add("right"); r.CanonicalButtons.Add("GamepadDpadRight"); }
                if ((bl & 0x08) != 0) { r.NavButtons.Add("left"); r.CanonicalButtons.Add("GamepadDpadLeft"); }
                if ((bl & 0x40) != 0) { r.NavButtons.Add("lb"); r.CanonicalButtons.Add("GamepadL1"); }   // L
                if ((bl & 0x80) != 0) r.CanonicalButtons.Add("GamepadL2");                               // ZL
                report = r;
                return true;
            }

            return false;
        }

        static int ReadInt16LE(byte[] buf, int off)
        {
            return (short)(ushort)(buf[off] | (buf[off + 1] << 8));
        }

        /// <summary>Consumer-callable HID IMU parser for DualShock 4/DualSense reports; not wired into the pre-launch UI navigation loop.</summary>
        public static bool TryParseSonyImu(byte[] buf, int len, bool isDualSense, bool isBluetooth, out int[] gyro, out int[] accel)
        {
            gyro = null;
            accel = null;
            if (buf == null || len < 1) return false;
            int gOff;
            int aOff;
            if (isDualSense)
            {
                int hdr;
                if (buf[0] == 0x01 && !isBluetooth && len >= 11) hdr = 1;
                else if (buf[0] == 0x31) hdr = 2;
                else return false;
                if (len < hdr + 27) return false;
                gOff = hdr + 15;
                aOff = hdr + 21;
            }
            else
            {
                int hdr;
                if (buf[0] == 0x01 && !isBluetooth) hdr = 1;
                else if (buf[0] == 0x11) hdr = 3;
                else return false;
                if (len < hdr + 24) return false;
                gOff = hdr + 12;
                aOff = hdr + 18;
            }
            gyro = new[] { ReadInt16LE(buf, gOff), ReadInt16LE(buf, gOff + 2), ReadInt16LE(buf, gOff + 4) };
            accel = new[] { ReadInt16LE(buf, aOff), ReadInt16LE(buf, aOff + 2), ReadInt16LE(buf, aOff + 4) };
            return true;
        }

        /// <summary>Consumer-callable HID IMU parser for Switch Pro 0x30 reports; not wired into the pre-launch UI navigation loop.</summary>
        public static bool TryParseNintendoImu(byte[] buf, int len, out int[] gyro, out int[] accel)
        {
            gyro = null;
            accel = null;
            if (buf == null || len < 25 || buf[0] != 0x30) return false;
            accel = new[] { ReadInt16LE(buf, 13), ReadInt16LE(buf, 15), ReadInt16LE(buf, 17) };
            gyro = new[] { ReadInt16LE(buf, 19), ReadInt16LE(buf, 21), ReadInt16LE(buf, 23) };
            return true;
        }

        static float ClampUnit(float v)
        {
            if (v < -1f) return -1f;
            if (v > 1f) return 1f;
            return v;
        }
    }
}
