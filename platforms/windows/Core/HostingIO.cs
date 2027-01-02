using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Psylaunch
{
    public sealed class HostingImportResult
    {
        public bool Ok { get; set; }
        public string Mode { get; set; }
        public string World { get; set; }
        public string RoomName { get; set; }
        public string Visibility { get; set; }
        public int? Port { get; set; }
        public string SaveSlot { get; set; }
        public string RoomCode { get; set; }
        public string Password { get; set; }
        public Dictionary<string, object> Rules { get; set; }
        public List<string> SkippedFields { get; set; }
        public string Error { get; set; }

        public HostingImportResult()
        {
            Rules = new Dictionary<string, object>(StringComparer.Ordinal);
            SkippedFields = new List<string>();
        }
    }

    public static class HostingIO
    {
        public const int MaxBytes = 65536;

        private static bool IsSecretKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            string lower = key.ToLowerInvariant();
            return lower.Contains("password") || lower.Contains("passcode") || lower.Contains("secret") || lower.Contains("token");
        }

        public static int ComputePlayersOnline(IList<PsyNetLobby> lobbies)
        {
            if (lobbies == null) return 0;
            int total = 0;
            for (int i = 0; i < lobbies.Count; i++)
            {
                if (lobbies[i].Players > 0) total += lobbies[i].Players;
            }
            return total;
        }

        public static string FormatPlayersOnline(ResolvedManifest manifest, int count)
        {
            string key = count == 1 ? "ui.psynet.players_online_one" : "ui.psynet.players_online_other";
            return ManifestLoader.UiText(manifest.UiStrings, key, new KeyValuePair<string, string>("count", count.ToString(CultureInfo.InvariantCulture)));
        }

        private static void GetExportMeta(ResolvedManifest manifest, out string fmt, out int version)
        {
            fmt = "psylaunch-hosting";
            version = 1;
            var ho = manifest.HostingOptions;
            if (ho == null) return;
            object fObj;
            if (ho.TryGetValue("exportFormat", out fObj) && fObj is string && !string.IsNullOrWhiteSpace((string)fObj))
                fmt = ((string)fObj).Trim();
            object vObj;
            if (ho.TryGetValue("exportVersion", out vObj) && MiniJson.IsNumber(vObj))
            {
                int v = Convert.ToInt32(vObj, CultureInfo.InvariantCulture);
                if (v >= 1) version = v;
            }
        }

        public static Dictionary<string, object> ExportSetup(
            ResolvedManifest manifest,
            IDictionary<string, object> hostingState,
            bool includeSecrets = false,
            string roomCode = "",
            string password = "")
        {
            string fmt;
            int version;
            GetExportMeta(manifest, out fmt, out version);

            var allowedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in manifest.Hosting.Rules) allowedKeys.Add(r.Key);

            var cleanRules = new Dictionary<string, object>(StringComparer.Ordinal);
            object rawRulesObj;
            if (hostingState != null && hostingState.TryGetValue("rules", out rawRulesObj))
            {
                var rawRules = rawRulesObj as IDictionary<string, object>;
                if (rawRules != null)
                {
                    foreach (var kv in rawRules)
                    {
                        if (allowedKeys.Contains(kv.Key) && !IsSecretKey(kv.Key))
                            cleanRules[kv.Key] = kv.Value;
                    }
                }
            }

            string mode = GetStr(hostingState, "mode");
            string world = GetStr(hostingState, "world");
            string roomName = GetStr(hostingState, "roomName");
            if (roomName.Length > 64) roomName = roomName.Substring(0, 64);
            string vis = GetStr(hostingState, "visibility");
            if (string.IsNullOrEmpty(vis)) vis = "anyone";
            int port = 27777;
            object pObj;
            if (hostingState != null && hostingState.TryGetValue("port", out pObj) && MiniJson.IsNumber(pObj))
                port = Convert.ToInt32(pObj, CultureInfo.InvariantCulture);
            string saveSlot = GetStr(hostingState, "saveSlot");
            if (saveSlot.Length > 32) saveSlot = saveSlot.Substring(0, 32);

            var doc = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "format", fmt },
                { "version", version },
                { "mode", mode },
                { "world", world },
                { "roomName", roomName },
                { "visibility", vis },
                { "port", port },
                { "saveSlot", saveSlot },
                { "rules", cleanRules }
            };
            if (includeSecrets)
            {
                if (!string.IsNullOrEmpty(roomCode))
                    doc["roomCode"] = roomCode.Length > 32 ? roomCode.Substring(0, 32) : roomCode;
                if (!string.IsNullOrEmpty(password))
                    doc["password"] = password.Length > 64 ? password.Substring(0, 64) : password;
            }
            return doc;
        }

        public static byte[] ExportSetupBytes(ResolvedManifest manifest, IDictionary<string, object> hostingState, bool includeSecrets = false, string roomCode = "", string password = "")
        {
            var doc = ExportSetup(manifest, hostingState, includeSecrets, roomCode, password);
            string json = MiniJson.Write(doc, true) + "\n";
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxBytes)
                throw new InvalidOperationException("exceeds_64kb");
            return bytes;
        }

        private static bool TryGetExactInt(object obj, out long result)
        {
            result = 0;
            if (obj == null || obj is bool || !MiniJson.IsNumber(obj)) return false;
            double d = Convert.ToDouble(obj, CultureInfo.InvariantCulture);
            if (double.IsNaN(d) || double.IsInfinity(d) || Math.Floor(d) != d) return false;
            if (d < long.MinValue || d > long.MaxValue) return false;
            result = (long)d;
            return true;
        }

        public static HostingImportResult ImportSetup(ResolvedManifest manifest, byte[] rawBytes)
        {
            if (rawBytes == null || rawBytes.Length > MaxBytes)
                return new HostingImportResult { Ok = false, Error = "exceeds_64kb" };

            IDictionary<string, object> doc;
            try
            {
                doc = MiniJson.Parse(Encoding.UTF8.GetString(rawBytes)) as IDictionary<string, object>;
            }
            catch (Exception)
            {
                return new HostingImportResult { Ok = false, Error = "invalid_json" };
            }
            if (doc == null)
                return new HostingImportResult { Ok = false, Error = "invalid_json" };

            string expectedFmt;
            int expectedVer;
            GetExportMeta(manifest, out expectedFmt, out expectedVer);
            object fObj, vObj;
            long verVal;
            if (!doc.TryGetValue("format", out fObj) || !string.Equals(fObj as string, expectedFmt, StringComparison.Ordinal)
                || !doc.TryGetValue("version", out vObj) || !TryGetExactInt(vObj, out verVal)
                || verVal != expectedVer)
            {
                return new HostingImportResult { Ok = false, Error = "format_mismatch" };
            }

            var res = new HostingImportResult { Ok = true };
            var validModes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var m in manifest.Hosting.Modes) validModes.Add(m.Id);
            var validWorlds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var w in manifest.Hosting.Worlds) validWorlds.Add(w.Id);
            var rulesByKey = new Dictionary<string, HostingRuleSpec>(StringComparer.Ordinal);
            foreach (var r in manifest.Hosting.Rules) rulesByKey[r.Key] = r;

            object v;
            if (doc.TryGetValue("mode", out v))
            {
                var s = v as string;
                if (s != null && (validModes.Count == 0 || validModes.Contains(s))) res.Mode = s;
                else res.SkippedFields.Add("mode");
            }
            if (doc.TryGetValue("world", out v))
            {
                var s = v as string;
                if (s != null && (validWorlds.Count == 0 || validWorlds.Contains(s))) res.World = s;
                else res.SkippedFields.Add("world");
            }
            if (doc.TryGetValue("roomName", out v))
            {
                var s = v as string;
                if (s != null && s.Length <= 64) res.RoomName = s;
                else res.SkippedFields.Add("roomName");
            }
            if (doc.TryGetValue("visibility", out v))
            {
                var s = v as string;
                if (s == "anyone" || s == "friends" || s == "local") res.Visibility = s;
                else res.SkippedFields.Add("visibility");
            }
            if (doc.TryGetValue("port", out v))
            {
                if (MiniJson.IsNumber(v) && !(v is double))
                {
                    long p = Convert.ToInt64(v, CultureInfo.InvariantCulture);
                    if (p >= 1 && p <= 65535) res.Port = (int)p;
                    else res.SkippedFields.Add("port");
                }
                else res.SkippedFields.Add("port");
            }
            if (doc.TryGetValue("saveSlot", out v))
            {
                var s = v as string;
                if (s != null && s.Length <= 32) res.SaveSlot = s;
                else res.SkippedFields.Add("saveSlot");
            }
            if (doc.TryGetValue("roomCode", out v))
            {
                var s = v as string;
                if (s != null && s.Length <= 32) res.RoomCode = s;
                else res.SkippedFields.Add("roomCode");
            }
            if (doc.TryGetValue("password", out v))
            {
                var s = v as string;
                if (s != null && s.Length <= 64) res.Password = s;
                else res.SkippedFields.Add("password");
            }
            if (doc.TryGetValue("rules", out v))
            {
                var rawRules = v as IDictionary<string, object>;
                if (rawRules == null)
                {
                    res.SkippedFields.Add("rules");
                }
                else
                {
                    foreach (var kv in rawRules)
                    {
                        HostingRuleSpec spec;
                        if (!rulesByKey.TryGetValue(kv.Key, out spec) || IsSecretKey(kv.Key))
                        {
                            res.SkippedFields.Add("rules." + kv.Key);
                            continue;
                        }
                        if (spec.Type == "toggle")
                        {
                            if (kv.Value is bool) res.Rules[kv.Key] = kv.Value;
                            else res.SkippedFields.Add("rules." + kv.Key);
                        }
                        else if (spec.Type == "choice")
                        {
                            bool isScalar = kv.Value is string || (MiniJson.IsNumber(kv.Value) && !(kv.Value is bool));
                            bool ok = isScalar && (spec.Choices.Count == 0 || spec.Choices.Exists(c => MiniJson.ValuesEqual(c.Value, kv.Value)));
                            if (ok) res.Rules[kv.Key] = kv.Value;
                            else res.SkippedFields.Add("rules." + kv.Key);
                        }
                        else if (spec.Type == "number")
                        {
                            if (MiniJson.IsNumber(kv.Value) && !(kv.Value is bool))
                            {
                                double d = Convert.ToDouble(kv.Value, CultureInfo.InvariantCulture);
                                bool ok = !double.IsNaN(d) && !double.IsInfinity(d)
                                    && (!spec.MinValue.HasValue || d >= spec.MinValue.Value)
                                    && (!spec.MaxValue.HasValue || d <= spec.MaxValue.Value);
                                if (spec.Whole)
                                {
                                    long wholeVal;
                                    if (ok && TryGetExactInt(kv.Value, out wholeVal)) res.Rules[kv.Key] = wholeVal;
                                    else res.SkippedFields.Add("rules." + kv.Key);
                                }
                                else if (ok)
                                {
                                    res.Rules[kv.Key] = d;
                                }
                                else
                                {
                                    res.SkippedFields.Add("rules." + kv.Key);
                                }
                            }
                            else res.SkippedFields.Add("rules." + kv.Key);
                        }
                        else if (spec.Type == "text")
                        {
                            var s = kv.Value as string;
                            if (s != null && s.Length <= 128) res.Rules[kv.Key] = s;
                            else res.SkippedFields.Add("rules." + kv.Key);
                        }
                        else
                        {
                            res.SkippedFields.Add("rules." + kv.Key);
                        }
                    }
                }
            }
            return res;
        }

        private static string GetStr(IDictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is string)
                return (string)val;
            return string.Empty;
        }

        private static string CleanText(object val, int maxLen = 64)
        {
            var s = val as string;
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (ch >= 0x20 && ch != 0x7F) sb.Append(ch);
            }
            string trimmed = sb.ToString().Trim();
            return trimmed.Length > maxLen ? trimmed.Substring(0, maxLen) : trimmed;
        }

        public static List<PsyNetLobby> ParseLocalRooms(object rawRooms, int protocolVersion = 1)
        {
            var outList = new List<PsyNetLobby>();
            var list = rawRooms as IList<object>;
            if (list == null) return outList;
            int count = Math.Min(list.Count, 64);
            for (int i = 0; i < count; i++)
            {
                var item = list[i] as IDictionary<string, object>;
                if (item == null) continue;
                object val;
                string code = item.TryGetValue("code", out val) ? CleanText(val, 32) : "";
                string hostIp = item.TryGetValue("hostIp", out val) ? CleanText(val, 64) : "";
                long portVal = 0;
                if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(hostIp)
                    || !item.TryGetValue("port", out val) || !TryGetExactInt(val, out portVal)
                    || portVal < 1 || portVal > 65535)
                {
                    continue;
                }
                long pLong, mpLong, verLong, pingLong;
                int players = (item.TryGetValue("players", out val) && TryGetExactInt(val, out pLong)) ? (int)Math.Max(0, Math.Min(999, pLong)) : 0;
                int maxPlayers = (item.TryGetValue("maxPlayers", out val) && TryGetExactInt(val, out mpLong)) ? (int)Math.Max(1, Math.Min(999, mpLong)) : 4;
                object verRaw = null;
                int ver = protocolVersion;
                if (item.TryGetValue("version", out verRaw) && TryGetExactInt(verRaw, out verLong) && verLong >= 1 && verLong <= int.MaxValue)
                    ver = (int)verLong;
                else if (item.TryGetValue("protocolVersion", out verRaw) && TryGetExactInt(verRaw, out verLong) && verLong >= 1 && verLong <= int.MaxValue)
                    ver = (int)verLong;
                int ping = (item.TryGetValue("pingMs", out val) && TryGetExactInt(val, out pingLong) && pingLong >= 0 && pingLong <= int.MaxValue) ? (int)pingLong : 0;
                bool hasPw = item.TryGetValue("hasPassword", out val) && (val is bool) && (bool)val;
                string serverName = item.TryGetValue("serverName", out val) ? CleanText(val, 64) : "";
                outList.Add(new PsyNetLobby
                {
                    Code = code,
                    HostIp = hostIp,
                    Port = (int)portVal,
                    Players = players,
                    MaxPlayers = maxPlayers,
                    Mode = item.TryGetValue("mode", out val) ? CleanText(val, 32) : "",
                    Level = item.TryGetValue("level", out val) ? CleanText(val, 64) : "",
                    HostName = item.TryGetValue("hostName", out val) ? CleanText(val, 64) : "",
                    HasPassword = hasPw,
                    ServerName = string.IsNullOrEmpty(serverName) ? "LAN" : serverName,
                    Version = ver,
                    PingMs = ping,
                    IsCompatible = (ver == protocolVersion),
                    IsLan = true,
                });
            }
            return outList;
        }

        public static List<PsyNetLobby> MergeLobbies(IList<PsyNetLobby> relay, IList<PsyNetLobby> local)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var merged = new List<PsyNetLobby>();
            if (relay != null)
            {
                foreach (var l in relay)
                {
                    string key = l.Code + "|" + l.HostIp + "|" + l.Port.ToString(CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                    {
                        merged.Add(l);
                        if (merged.Count >= 64) return merged;
                    }
                }
            }
            if (local != null)
            {
                foreach (var l in local)
                {
                    string key = l.Code + "|" + l.HostIp + "|" + l.Port.ToString(CultureInfo.InvariantCulture);
                    if (seen.Add(key))
                    {
                        merged.Add(l);
                        if (merged.Count >= 64) return merged;
                    }
                }
            }
            return merged;
        }

        public static List<PsyNetLobby> FilterBrowserLobbies(IList<PsyNetLobby> lobbies, string mode = "all")
        {
            var outList = new List<PsyNetLobby>();
            if (lobbies == null) return outList;
            string norm = (mode ?? "all").Trim().ToLowerInvariant();
            foreach (var l in lobbies)
            {
                if (l == null) continue;
                if (norm == "online" && l.IsLan) continue;
                if (norm == "local" && !l.IsLan) continue;
                outList.Add(l);
            }
            return outList;
        }

        public static List<PsyNetLobby> SampleBrowserLobbies(int protocolVersion = 1)
        {
            return new List<PsyNetLobby>
            {
                new PsyNetLobby
                {
                    Code = "DEMO1", HostIp = "198.51.100.10", Port = 27777,
                    Players = 2, MaxPlayers = 4, Mode = "coop", Level = "harbor",
                    HostName = "Sample Host", HasPassword = false, ServerName = "Demo Relay",
                    Version = protocolVersion, PingMs = 28, IsCompatible = true, IsLan = false,
                },
                new PsyNetLobby
                {
                    Code = "DEMO2", HostIp = "198.51.100.11", Port = 27778,
                    Players = 4, MaxPlayers = 4, Mode = "versus", Level = "citadel",
                    HostName = "Locked Room", HasPassword = true, ServerName = "LAN",
                    Version = protocolVersion, PingMs = 2, IsCompatible = true, IsLan = true,
                },
            };
        }
    }
}
