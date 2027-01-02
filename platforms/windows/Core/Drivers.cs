// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public static class CanonicalFormat
    {
        public static string FormatNumber(double value)
        {
            double num = value == 0.0 ? 0.0 : value;
            if (!double.IsNaN(num) && !double.IsInfinity(num) && Math.Truncate(num) == num && Math.Abs(num) < 1e15)
                return Convert.ToInt64(num, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            return num.ToString("g15", CultureInfo.InvariantCulture);
        }

        public static string MapKey(object value)
        {
            if (value == null) return "null";
            if (value is bool) return (bool)value ? "true" : "false";
            if (value is string) return (string)value;
            if (MiniJson.IsNumber(value)) return FormatNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            return null;
        }

        public static void SplitIniValueAndComment(string afterEq, out string value, out string commentSuffix)
        {
            bool inQuotes = false;
            for (int i = 0; i < afterEq.Length; i++)
            {
                char ch = afterEq[i];
                if (ch == '"' && (i == 0 || afterEq[i - 1] != '\\'))
                {
                    inQuotes = !inQuotes;
                }
                else if (!inQuotes && i > 0 && (ch == ';' || ch == '#') && (afterEq[i - 1] == ' ' || afterEq[i - 1] == '\t'))
                {
                    int ws = i - 1;
                    while (ws > 0 && (afterEq[ws - 1] == ' ' || afterEq[ws - 1] == '\t')) ws--;
                    value = afterEq.Substring(0, ws).Trim();
                    commentSuffix = afterEq.Substring(ws);
                    return;
                }
            }
            value = afterEq.Trim();
            commentSuffix = "";
        }
    }

    public static class AtomicFiles
    {
        public static void WriteText(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string tmp = Path.Combine(dir ?? ".", "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Replace(tmp, path, null);
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    public sealed class JsonStoreDriver
    {
        public string FilePath { get; private set; }
        public long TargetVersion { get; private set; }
        public List<IDictionary<string, object>> Migrations { get; private set; }
        public bool RecoverCorrupt { get; private set; }
        public bool RecoveredFromCorruption { get; private set; }
        public string CorruptBackupPath { get; private set; }
        public Dictionary<string, object> Data { get; private set; }
        readonly Dictionary<string, object> _ephemeral = new Dictionary<string, object>(StringComparer.Ordinal);

        public JsonStoreDriver(string path, long targetVersion, IList<object> migrations, bool recoverCorrupt = false)
        {
            FilePath = path;
            TargetVersion = targetVersion < 1 ? 1 : targetVersion;
            RecoverCorrupt = recoverCorrupt;
            Migrations = new List<IDictionary<string, object>>();
            if (migrations != null)
            {
                foreach (var m in migrations)
                {
                    var d = m as IDictionary<string, object>;
                    if (d != null) Migrations.Add(d);
                }
            }
            Data = new Dictionary<string, object>(StringComparer.Ordinal);
            Load();
        }

        static long ParseSchemaVersion(IDictionary<string, object> input)
        {
            object verObj;
            if (!input.TryGetValue("schemaVersion", out verObj)) return 1;
            if (verObj is long || verObj is int || verObj is short || verObj is byte)
            {
                long v = Convert.ToInt64(verObj, CultureInfo.InvariantCulture);
                if (v >= 1) return v;
            }
            throw new ManifestException("Settings store schemaVersion must be an integer >= 1");
        }

        public static Dictionary<string, object> ApplyMigrations(
            IDictionary<string, object> input,
            long targetVersion,
            IList<IDictionary<string, object>> migrations)
        {
            var output = (Dictionary<string, object>)MiniJson.DeepClone(new Dictionary<string, object>(input, StringComparer.Ordinal));
            long cur = ParseSchemaVersion(output);
            if (cur > targetVersion)
                throw new ManifestException("Settings store schemaVersion " + cur + " is newer than supported version " + targetVersion);

            var bySrc = new Dictionary<long, IDictionary<string, object>>();
            if (migrations != null)
            {
                foreach (var m in migrations)
                {
                    object srcObj;
                    if (m.TryGetValue("fromVersion", out srcObj) && (srcObj is long || srcObj is int || srcObj is short || srcObj is byte))
                        bySrc[Convert.ToInt64(srcObj, CultureInfo.InvariantCulture)] = m;
                }
            }

            var seen = new HashSet<long>();
            while (cur < targetVersion && bySrc.ContainsKey(cur) && seen.Add(cur))
            {
                var mig = bySrc[cur];
                object opsObj;
                if (mig.TryGetValue("operations", out opsObj) && opsObj is IList<object>)
                {
                    foreach (var opObj in (IList<object>)opsObj)
                    {
                        var op = opObj as IDictionary<string, object>;
                        if (op == null) continue;
                        object kindObj;
                        string kind = op.TryGetValue("op", out kindObj) ? kindObj as string : null;
                        if (kind == "renameKey")
                        {
                            string srcK = op["from"] as string;
                            string dstK = op["to"] as string;
                            object existing;
                            if (srcK != null && dstK != null && output.TryGetValue(srcK, out existing))
                            {
                                output.Remove(srcK);
                                output[dstK] = existing;
                            }
                        }
                        else if (kind == "setDefault")
                        {
                            string k = op["key"] as string;
                            if (k != null && !output.ContainsKey(k))
                                output[k] = MiniJson.DeepClone(op["value"]);
                        }
                        else if (kind == "deleteKey")
                        {
                            string k = op["key"] as string;
                            if (k != null) output.Remove(k);
                        }
                        else if (kind == "mapValues")
                        {
                            string k = op["key"] as string;
                            var mapping = op["mapping"] as IDictionary<string, object>;
                            object curVal;
                            if (k != null && mapping != null && output.TryGetValue(k, out curVal))
                            {
                                string lookup = CanonicalFormat.MapKey(curVal);
                                object mapped;
                                if (lookup != null && mapping.TryGetValue(lookup, out mapped))
                                    output[k] = MiniJson.DeepClone(mapped);
                            }
                        }
                    }
                }
                object toObj;
                cur = mig.TryGetValue("toVersion", out toObj) && MiniJson.IsNumber(toObj)
                    ? Convert.ToInt64(toObj, CultureInfo.InvariantCulture)
                    : targetVersion;
            }
            if (cur != targetVersion)
                throw new ManifestException("Incomplete migration from schemaVersion " + cur + " to " + targetVersion);
            output["schemaVersion"] = targetVersion;
            return output;
        }

        public void Load()
        {
            if (!File.Exists(FilePath))
            {
                Data = new Dictionary<string, object>(StringComparer.Ordinal);
                Data["schemaVersion"] = TargetVersion;
                return;
            }
            string text;
            try
            {
                text = File.ReadAllText(FilePath, new UTF8Encoding(false, true));
            }
            catch (DecoderFallbackException ex)
            {
                if (RecoverCorrupt)
                {
                    BackupAndRecover();
                    return;
                }
                throw new ManifestException(FilePath + ": failed to load settings store (" + ex.Message + ")");
            }
            IDictionary<string, object> raw;
            try
            {
                raw = MiniJson.Parse(text) as IDictionary<string, object>;
            }
            catch (FormatException ex)
            {
                if (RecoverCorrupt)
                {
                    BackupAndRecover();
                    return;
                }
                throw new ManifestException(FilePath + ": failed to load settings store (" + ex.Message + ")");
            }
            if (raw == null)
            {
                if (RecoverCorrupt)
                {
                    BackupAndRecover();
                    return;
                }
                throw new ManifestException(FilePath + ": settings store root must be a JSON object");
            }
            long origVersion;
            try
            {
                origVersion = ParseSchemaVersion(raw);
            }
            catch (ManifestException)
            {
                if (RecoverCorrupt)
                {
                    BackupAndRecover();
                    return;
                }
                throw;
            }
            Data = ApplyMigrations(raw, TargetVersion, Migrations);
            if (origVersion < TargetVersion)
                Save();
        }

        void BackupAndRecover()
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string dir = Path.GetDirectoryName(FilePath) ?? ".";
            string baseName = Path.GetFileName(FilePath);
            string backup = Path.Combine(dir, baseName + ".corrupt-" + stamp + ".bak");
            int idx = 1;
            while (File.Exists(backup))
            {
                backup = Path.Combine(dir, baseName + ".corrupt-" + stamp + "-" + idx.ToString(CultureInfo.InvariantCulture) + ".bak");
                idx++;
            }
            try { File.Move(FilePath, backup); }
            catch { File.Copy(FilePath, backup, true); }
            Data = new Dictionary<string, object>(StringComparer.Ordinal);
            Data["schemaVersion"] = TargetVersion;
            RecoveredFromCorruption = true;
            CorruptBackupPath = backup;
            Save();
        }

        public object Get(string key, object fallback)
        {
            object v;
            if (_ephemeral.TryGetValue(key, out v)) return MiniJson.DeepClone(v);
            if (Data.TryGetValue(key, out v)) return MiniJson.DeepClone(v);
            return MiniJson.DeepClone(fallback);
        }

        public void Set(string key, object value, bool ephemeral)
        {
            if (ephemeral)
            {
                _ephemeral[key] = MiniJson.DeepClone(value);
                Data.Remove(key);
            }
            else
            {
                _ephemeral.Remove(key);
                Data[key] = MiniJson.DeepClone(value);
            }
        }

        public void Save()
        {
            var payload = new Dictionary<string, object>(StringComparer.Ordinal);
            payload["schemaVersion"] = TargetVersion;
            foreach (var kv in Data)
            {
                if (kv.Key == "schemaVersion") continue;
                payload[kv.Key] = kv.Value;
            }
            AtomicFiles.WriteText(FilePath, MiniJson.Write(payload, true));
        }
    }

    public sealed class IniDriver
    {
        public string FilePath { get; private set; }
        readonly List<string> _lines = new List<string>();
        string _newline = "\n";
        bool _trailingNewline = true;
        DateTime? _lastWriteUtc;

        public IniDriver(string path)
        {
            FilePath = path;
            Load();
        }

        public void Load()
        {
            _lines.Clear();
            if (!File.Exists(FilePath))
            {
                _newline = "\n";
                _trailingNewline = true;
                _lastWriteUtc = null;
                return;
            }
            _lastWriteUtc = File.GetLastWriteTimeUtc(FilePath);
            string raw = File.ReadAllText(FilePath, Encoding.UTF8);
            if (raw.Length > 0 && raw[0] == '\uFEFF') raw = raw.Substring(1);
            _newline = raw.Contains("\r\n") ? "\r\n" : "\n";
            string normalized = raw.Replace("\r\n", "\n");
            _trailingNewline = normalized.EndsWith("\n", StringComparison.Ordinal);
            if (_trailingNewline) normalized = normalized.Substring(0, normalized.Length - 1);
            if (normalized.Length > 0 || raw.Length > 0)
                _lines.AddRange(normalized.Split('\n'));
        }

        public bool ReloadIfModified()
        {
            if (!File.Exists(FilePath))
            {
                if (_lastWriteUtc.HasValue) { Load(); return true; }
                return false;
            }
            DateTime current = File.GetLastWriteTimeUtc(FilePath);
            if (!_lastWriteUtc.HasValue || _lastWriteUtc.Value != current)
            {
                Load();
                return true;
            }
            return false;
        }

        int FindLine(string section, string key, out int sectionEnd, out bool sectionFound)
        {
            bool inSection = string.IsNullOrEmpty(section);
            sectionFound = inSection;
            sectionEnd = _lines.Count;
            for (int i = 0; i < _lines.Count; i++)
            {
                string trimmed = _lines[i].Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) && trimmed.EndsWith("]", StringComparison.Ordinal))
                {
                    if (inSection)
                    {
                        sectionEnd = i;
                        return -1;
                    }
                    string name = trimmed.Substring(1, trimmed.Length - 2).Trim();
                    inSection = string.Equals(name, section, StringComparison.OrdinalIgnoreCase);
                    if (inSection) sectionFound = true;
                    continue;
                }
                if (!inSection || trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#') continue;
                int eq = _lines[i].IndexOf('=');
                if (eq <= 0) continue;
                string k = _lines[i].Substring(0, eq).Trim();
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        public string GetRaw(string section, string key, string fallback = null)
        {
            int end;
            bool found;
            int idx = FindLine(section, key, out end, out found);
            if (idx < 0) return fallback;
            int eq = _lines[idx].IndexOf('=');
            if (eq < 0) return fallback;
            string value, comment;
            CanonicalFormat.SplitIniValueAndComment(_lines[idx].Substring(eq + 1), out value, out comment);
            return value;
        }

        public void SetRaw(string section, string key, string value)
        {
            int end;
            bool found;
            int idx = FindLine(section, key, out end, out found);
            string entry = key + "=" + (value ?? "");
            if (idx >= 0)
            {
                int eq = _lines[idx].IndexOf('=');
                string comment = "";
                if (eq >= 0)
                {
                    string unusedVal;
                    CanonicalFormat.SplitIniValueAndComment(_lines[idx].Substring(eq + 1), out unusedVal, out comment);
                }
                _lines[idx] = entry + comment;
                return;
            }
            if (!found && !string.IsNullOrEmpty(section))
            {
                if (_lines.Count > 0 && _lines[_lines.Count - 1].Trim().Length > 0)
                    _lines.Add("");
                _lines.Add("[" + section + "]");
                _lines.Add(entry);
                return;
            }
            int insertAt = end;
            while (insertAt > 0 && string.IsNullOrWhiteSpace(_lines[insertAt - 1])) insertAt--;
            _lines.Insert(insertAt, entry);
        }

        public static string FormatValue(object value, string fmt, double scale, bool invert = false)
        {
            if (fmt == "bool_01")
            {
                bool b = value is bool && (bool)value;
                if (invert) b = !b;
                return b ? "1" : "0";
            }
            if (fmt == "bool_true_false")
            {
                bool b = value is bool && (bool)value;
                if (invert) b = !b;
                return b ? "true" : "false";
            }
            if (fmt == "int")
            {
                double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return ((long)Math.Truncate(d)).ToString(CultureInfo.InvariantCulture);
            }
            if (fmt == "float") return CanonicalFormat.FormatNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            if (fmt == "scaled_int")
            {
                double scaled = Convert.ToDouble(value, CultureInfo.InvariantCulture) * scale;
                return Convert.ToInt64(Math.Round(scaled)).ToString(CultureInfo.InvariantCulture);
            }
            if (fmt == "scaled_float")
            {
                double scaled = Convert.ToDouble(value, CultureInfo.InvariantCulture) * scale;
                return CanonicalFormat.FormatNumber(scaled);
            }
            return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public object GetTyped(string section, string key, string fmt, double scale, object fallback, bool invert = false)
        {
            string raw = GetRaw(section, key, null);
            if (raw == null) return fallback;
            if (fmt == "bool_01" || fmt == "bool_true_false")
            {
                string low = raw.ToLowerInvariant();
                if (low == "1" || low == "true" || low == "yes") return invert ? false : true;
                if (low == "0" || low == "false" || low == "no") return invert ? true : false;
                return fallback;
            }
            if (fmt == "int")
            {
                double d;
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return (long)d;
                return fallback;
            }
            if (fmt == "float")
            {
                double d;
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
                return fallback;
            }
            if (fmt == "scaled_int" || fmt == "scaled_float")
            {
                double d;
                if (scale != 0.0 && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    return d / scale;
                return fallback;
            }
            return raw;
        }

        public void SetTyped(string section, string key, object value, string fmt, double scale, bool invert = false)
        {
            SetRaw(section, key, FormatValue(value, fmt, scale, invert));
        }

        public string Render()
        {
            string text = string.Join(_newline, _lines.ToArray());
            if (_trailingNewline && (_lines.Count > 0 || text.Length > 0))
                text += _newline;
            return text;
        }

        public void Save()
        {
            AtomicFiles.WriteText(FilePath, Render());
            if (File.Exists(FilePath)) _lastWriteUtc = File.GetLastWriteTimeUtc(FilePath);
        }
    }

    public sealed class LauncherState
    {
        public const int MaxKnownInstalls = 16;
        public string FilePath { get; private set; }
        public string GameDir { get; private set; }
        public string Appearance { get; private set; }
        public string Language { get; private set; }
        public string UpdateChannel { get; private set; }
        public bool CheckUpdatesOnStart { get; private set; }
        public string LastUpdateCheckUtc { get; private set; }
        public string DismissedUpdateTag { get; private set; }
        public string UpdateEtag { get; private set; }
        public string UpdateRateLimitResetUtc { get; private set; }
        public List<Dictionary<string, string>> KnownInstalls { get; private set; }
        public string PreferredRuntime { get; private set; }
        public bool LegacyConfigImported { get; private set; }

        public static string DefaultUpdateChannel(string productVersion)
        {
            string low = (productVersion ?? "").ToLowerInvariant();
            if (low.Contains("-alpha") || low.Contains("-beta") || low.Contains("-rc"))
                return "prerelease";
            return "stable";
        }

        public LauncherState(string dataDir, string defaultUpdateChannel = "stable")
        {
            FilePath = Path.Combine(Path.GetFullPath(dataDir), "launcher-state.json");
            GameDir = "";
            Appearance = "system";
            Language = "auto";
            UpdateChannel = (defaultUpdateChannel == "prerelease") ? "prerelease" : "stable";
            CheckUpdatesOnStart = true;
            LastUpdateCheckUtc = "";
            DismissedUpdateTag = "";
            UpdateEtag = "";
            UpdateRateLimitResetUtc = "";
            KnownInstalls = new List<Dictionary<string, string>>();
            PreferredRuntime = "";
            LegacyConfigImported = false;
            Load();
        }

        public void Load()
        {
            if (!File.Exists(FilePath)) return;
            try
            {
                var raw = MiniJson.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) as IDictionary<string, object>;
                if (raw == null) return;
                object v;
                if (raw.TryGetValue("gameDir", out v) && v is string) GameDir = (string)v;
                if (raw.TryGetValue("appearance", out v) && v is string)
                {
                    string a = (string)v;
                    if (a == "system" || a == "light" || a == "dark") Appearance = a;
                }
                if (raw.TryGetValue("language", out v) && v is string && !string.IsNullOrWhiteSpace((string)v))
                    Language = ((string)v).Trim();
                if (raw.TryGetValue("updateChannel", out v) && v is string)
                {
                    string c = (string)v;
                    if (c == "stable" || c == "prerelease") UpdateChannel = c;
                }
                if (raw.TryGetValue("checkUpdatesOnStart", out v) && v is bool) CheckUpdatesOnStart = (bool)v;
                if (raw.TryGetValue("lastUpdateCheckUtc", out v) && v is string) LastUpdateCheckUtc = (string)v;
                if (raw.TryGetValue("dismissedUpdateTag", out v) && v is string) DismissedUpdateTag = ((string)v).Trim();
                if (raw.TryGetValue("updateEtag", out v) && v is string) UpdateEtag = ((string)v).Trim();
                if (raw.TryGetValue("updateRateLimitResetUtc", out v) && v is string) UpdateRateLimitResetUtc = ((string)v).Trim();
                if (raw.TryGetValue("knownInstalls", out v) && v is IList<object>)
                {
                    var parsed = new List<Dictionary<string, string>>();
                    var seen = new HashSet<string>(Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                    foreach (var item in (IList<object>)v)
                    {
                        var d = item as IDictionary<string, object>;
                        if (d == null) continue;
                        object pO, sO, lO;
                        string ip = d.TryGetValue("path", out pO) && pO is string ? ((string)pO).Trim() : "";
                        if (ip.Length == 0 || !seen.Add(ip)) continue;
                        string src = d.TryGetValue("source", out sO) && sO is string ? (string)sO : "native";
                        string lbl = d.TryGetValue("label", out lO) && lO is string ? (string)lO : "";
                        parsed.Add(new Dictionary<string, string>(StringComparer.Ordinal) { { "path", ip }, { "source", src }, { "label", lbl } });
                        if (parsed.Count >= MaxKnownInstalls) break;
                    }
                    KnownInstalls = parsed;
                }
                if (raw.TryGetValue("preferredRuntime", out v) && v is string) PreferredRuntime = ((string)v).Trim();
                if (raw.TryGetValue("legacyConfigImported", out v) && v is bool) LegacyConfigImported = (bool)v;
            }
            catch { }
        }

        public void Save()
        {
            var kiList = new List<object>();
            foreach (var item in KnownInstalls)
            {
                var boxed = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in item) boxed[kv.Key] = kv.Value;
                kiList.Add(boxed);
            }
            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "schemaVersion", 1L },
                { "gameDir", GameDir ?? "" },
                { "appearance", Appearance ?? "system" },
                { "language", Language ?? "auto" },
                { "updateChannel", UpdateChannel ?? "stable" },
                { "checkUpdatesOnStart", CheckUpdatesOnStart },
                { "lastUpdateCheckUtc", LastUpdateCheckUtc ?? "" },
                { "dismissedUpdateTag", DismissedUpdateTag ?? "" },
                { "updateEtag", UpdateEtag ?? "" },
                { "updateRateLimitResetUtc", UpdateRateLimitResetUtc ?? "" },
                { "knownInstalls", kiList },
                { "preferredRuntime", PreferredRuntime ?? "" },
                { "legacyConfigImported", LegacyConfigImported },
            };
            AtomicFiles.WriteText(FilePath, MiniJson.Write(payload, true) + "\n");
        }

        public void AddKnownInstall(string path, string source = "native", string label = "", bool save = true)
        {
            string cleaned = (path ?? "").Trim();
            if (cleaned.Length == 0) return;
            var cmp = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string srcVal = string.IsNullOrEmpty(source) ? "native" : source;
            string lblVal = label ?? "";
            foreach (var existing in KnownInstalls)
            {
                string exPath;
                if (existing.TryGetValue("path", out exPath) && string.Equals(exPath, cleaned, cmp))
                {
                    string exSrc, exLbl;
                    if (existing.TryGetValue("source", out exSrc) && (srcVal.Length == 0 || srcVal == "native") && !string.IsNullOrEmpty(exSrc) && exSrc != "native")
                        srcVal = exSrc;
                    if (existing.TryGetValue("label", out exLbl) && lblVal.Length == 0 && !string.IsNullOrEmpty(exLbl))
                        lblVal = exLbl;
                    break;
                }
            }
            KnownInstalls.RemoveAll(x => x.ContainsKey("path") && string.Equals(x["path"], cleaned, cmp));
            KnownInstalls.Insert(0, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "path", cleaned },
                { "source", srcVal },
                { "label", lblVal },
            });
            if (KnownInstalls.Count > MaxKnownInstalls)
                KnownInstalls.RemoveRange(MaxKnownInstalls, KnownInstalls.Count - MaxKnownInstalls);
            if (save) Save();
        }

        public void RemoveKnownInstall(string path, bool save = true)
        {
            string cleaned = (path ?? "").Trim();
            var cmp = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            int removed = KnownInstalls.RemoveAll(x => x.ContainsKey("path") && string.Equals(x["path"], cleaned, cmp));
            if (save && removed > 0) Save();
        }

        public void SetPreferredRuntime(string runtimeId, bool save = true)
        {
            PreferredRuntime = (runtimeId ?? "").Trim();
            if (save) Save();
        }

        public void SetLegacyConfigImported(bool imported, bool save = true)
        {
            LegacyConfigImported = imported;
            if (save) Save();
        }

        public void SetGameDir(string gameDir, bool save = true)
        {
            GameDir = gameDir ?? "";
            if (!string.IsNullOrEmpty(GameDir) && Directory.Exists(GameDir))
                AddKnownInstall(GameDir, "native", "", false);
            if (save) Save();
        }

        public void SetAppearance(string appearance, bool save = true)
        {
            Appearance = (appearance == "light" || appearance == "dark" || appearance == "system") ? appearance : "system";
            if (save) Save();
        }

        public void SetLanguage(string language, bool save = true)
        {
            string trimmed = (language ?? "").Trim();
            Language = string.IsNullOrEmpty(trimmed) ? "auto" : trimmed;
            if (save) Save();
        }

        public void SetUpdateChannel(string channel, bool save = true)
        {
            UpdateChannel = (channel == "stable" || channel == "prerelease") ? channel : "stable";
            if (save) Save();
        }

        public void SetCheckUpdatesOnStart(bool enabled, bool save = true)
        {
            CheckUpdatesOnStart = enabled;
            if (save) Save();
        }

        public void SetLastUpdateCheckUtc(string isoUtc = null, bool save = true)
        {
            LastUpdateCheckUtc = !string.IsNullOrEmpty(isoUtc) ? isoUtc : DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            if (save) Save();
        }

        public void SetDismissedUpdateTag(string tag, bool save = true)
        {
            string cleaned = (tag ?? "").Trim();
            if (cleaned.Length > 64) cleaned = cleaned.Substring(0, 64);
            DismissedUpdateTag = cleaned;
            if (save) Save();
        }

        public void SetUpdateEtag(string etag, bool save = true)
        {
            string cleaned = (etag ?? "").Trim();
            if (cleaned.Length > 256) cleaned = cleaned.Substring(0, 256);
            UpdateEtag = cleaned;
            if (save) Save();
        }

        public void SetUpdateRateLimitResetUtc(string isoUtc, bool save = true)
        {
            string cleaned = (isoUtc ?? "").Trim();
            if (cleaned.Length > 64) cleaned = cleaned.Substring(0, 64);
            UpdateRateLimitResetUtc = cleaned;
            if (save) Save();
        }

        public bool IsUpdateRateLimited(DateTime? nowUtc = null)
        {
            if (string.IsNullOrEmpty(UpdateRateLimitResetUtc)) return false;
            DateTime resetDt;
            if (!DateTime.TryParse(UpdateRateLimitResetUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out resetDt))
                return false;
            DateTime now = nowUtc ?? DateTime.UtcNow;
            return resetDt > now;
        }

        public bool ShouldAutoCheckUpdates(DateTime? nowUtc = null)
        {
            if (!CheckUpdatesOnStart) return false;
            if (string.IsNullOrEmpty(LastUpdateCheckUtc)) return true;
            DateTime prev;
            if (!DateTime.TryParse(LastUpdateCheckUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out prev))
                return true;
            DateTime now = nowUtc ?? DateTime.UtcNow;
            return (now - prev) >= TimeSpan.FromHours(24);
        }
    }

    public struct DisplayModeSize
    {
        public int Width;
        public int Height;
        public DisplayModeSize(int width, int height) { Width = width; Height = height; }
    }

    public sealed class MonitorInfo
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public double ScaleFactor { get; set; }
        public bool IsPrimary { get; set; }
        public List<DisplayModeSize> Modes { get; set; }

        public MonitorInfo(int width, int height, double scaleFactor = 1.0, bool isPrimary = false, List<DisplayModeSize> modes = null)
        {
            Width = width;
            Height = height;
            ScaleFactor = scaleFactor;
            IsPrimary = isPrimary;
            Modes = modes ?? new List<DisplayModeSize>();
        }
    }

    public static class DisplayModes
    {
        static readonly DisplayModeSize[] StandardModes = new[]
        {
            new DisplayModeSize(1280, 720), new DisplayModeSize(1280, 800), new DisplayModeSize(1366, 768),
            new DisplayModeSize(1600, 900), new DisplayModeSize(1920, 1080), new DisplayModeSize(1920, 1200),
            new DisplayModeSize(2560, 1080), new DisplayModeSize(2560, 1440), new DisplayModeSize(2560, 1600),
            new DisplayModeSize(3440, 1440), new DisplayModeSize(3840, 2160),
        };

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        public static List<MonitorInfo> DetectSystemMonitors()
        {
            var result = new List<MonitorInfo>();
            if (Path.DirectorySeparatorChar != '\\') return result;
            try
            {
                const int DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x1;
                const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x4;
                for (uint d = 0; d < 16; d++)
                {
                    var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE)) };
                    if (!EnumDisplayDevices(null, d, ref dd, 0)) break;
                    if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) == 0) continue;
                    bool isPrimary = (dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0;
                    var modes = new List<DisplayModeSize>();
                    for (int i = 0; i < 1024; i++)
                    {
                        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                        if (!EnumDisplaySettings(dd.DeviceName, i, ref dm)) break;
                        if (dm.dmPelsWidth >= 640 && dm.dmPelsHeight >= 480)
                            modes.Add(new DisplayModeSize(dm.dmPelsWidth, dm.dmPelsHeight));
                    }
                    var cur = new DEVMODE { dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)) };
                    int cw = 0, ch = 0;
                    if (EnumDisplaySettings(dd.DeviceName, -1, ref cur))
                    {
                        cw = cur.dmPelsWidth;
                        ch = cur.dmPelsHeight;
                    }
                    result.Add(new MonitorInfo(cw, ch, 1.0, isPrimary, modes));
                }
            }
            catch { }
            return result;
        }

        public static List<ChoiceOption> BuildChoices(
            IList<MonitorInfo> monitors,
            object savedValue = null,
            IDictionary<string, string> uiStrings = null,
            string environment = "native",
            DisplayModeSize? gamescopeSize = null,
            bool isSteamDeck = false,
            string autoLabel = "Automatic")
        {
            MonitorInfo selected = null;
            if (monitors != null)
            {
                foreach (var m in monitors)
                    if (m.IsPrimary) { selected = m; break; }
                if (selected == null && monitors.Count > 0) selected = monitors[0];
            }
            var rawModes = new List<DisplayModeSize>();
            var seenPairs = new HashSet<string>(StringComparer.Ordinal);
            Action<int, int> addMode = (w, h) =>
            {
                if (w < 640 || h < 480) return;
                string k = w + "x" + h;
                if (seenPairs.Add(k)) rawModes.Add(new DisplayModeSize(w, h));
            };
            if (selected != null)
            {
                if (selected.Modes != null && selected.Modes.Count > 0)
                {
                    foreach (var m in selected.Modes) addMode(m.Width, m.Height);
                }
                else if (selected.Width > 0 && selected.Height > 0)
                {
                    int pw = (int)Math.Round(selected.Width * selected.ScaleFactor);
                    int ph = (int)Math.Round(selected.Height * selected.ScaleFactor);
                    addMode(pw, ph);
                    foreach (var sm in StandardModes)
                        if (sm.Width <= pw && sm.Height <= ph) addMode(sm.Width, sm.Height);
                }
            }
            if (environment == "steam_deck" || isSteamDeck) addMode(1280, 800);
            if (gamescopeSize.HasValue) addMode(gamescopeSize.Value.Width, gamescopeSize.Value.Height);

            rawModes.Sort((a, b) =>
            {
                int areaA = a.Width * a.Height;
                int areaB = b.Width * b.Height;
                if (areaA != areaB) return areaB.CompareTo(areaA);
                if (a.Width != b.Width) return b.Width.CompareTo(a.Width);
                return b.Height.CompareTo(a.Height);
            });

            var choices = new List<ChoiceOption> { new ChoiceOption { Value = "auto", Label = autoLabel } };
            var seenVals = new HashSet<string>(StringComparer.Ordinal) { "auto" };
            foreach (var m in rawModes)
            {
                string val = m.Width + "x" + m.Height;
                if (seenVals.Add(val))
                    choices.Add(new ChoiceOption { Value = val, Label = m.Width + " x " + m.Height });
            }
            var savedStr = savedValue as string;
            if (!string.IsNullOrEmpty(savedStr) && !seenVals.Contains(savedStr) && savedStr != "custom")
            {
                string pretty = savedStr.Replace("x", " x ");
                string label = uiStrings != null
                    ? ManifestLoader.UiText(uiStrings, "ui.display.unavailable_suffix", new KeyValuePair<string, string>("label", pretty))
                    : pretty + " (unavailable on this display)";
                choices.Add(new ChoiceOption { Value = savedStr, Label = label });
            }
            return choices;
        }
    }

    public sealed class RegistryConfigDriver
    {
        public string FilePath { get; private set; }
        public bool UseSystemRegistry { get; private set; }
        public Dictionary<string, object> Values { get; private set; }

        public RegistryConfigDriver(string filePath, bool useSystemRegistry)
        {
            FilePath = filePath;
            UseSystemRegistry = useSystemRegistry && Path.DirectorySeparatorChar == '\\';
            Values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            Load();
        }

        public static string CanonicalKey(string hive, string view, string key, string valueName)
        {
            string h = string.IsNullOrEmpty(hive) ? "HKCU" : hive.Trim().ToUpperInvariant();
            string v = string.IsNullOrEmpty(view) ? "default" : view.Trim().ToLowerInvariant();
            string k = (key ?? "").Replace('/', '\\').Trim('\\');
            string vn = (valueName ?? "").Trim();
            return h + "\\" + v + "\\" + k + "\\" + vn;
        }

        public void Load()
        {
            if (UseSystemRegistry) return;
            Values.Clear();
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath)) return;
            try
            {
                var raw = MiniJson.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) as IDictionary<string, object>;
                if (raw != null)
                {
                    foreach (var kv in raw) Values[kv.Key] = kv.Value;
                }
            }
            catch { }
        }

        public void Save()
        {
            if (UseSystemRegistry || string.IsNullOrEmpty(FilePath)) return;
            AtomicFiles.WriteText(FilePath, MiniJson.Write(Values, true) + "\n");
        }

        static object ReadSystemValue(string hive, string view, string key, string valueName)
        {
            try
            {
                Type regKeyType = Type.GetType("Microsoft.Win32.RegistryKey, mscorlib");
                Type hiveType = Type.GetType("Microsoft.Win32.RegistryHive, mscorlib");
                Type viewType = Type.GetType("Microsoft.Win32.RegistryView, mscorlib");
                if (regKeyType == null || hiveType == null || viewType == null) return null;
                object hiveVal = Enum.Parse(hiveType, string.Equals(hive, "HKLM", StringComparison.OrdinalIgnoreCase) ? "LocalMachine" : "CurrentUser");
                string viewName = view == "registry32" ? "Registry32" : (view == "registry64" ? "Registry64" : "Default");
                object viewVal = Enum.Parse(viewType, viewName);
                var openBase = regKeyType.GetMethod("OpenBaseKey", new[] { hiveType, viewType });
                if (openBase == null) return null;
                using (IDisposable bk = openBase.Invoke(null, new[] { hiveVal, viewVal }) as IDisposable)
                {
                    if (bk == null) return null;
                    var openSub = bk.GetType().GetMethod("OpenSubKey", new[] { typeof(string) });
                    if (openSub == null) return null;
                    using (IDisposable sub = openSub.Invoke(bk, new object[] { key }) as IDisposable)
                    {
                        if (sub == null) return null;
                        var getVal = sub.GetType().GetMethod("GetValue", new[] { typeof(string) });
                        return getVal != null ? getVal.Invoke(sub, new object[] { valueName }) : null;
                    }
                }
            }
            catch { return null; }
        }

        static void WriteSystemValue(string hive, string view, string key, string valueName, object value, string valueType)
        {
            Type regKeyType = Type.GetType("Microsoft.Win32.RegistryKey, mscorlib");
            Type hiveType = Type.GetType("Microsoft.Win32.RegistryHive, mscorlib");
            Type viewType = Type.GetType("Microsoft.Win32.RegistryView, mscorlib");
            Type kindType = Type.GetType("Microsoft.Win32.RegistryValueKind, mscorlib");
            if (regKeyType == null || hiveType == null || viewType == null || kindType == null)
                throw new InvalidOperationException("Windows Registry API is unavailable.");
            object hiveVal = Enum.Parse(hiveType, "CurrentUser");
            string viewName = view == "registry32" ? "Registry32" : (view == "registry64" ? "Registry64" : "Default");
            object viewVal = Enum.Parse(viewType, viewName);
            var openBase = regKeyType.GetMethod("OpenBaseKey", new[] { hiveType, viewType });
            using (IDisposable bk = openBase.Invoke(null, new[] { hiveVal, viewVal }) as IDisposable)
            {
                if (bk == null) return;
                var createSub = bk.GetType().GetMethod("CreateSubKey", new[] { typeof(string) });
                using (IDisposable sub = createSub.Invoke(bk, new object[] { key }) as IDisposable)
                {
                    if (sub == null) return;
                    var setVal = sub.GetType().GetMethod("SetValue", new[] { typeof(string), typeof(object), kindType });
                    if (valueType == "bool_dword")
                        setVal.Invoke(sub, new object[] { valueName, (value is bool && (bool)value) ? 1 : 0, Enum.Parse(kindType, "DWord") });
                    else if (valueType == "dword")
                        setVal.Invoke(sub, new object[] { valueName, Convert.ToInt32(value ?? 0, CultureInfo.InvariantCulture), Enum.Parse(kindType, "DWord") });
                    else
                        setVal.Invoke(sub, new object[] { valueName, value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture), Enum.Parse(kindType, "String") });
                }
            }
        }

        public object GetTyped(string hive, string view, string key, string valueName, string valueType = "string", object fallback = null)
        {
            object raw;
            if (UseSystemRegistry)
            {
                raw = ReadSystemValue(hive, view, (key ?? "").Replace('/', '\\').Trim('\\'), valueName);
                if (raw == null) return MiniJson.DeepClone(fallback);
            }
            else
            {
                string canon = CanonicalKey(hive, view, key, valueName);
                if (!Values.TryGetValue(canon, out raw) || raw == null) return MiniJson.DeepClone(fallback);
            }
            if (valueType == "bool_dword")
            {
                if (raw is bool) return (bool)raw;
                if (MiniJson.IsNumber(raw)) return Convert.ToInt64(raw, CultureInfo.InvariantCulture) != 0L;
                string s = Convert.ToString(raw, CultureInfo.InvariantCulture).Trim().ToLowerInvariant();
                if (s == "1" || s == "true" || s == "yes") return true;
                if (s == "0" || s == "false" || s == "no") return false;
                return MiniJson.DeepClone(fallback);
            }
            if (valueType == "dword")
            {
                if (MiniJson.IsNumber(raw)) return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                long parsed;
                if (long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                    return parsed;
                return MiniJson.DeepClone(fallback);
            }
            return Convert.ToString(raw, CultureInfo.InvariantCulture);
        }

        public void SetTyped(string hive, string view, string key, string valueName, object value, string valueType = "string")
        {
            if (string.Equals((hive ?? "HKCU").Trim(), "HKLM", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Writing to HKLM registry keys is not supported without elevation.");
            if (UseSystemRegistry)
            {
                WriteSystemValue(hive, view, (key ?? "").Replace('/', '\\').Trim('\\'), valueName, value, valueType);
                return;
            }
            string canon = CanonicalKey(hive, view, key, valueName);
            if (valueType == "bool_dword") Values[canon] = (value is bool && (bool)value) ? 1L : 0L;
            else if (valueType == "dword") Values[canon] = Convert.ToInt64(value ?? 0L, CultureInfo.InvariantCulture);
            else Values[canon] = value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
    }

    public sealed class RuntimeSession
    {
        public ResolvedManifest Manifest { get; private set; }
        public string DataDir { get; private set; }
        public string GameDir { get; private set; }
        public JsonStoreDriver JsonStore { get; private set; }
        public RegistryConfigDriver RegistryStore { get; private set; }
        public GameAdapterRunner AdapterRunner { get; private set; }
        public LauncherState State { get; private set; }
        public bool UseSystemDynamicChoices { get; private set; }
        public bool LegacyConfigImportedThisSession { get; private set; }
        public string LegacyImportMessage { get; private set; }
        readonly Dictionary<string, string> _userDirs = new Dictionary<string, string>(StringComparer.Ordinal);
        IList<MonitorInfo> _systemMonitors;
        List<ChoiceOption> _adapterPromptPacks;
        readonly Dictionary<string, IniDriver> _iniDrivers = new Dictionary<string, IniDriver>(StringComparer.Ordinal);
        readonly Dictionary<string, object> _memory = new Dictionary<string, object>(StringComparer.Ordinal);

        public RuntimeSession(
            ResolvedManifest manifest,
            string dataDir,
            string gameDir,
            GameAdapterRunner adapterRunner = null,
            bool useSystemDynamicChoices = false,
            IDictionary<string, string> userDirs = null,
            string registryStorePath = null)
        {
            Manifest = manifest;
            DataDir = Path.GetFullPath(dataDir);
            GameDir = Path.GetFullPath(gameDir);
            AdapterRunner = adapterRunner;
            UseSystemDynamicChoices = useSystemDynamicChoices;
            LegacyImportMessage = "";
            if (userDirs != null)
            {
                foreach (var kv in userDirs)
                    if (!string.IsNullOrEmpty(kv.Value)) _userDirs[kv.Key] = Path.GetFullPath(kv.Value);
            }
            State = new LauncherState(DataDir, LauncherState.DefaultUpdateChannel(Manifest.ProductVersion));

            var schema = manifest.SettingsSchema;
            object storeObj;
            string storeRel = schema.TryGetValue("storeFile", out storeObj) && storeObj is string ? (string)storeObj : "settings.json";
            string storePath = ManifestLoader.ResolveSafePath(DataDir, storeRel, "settingsSchema.storeFile");
            object verObj;
            long version = schema.TryGetValue("version", out verObj) && MiniJson.IsNumber(verObj)
                ? Convert.ToInt64(verObj, CultureInfo.InvariantCulture) : 1;
            object migObj;
            var migs = schema.TryGetValue("migrations", out migObj) ? migObj as IList<object> : null;
            JsonStore = new JsonStoreDriver(storePath, version, migs, true);
            bool useSysReg = string.IsNullOrEmpty(registryStorePath) && Path.DirectorySeparatorChar == '\\';
            string regPath = !string.IsNullOrEmpty(registryStorePath)
                ? Path.GetFullPath(registryStorePath)
                : Path.Combine(DataDir, "registry-store.json");
            RegistryStore = new RegistryConfigDriver(regPath, useSysReg);
            ReloadAdapterManagedSettings();
            ImportLegacyConfigIfNeeded();
        }

        public string ResolveBaseDir(string baseKind)
        {
            string key = string.IsNullOrEmpty(baseKind) ? "game_dir" : baseKind;
            if (key == "data_dir") return DataDir;
            if (key == "game_dir") return GameDir;
            string custom;
            if (_userDirs.TryGetValue(key, out custom)) return custom;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (key == "documents") return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (key == "appdata_roaming" || key == "user_config")
            {
                string r = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return !string.IsNullOrEmpty(r) ? r : Path.Combine(home, ".config");
            }
            if (key == "appdata_local")
            {
                string l = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return !string.IsNullOrEmpty(l) ? l : Path.Combine(home, ".local", "share");
            }
            if (key == "saved_games")
            {
                if (Path.DirectorySeparatorChar == '\\') return Path.Combine(home, "Saved Games");
                return Path.Combine(home, ".local", "share");
            }
            throw new ManifestException("Unknown config base directory: " + baseKind);
        }

        public List<SnapshotInfo> ListSnapshots()
        {
            return SnapshotManager.ListSnapshots(DataDir);
        }

        public SnapshotInfo CreateSnapshot(string label = "")
        {
            return SnapshotManager.CreateSnapshot(Manifest, DataDir, ResolveBaseDir, label);
        }

        public SnapshotInfo RestoreSnapshot(string snapshotId)
        {
            var info = SnapshotManager.RestoreSnapshot(DataDir, snapshotId, ResolveBaseDir);
            ReloadAllStores();
            return info;
        }

        public bool DeleteSnapshot(string snapshotId)
        {
            return SnapshotManager.DeleteSnapshot(DataDir, snapshotId);
        }

        public bool ImportLegacyConfigIfNeeded()
        {
            if (State.LegacyConfigImported || AdapterRunner == null) return false;
            List<string> missing;
            bool gameReady = GameInstaller.HasFileMarkers(GameDir, Manifest, out missing);
            var payload = new Dictionary<string, object>(StringComparer.Ordinal) { { "gameReady", gameReady } };
            var res = AdapterRunner.InvokeOptional("import_legacy_config", gameReady ? GameDir : null, DataDir, AllSettingsSnapshot(false), payload, null, null);
            if (res == null || !res.Ok || res.Result == null) return false;
            if (BoolProp(res.Result, "deferUntilGameDir") && !gameReady) return false;

            bool touchedJson = false;
            bool touchedReg = false;
            bool hadSettingError = false;
            var touchedIni = new HashSet<string>(StringComparer.Ordinal);
            object settingsObj;
            if (res.Result.TryGetValue("settings", out settingsObj) && settingsObj is IDictionary<string, object>)
            {
                foreach (var kv in (IDictionary<string, object>)settingsObj)
                {
                    ControlSpec ctrl;
                    if (Manifest.ControlsById.TryGetValue(kv.Key, out ctrl))
                    {
                        if (ctrl.Type == "secret") continue;
                        if (ctrl.Bind == null)
                        {
                            if (ctrl.Id == "appearance") State.SetAppearance(kv.Value as string ?? "system", false);
                            else if (ctrl.Id == "language") State.SetLanguage(kv.Value as string ?? "auto", false);
                            else if (ctrl.Id == "update_channel") State.SetUpdateChannel(kv.Value as string ?? "stable", false);
                            else if (ctrl.Id == "check_updates_on_start") State.SetCheckUpdatesOnStart(kv.Value is bool ? (bool)kv.Value : true, false);
                            else _memory[ctrl.Id] = MiniJson.DeepClone(kv.Value);
                            continue;
                        }
                        string drv = StrProp(ctrl.Bind, "driver");
                        if (drv == "launcher_json" && !BoolProp(ctrl.Bind, "ephemeral"))
                        {
                            JsonStore.Set(StrProp(ctrl.Bind, "key"), kv.Value, false);
                            touchedJson = true;
                        }
                        else if (drv == "adapter" && StrProp(ctrl.Bind, "storage", "memory") == "launcher_json")
                        {
                            JsonStore.Set(StrProp(ctrl.Bind, "settingKey", ctrl.Id), kv.Value, false);
                            touchedJson = true;
                        }
                        else if (drv == "launch_plan" && !BoolProp(ctrl.Bind, "ephemeral"))
                        {
                            JsonStore.Set("launch_plan." + ctrl.Id, kv.Value, false);
                            touchedJson = true;
                        }
                        else if (drv == "ini")
                        {
                            try
                            {
                                var ini = IniFor(StrProp(ctrl.Bind, "file"), StrProp(ctrl.Bind, "base", "game_dir"));
                                ini.SetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), kv.Value, StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind), BoolProp(ctrl.Bind, "invert"));
                                touchedIni.Add(ini.FilePath);
                            }
                            catch (IOException) { hadSettingError = true; }
                            catch (UnauthorizedAccessException) { hadSettingError = true; }
                            catch (ArgumentException) { hadSettingError = true; }
                            catch (ManifestException) { hadSettingError = true; }
                        }
                        else if (drv == "registry")
                        {
                            try
                            {
                                RegistryStore.SetTyped(StrProp(ctrl.Bind, "hive", "HKCU"), StrProp(ctrl.Bind, "view", "default"), StrProp(ctrl.Bind, "key"), StrProp(ctrl.Bind, "value"), kv.Value, StrProp(ctrl.Bind, "valueType", "string"));
                                touchedReg = true;
                            }
                            catch (InvalidOperationException) { hadSettingError = true; }
                            catch (ArgumentException) { hadSettingError = true; }
                            catch (ManifestException) { hadSettingError = true; }
                        }
                        else
                        {
                            _memory[ctrl.Id] = MiniJson.DeepClone(kv.Value);
                        }
                    }
                    else if (Regex.IsMatch(kv.Key, "^[a-z][a-zA-Z0-9_.]*$"))
                    {
                        JsonStore.Set(kv.Key, kv.Value, false);
                        touchedJson = true;
                    }
                }
            }
            if (touchedJson)
            {
                try { JsonStore.Save(); }
                catch (IOException) { hadSettingError = true; }
                catch (UnauthorizedAccessException) { hadSettingError = true; }
                catch (ManifestException) { hadSettingError = true; }
            }
            if (touchedReg)
            {
                try { RegistryStore.Save(); }
                catch (IOException) { hadSettingError = true; }
                catch (UnauthorizedAccessException) { hadSettingError = true; }
                catch (ManifestException) { hadSettingError = true; }
            }
            foreach (string p in touchedIni)
            {
                try { _iniDrivers[p].Save(); }
                catch (IOException) { hadSettingError = true; }
                catch (UnauthorizedAccessException) { hadSettingError = true; }
                catch (ManifestException) { hadSettingError = true; }
            }

            string rawGd = StrProp(res.Result, "gameDir", null);
            if (!string.IsNullOrEmpty(rawGd) && string.IsNullOrEmpty(State.GameDir) && Directory.Exists(rawGd))
            {
                GameDir = Path.GetFullPath(rawGd);
                _iniDrivers.Clear();
                State.SetGameDir(GameDir, false);
            }
            if (hadSettingError) return false;
            try { State.SetLegacyConfigImported(true, true); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            LegacyConfigImportedThisSession = true;
            LegacyImportMessage = StrProp(res.Result, "message", "");
            return true;
        }

        public void EnableSystemDynamicChoices(IList<MonitorInfo> monitors = null)
        {
            UseSystemDynamicChoices = true;
            _systemMonitors = monitors;
        }

        public List<ChoiceOption> ResolveChoices(ControlSpec ctrl)
        {
            if (ctrl.DynamicSource == "display_modes" && UseSystemDynamicChoices)
            {
                var mons = _systemMonitors ?? DisplayModes.DetectSystemMonitors();
                string autoLabel = ctrl.Choices != null && ctrl.Choices.Count > 0 && string.Equals(ctrl.Choices[0].Value as string, "auto", StringComparison.Ordinal)
                    ? ctrl.Choices[0].Label : "Automatic";
                ChoiceOption customOpt = null;
                if (ctrl.Choices != null)
                {
                    foreach (var c in ctrl.Choices)
                        if (string.Equals(c.Value as string, "custom", StringComparison.Ordinal)) { customOpt = c; break; }
                }
                object savedVal = GetValue(ctrl.Id);
                object passSaved = (customOpt != null && string.Equals(savedVal as string, "custom", StringComparison.Ordinal)) ? null : savedVal;
                var built = DisplayModes.BuildChoices(mons, passSaved, Manifest.UiStrings, Manifest.Environment, null, false, autoLabel);
                if (customOpt != null)
                {
                    bool hasCustom = false;
                    foreach (var b in built)
                        if (string.Equals(b.Value as string, "custom", StringComparison.Ordinal)) { hasCustom = true; break; }
                    if (!hasCustom) built.Add(customOpt);
                }
                return built;
            }
            if (ctrl.DynamicSource == "launcher_languages")
            {
                var outList = new List<ChoiceOption>(ctrl.Choices);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in outList)
                {
                    string s = c.Value as string;
                    if (!string.IsNullOrEmpty(s)) seen.Add(s);
                }
                if (Manifest.AvailableLocales != null)
                {
                    foreach (var opt in Manifest.AvailableLocales)
                    {
                        string val = opt.Value as string;
                        if (!string.IsNullOrEmpty(val) && seen.Add(val)) outList.Add(opt);
                    }
                }
                return outList;
            }
            if (ctrl.DynamicSource == "controller_prompts")
            {
                var outList = new List<ChoiceOption>(ctrl.Choices ?? new List<ChoiceOption>());
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var c in outList)
                {
                    string sv = Convert.ToString(c.Value, CultureInfo.InvariantCulture);
                    if (!string.IsNullOrEmpty(sv)) seen.Add(sv);
                }
                if (Manifest.ControllerPrompts != null)
                {
                    foreach (var opt in Manifest.ControllerPrompts)
                    {
                        string val = Convert.ToString(opt.Value, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(val) && seen.Add(val)) outList.Add(opt);
                    }
                }
                object ctrlCapObj;
                var ctrlCap = Manifest.Capabilities != null && Manifest.Capabilities.TryGetValue("controller", out ctrlCapObj)
                    ? ctrlCapObj as IDictionary<string, object> : null;
                bool hasCtrlCap = ctrlCap != null && (BoolProp(ctrlCap, "enabled") || ctrlCap.ContainsKey("supportedTypes"));
                if ((Manifest.ControllerPrompts == null || Manifest.ControllerPrompts.Count == 0) && hasCtrlCap && Manifest.SupportedControllerTypes != null)
                {
                    foreach (var ct in Manifest.SupportedControllerTypes)
                    {
                        string lblKey = ct == "nintendo" ? "ui.controller.layout_nintendo"
                            : (ct == "playstation" ? "ui.controller.layout_playstation" : "ui.controller.layout_xbox");
                        if (seen.Add(ct))
                            outList.Add(new ChoiceOption { Value = ct, Label = ManifestLoader.UiText(Manifest.UiStrings, lblKey) });
                    }
                }
                object adapterFlagObj;
                bool fromAdapter = Manifest.Capabilities != null
                    && Manifest.Capabilities.TryGetValue("controllerPromptsFromAdapter", out adapterFlagObj)
                    && adapterFlagObj is bool && (bool)adapterFlagObj;
                if (AdapterRunner != null && fromAdapter)
                {
                    if (_adapterPromptPacks == null)
                    {
                        _adapterPromptPacks = new List<ChoiceOption>();
                        try
                        {
                            var ppPayload = new Dictionary<string, object>(StringComparer.Ordinal) { { "controller", BuildControllerContext() } };
                            var res = AdapterRunner.Invoke("list_prompt_packs", GameDir, DataDir, AllSettingsSnapshot(false), ppPayload, null, null);
                            object packsObj;
                            if (res.Ok && res.Result != null && res.Result.TryGetValue("packs", out packsObj) && packsObj is IList<object>)
                            {
                                foreach (var pObj in (IList<object>)packsObj)
                                {
                                    var pd = pObj as IDictionary<string, object>;
                                    if (pd == null) continue;
                                    object pv, pl;
                                    string val = pd.TryGetValue("value", out pv) ? pv as string : null;
                                    if (string.IsNullOrEmpty(val)) continue;
                                    string lbl = pd.TryGetValue("label", out pl) && pl is string ? (string)pl : val;
                                    _adapterPromptPacks.Add(new ChoiceOption { Value = val, Label = lbl });
                                }
                            }
                        }
                        catch { }
                    }
                    foreach (var opt in _adapterPromptPacks)
                    {
                        string ov = Convert.ToString(opt.Value, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(ov) && seen.Add(ov)) outList.Add(opt);
                    }
                }
                return outList;
            }
            return ctrl.Choices;
        }

        public bool ReloadAdapterManagedSettings()
        {
            if (AdapterRunner == null) return false;
            var managed = new Dictionary<string, ControlSpec>(StringComparer.Ordinal);
            foreach (var ctrl in Manifest.ControlsById.Values)
            {
                if (ctrl.Bind == null || ctrl.Type == "secret") continue;
                if (StrProp(ctrl.Bind, "driver") == "adapter" && StrProp(ctrl.Bind, "storage", "memory") == "adapter_managed")
                {
                    string key = StrProp(ctrl.Bind, "settingKey", ctrl.Id);
                    managed[key] = ctrl;
                }
            }
            if (managed.Count == 0) return false;
            var keys = new List<object>();
            foreach (var k in managed.Keys) keys.Add(k);
            var payload = new Dictionary<string, object>(StringComparer.Ordinal) { { "settingKeys", keys } };
            AdapterResult res;
            try
            {
                res = AdapterRunner.Invoke("read_settings", GameDir, DataDir, new Dictionary<string, object>(), payload, null, null);
            }
            catch
            {
                return false;
            }
            bool changed = false;
            if (res.Ok && res.Result != null)
            {
                object settingsObj;
                var values = res.Result.TryGetValue("settings", out settingsObj) ? settingsObj as IDictionary<string, object> : null;
                if (values != null)
                {
                    foreach (var kv in managed)
                    {
                        object val;
                        if (values.TryGetValue(kv.Key, out val))
                        {
                            object prev;
                            bool had = _memory.TryGetValue(kv.Value.Id, out prev);
                            if (!had || !MiniJson.ValuesEqual(prev, val))
                            {
                                _memory[kv.Value.Id] = MiniJson.DeepClone(val);
                                changed = true;
                            }
                        }
                    }
                }
            }
            return changed;
        }

        public void ReloadAllStores()
        {
            try { JsonStore.Load(); } catch { }
            try { RegistryStore.Load(); } catch { }
            foreach (var drv in _iniDrivers.Values)
            {
                try { drv.Load(); } catch { }
            }
            ReloadAdapterManagedSettings();
        }

        public void SetGameDir(string gameDir, bool persist = true)
        {
            GameDir = Path.GetFullPath(gameDir);
            _iniDrivers.Clear();
            if (persist) State.SetGameDir(GameDir);
            ReloadAdapterManagedSettings();
            ImportLegacyConfigIfNeeded();
        }

        IniDriver IniFor(string relFile, string baseDirKind = "game_dir")
        {
            string root = ResolveBaseDir(baseDirKind);
            string path = ManifestLoader.ResolveSafePath(root, relFile, "bind.file");
            IniDriver drv;
            if (!_iniDrivers.TryGetValue(path, out drv))
            {
                drv = new IniDriver(path);
                _iniDrivers[path] = drv;
            }
            return drv;
        }

        HashSet<string> ExternalReloadDisabledPaths()
        {
            var disabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (var ctrl in Manifest.ControlsById.Values)
            {
                if (ctrl.Bind == null || StrProp(ctrl.Bind, "driver") != "ini") continue;
                object rawFlag;
                if (ctrl.Bind.TryGetValue("reloadOnExternalEdit", out rawFlag) && rawFlag is bool && !(bool)rawFlag)
                {
                    string file = StrProp(ctrl.Bind, "file", null);
                    if (!string.IsNullOrEmpty(file))
                    {
                        string baseDirKind = StrProp(ctrl.Bind, "base", "game_dir");
                        try
                        {
                            string root = ResolveBaseDir(baseDirKind);
                            disabled.Add(ManifestLoader.ResolveSafePath(root, file, "bind.file"));
                        }
                        catch (ManifestException) { }
                    }
                }
            }
            return disabled;
        }

        public bool ReloadExternalEdits()
        {
            var disabled = ExternalReloadDisabledPaths();
            bool changed = false;
            foreach (var kv in _iniDrivers)
            {
                if (disabled.Contains(kv.Key)) continue;
                if (kv.Value.ReloadIfModified()) changed = true;
            }
            return changed;
        }

        static string StrProp(IDictionary<string, object> d, string key, string fallback = "")
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is string ? (string)v : fallback;
        }

        static bool BoolProp(IDictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && (v is bool) && (bool)v;
        }

        static double ScaleProp(IDictionary<string, object> d)
        {
            object v;
            return d != null && d.TryGetValue("scale", out v) && MiniJson.IsNumber(v)
                ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 1.0;
        }

        bool _detectedControllerConnected;
        string _detectedControllerStyle = "none";
        string _detectedControllerName = "";

        public bool SetDetectedController(bool connected, string style = "none", string deviceName = "")
        {
            string normStyle = connected ? (string.IsNullOrEmpty(style) ? "none" : style.Trim().ToLowerInvariant()) : "none";
            string normName = connected ? (deviceName ?? "").Trim() : "";
            bool changed = _detectedControllerConnected != connected
                || !string.Equals(_detectedControllerStyle, normStyle, StringComparison.Ordinal)
                || !string.Equals(_detectedControllerName, normName, StringComparison.Ordinal);
            _detectedControllerConnected = connected;
            _detectedControllerStyle = normStyle;
            _detectedControllerName = normName;
            return changed;
        }

        public Dictionary<string, object> BuildControllerContext()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "connected", _detectedControllerConnected },
                { "family", _detectedControllerStyle },
                { "deviceName", _detectedControllerName },
                { "activePromptStyle", ActivePromptStyle() },
            };
        }

        public string ControllerStatusText()
        {
            if (!_detectedControllerConnected)
                return ManifestLoader.UiText(Manifest.UiStrings, "ui.controller.detected_none");
            string baseText;
            if (!string.IsNullOrEmpty(_detectedControllerName))
                baseText = _detectedControllerName;
            else if (_detectedControllerStyle == "nintendo")
                baseText = ManifestLoader.UiText(Manifest.UiStrings, "ui.controller.detected_nintendo");
            else if (_detectedControllerStyle == "playstation")
                baseText = ManifestLoader.UiText(Manifest.UiStrings, "ui.controller.detected_playstation");
            else
                baseText = ManifestLoader.UiText(Manifest.UiStrings, "ui.controller.detected_xbox");
            var supported = Manifest.SupportedControllerTypes;
            if ((_detectedControllerStyle == "xbox" || _detectedControllerStyle == "playstation" || _detectedControllerStyle == "nintendo")
                && supported != null && !supported.Contains(_detectedControllerStyle))
            {
                return ManifestLoader.UiText(
                    Manifest.UiStrings,
                    "ui.controller.detected_unsupported_suffix",
                    new KeyValuePair<string, string>("status", baseText));
            }
            return baseText;
        }

        public List<string> ResolveDiagramSupportedTypes(ControlSpec ctrl)
        {
            if (ctrl != null && ctrl.SupportedTypes != null && ctrl.SupportedTypes.Count > 0)
                return ctrl.SupportedTypes;
            if (Manifest.SupportedControllerTypes != null && Manifest.SupportedControllerTypes.Count > 0)
                return Manifest.SupportedControllerTypes;
            return new List<string> { "xbox", "playstation" };
        }

        public string ResolveDiagramLayout(ControlSpec ctrl, string detectedStyle = null)
        {
            var supported = ResolveDiagramSupportedTypes(ctrl);
            if (ctrl != null && !string.IsNullOrEmpty(ctrl.BindingControlId))
            {
                string sv = (Convert.ToString(GetValue(ctrl.BindingControlId), CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                if (supported.Contains(sv)) return sv;
            }
            string det = (detectedStyle ?? _detectedControllerStyle ?? "").Trim().ToLowerInvariant();
            if (supported.Contains(det)) return det;
            if (!string.IsNullOrEmpty(Manifest.ControllerDefaultLayout) && supported.Contains(Manifest.ControllerDefaultLayout))
                return Manifest.ControllerDefaultLayout;
            return supported.Count > 0 ? supported[0] : "xbox";
        }

        public string ActivePromptStyle(string promptControlId = null)
        {
            ControlSpec ctrl = null;
            if (!string.IsNullOrEmpty(promptControlId))
                Manifest.ControlsById.TryGetValue(promptControlId, out ctrl);
            if (ctrl == null)
                Manifest.ControlsById.TryGetValue("prompt_icons", out ctrl);
            if (ctrl != null)
            {
                string sv = (Convert.ToString(GetValue(ctrl.Id), CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                if (sv == "xbox" || sv == "playstation" || sv == "nintendo") return sv;
            }
            if (_detectedControllerStyle == "xbox" || _detectedControllerStyle == "playstation" || _detectedControllerStyle == "nintendo")
                return _detectedControllerStyle;
            if (Manifest.ControllerDefaultLayout == "xbox" || Manifest.ControllerDefaultLayout == "playstation" || Manifest.ControllerDefaultLayout == "nintendo")
                return Manifest.ControllerDefaultLayout;
            return Manifest.SupportedControllerTypes != null && Manifest.SupportedControllerTypes.Count > 0
                ? Manifest.SupportedControllerTypes[0] : "xbox";
        }

        private string ResolveControlDisplayLabel(string controlId)
        {
            if (string.IsNullOrEmpty(controlId)) return "";
            ControlSpec ctrl;
            if (!Manifest.ControlsById.TryGetValue(controlId, out ctrl) || ctrl == null) return "";
            object val = GetValue(controlId);
            if (val == null) return "";
            var choices = ResolveChoices(ctrl);
            if (choices != null)
            {
                foreach (var opt in choices)
                {
                    if (MiniJson.ValuesEqual(opt.Value, val))
                        return opt.Label ?? "";
                }
            }
            if (val is bool) return ((bool)val) ? "true" : "false";
            return Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";
        }

        public Dictionary<string, string> ResolveDiagramCallouts(ControlSpec ctrl)
        {
            var output = new Dictionary<string, string>(StringComparer.Ordinal);
            if (ctrl == null) return output;
            if (ctrl.Callouts != null)
            {
                foreach (var kv in ctrl.Callouts)
                    output[kv.Key] = kv.Value;
            }
            var byBtn = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(ctrl.RebindControlId))
            {
                ControlSpec rbCtrl;
                if (Manifest.ControlsById.TryGetValue(ctrl.RebindControlId, out rbCtrl) && rbCtrl.Type == "rebind_table")
                {
                    var bindings = InputNames.NormalizeBindingsMap(GetValue(rbCtrl.Id), rbCtrl.Actions);
                    if (rbCtrl.Actions != null)
                    {
                        foreach (var act in rbCtrl.Actions)
                        {
                            Dictionary<string, string> slots;
                            string padInput;
                            if (bindings.TryGetValue(act.Id, out slots) && slots.TryGetValue("gamepad", out padInput) && !string.IsNullOrEmpty(padInput))
                            {
                                List<string> labels;
                                if (!byBtn.TryGetValue(padInput, out labels))
                                {
                                    labels = new List<string>();
                                    byBtn[padInput] = labels;
                                }
                                labels.Add(act.Label);
                            }
                        }
                    }
                }
            }
            Func<string, string> joined = btn =>
            {
                List<string> ls;
                return byBtn.TryGetValue(btn, out ls) && ls.Count > 0 ? string.Join(" / ", ls.ToArray()) : "";
            };
            var direct = new[]
            {
                new[] { "L2", "GamepadL2" }, new[] { "L1", "GamepadL1" }, new[] { "View", "GamepadSelect" },
                new[] { "R2", "GamepadR2" }, new[] { "R1", "GamepadR1" }, new[] { "Menu", "GamepadStart" },
            };
            var stickPairs = new[] { new[] { "LeftStick", "GamepadL3" }, new[] { "RightStick", "GamepadR3" } };
            var faceBtns = new[] { "GamepadNorth", "GamepadWest", "GamepadSouth", "GamepadEast" };
            var dpadBtns = new[] { "GamepadDpadUp", "GamepadDpadDown", "GamepadDpadLeft", "GamepadDpadRight" };

            if (byBtn.Count > 0)
            {
                foreach (var pair in direct)
                {
                    string val = joined(pair[1]);
                    if (!string.IsNullOrEmpty(val)) output[pair[0]] = val;
                }
                foreach (var pair in stickPairs)
                {
                    string val = joined(pair[1]);
                    if (!string.IsNullOrEmpty(val))
                    {
                        string existing;
                        output.TryGetValue(pair[0], out existing);
                        existing = (existing ?? "").Trim();
                        if (!string.IsNullOrEmpty(existing) && existing.IndexOf(val, StringComparison.Ordinal) < 0)
                            output[pair[0]] = existing + " \u00b7 " + val;
                        else if (string.IsNullOrEmpty(existing))
                            output[pair[0]] = val;
                    }
                }
                var faceParts = new List<string>();
                foreach (var b in faceBtns)
                {
                    string v = joined(b);
                    if (!string.IsNullOrEmpty(v)) faceParts.Add(v);
                }
                if (faceParts.Count > 0) output["Face"] = string.Join(" \u00b7 ", faceParts.ToArray());
                var dpadParts = new List<string>();
                foreach (var b in dpadBtns)
                {
                    string v = joined(b);
                    if (!string.IsNullOrEmpty(v)) dpadParts.Add(v);
                }
                if (dpadParts.Count > 0) output["Dpad"] = string.Join(" / ", dpadParts.ToArray());
            }

            if (ctrl.SlotControls != null && ctrl.SlotControls.Count > 0)
            {
                var slotByBtn = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in ctrl.SlotControls)
                {
                    string label = ResolveControlDisplayLabel(kv.Value);
                    if (!string.IsNullOrEmpty(label))
                        slotByBtn[kv.Key] = label;
                }
                foreach (var pair in direct)
                {
                    string val;
                    if (slotByBtn.TryGetValue(pair[1], out val) && !string.IsNullOrEmpty(val))
                        output[pair[0]] = val;
                }
                foreach (var pair in stickPairs)
                {
                    string val;
                    if (slotByBtn.TryGetValue(pair[1], out val) && !string.IsNullOrEmpty(val))
                    {
                        string existing;
                        output.TryGetValue(pair[0], out existing);
                        existing = (existing ?? "").Trim();
                        if (!string.IsNullOrEmpty(existing) && existing.IndexOf(val, StringComparison.Ordinal) < 0)
                            output[pair[0]] = existing + " \u00b7 " + val;
                        else if (string.IsNullOrEmpty(existing))
                            output[pair[0]] = val;
                    }
                }
                bool anyFace = false;
                foreach (var b in faceBtns) { if (slotByBtn.ContainsKey(b)) { anyFace = true; break; } }
                if (anyFace)
                {
                    var faceParts = new List<string>();
                    foreach (var b in faceBtns)
                    {
                        string sv;
                        string v = slotByBtn.TryGetValue(b, out sv) && !string.IsNullOrEmpty(sv) ? sv : joined(b);
                        if (!string.IsNullOrEmpty(v)) faceParts.Add(v);
                    }
                    if (faceParts.Count > 0) output["Face"] = string.Join(" \u00b7 ", faceParts.ToArray());
                }
                bool anyDpad = false;
                foreach (var b in dpadBtns) { if (slotByBtn.ContainsKey(b)) { anyDpad = true; break; } }
                if (anyDpad)
                {
                    var dpadParts = new List<string>();
                    foreach (var b in dpadBtns)
                    {
                        string sv;
                        string v = slotByBtn.TryGetValue(b, out sv) && !string.IsNullOrEmpty(sv) ? sv : joined(b);
                        if (!string.IsNullOrEmpty(v)) dpadParts.Add(v);
                    }
                    if (dpadParts.Count > 0) output["Dpad"] = string.Join(" / ", dpadParts.ToArray());
                }
            }
            return output;
        }

        public List<string> ResolveDiagramExtraHints(ControlSpec ctrl, string layout)
        {
            var hints = new List<string>();
            if (ctrl == null || ctrl.ExtraHints == null || ctrl.ExtraHints.Count == 0) return hints;
            string normLayout = (layout ?? "").Trim().ToLowerInvariant();
            foreach (var spec in ctrl.ExtraHints)
            {
                if (spec == null) continue;
                if (spec.Layouts != null && spec.Layouts.Count > 0 && !spec.Layouts.Contains(normLayout))
                    continue;
                if (spec.VisibleWhen != null && !IsVisible(spec.VisibleWhen))
                    continue;
                string text = spec.Template ?? "";
                if (spec.Vars != null)
                {
                    foreach (var kv in spec.Vars)
                        text = text.Replace("{" + kv.Key + "}", ResolveControlDisplayLabel(kv.Value));
                }
                if (!string.IsNullOrEmpty(text.Trim()))
                    hints.Add(text);
            }
            return hints;
        }

        public object GetValue(string controlId)
        {
            ControlSpec ctrl;
            if (!Manifest.ControlsById.TryGetValue(controlId, out ctrl)) return null;
            if (ctrl.Bind == null)
            {
                if (controlId == "appearance") return State.Appearance;
                if (controlId == "language") return State.Language;
                if (controlId == "update_channel") return State.UpdateChannel;
                if (controlId == "check_updates_on_start") return State.CheckUpdatesOnStart;
                if (ctrl.Type == "info_row" && controlId == "controller_status") return ControllerStatusText();
                object mv;
                return _memory.TryGetValue(controlId, out mv) ? MiniJson.DeepClone(mv) : MiniJson.DeepClone(ctrl.DefaultValue);
            }
            string driver = StrProp(ctrl.Bind, "driver");
            if (driver == "adapter")
            {
                string storage = StrProp(ctrl.Bind, "storage", "memory");
                string settingKey = StrProp(ctrl.Bind, "settingKey", controlId);
                if (ctrl.Type != "secret" && storage == "launcher_json")
                    return JsonStore.Get(settingKey, ctrl.DefaultValue);
                object av;
                return _memory.TryGetValue(controlId, out av) ? MiniJson.DeepClone(av) : MiniJson.DeepClone(ctrl.DefaultValue);
            }
            if (ctrl.Type == "secret")
            {
                object sv;
                return _memory.TryGetValue(controlId, out sv) ? MiniJson.DeepClone(sv) : MiniJson.DeepClone(ctrl.DefaultValue);
            }
            if (driver == "launcher_json")
                return JsonStore.Get(StrProp(ctrl.Bind, "key"), ctrl.DefaultValue);
            if (driver == "launch_plan")
            {
                if (!BoolProp(ctrl.Bind, "ephemeral"))
                    return JsonStore.Get("launch_plan." + controlId, ctrl.DefaultValue);
                object lpv;
                return _memory.TryGetValue(controlId, out lpv) ? MiniJson.DeepClone(lpv) : MiniJson.DeepClone(ctrl.DefaultValue);
            }
            if (driver == "ini")
            {
                var ini = IniFor(StrProp(ctrl.Bind, "file"), StrProp(ctrl.Bind, "base", "game_dir"));
                return ini.GetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind), ctrl.DefaultValue, BoolProp(ctrl.Bind, "invert"));
            }
            if (driver == "registry")
            {
                return RegistryStore.GetTyped(
                    StrProp(ctrl.Bind, "hive", "HKCU"),
                    StrProp(ctrl.Bind, "view", "default"),
                    StrProp(ctrl.Bind, "key"),
                    StrProp(ctrl.Bind, "value"),
                    StrProp(ctrl.Bind, "valueType", "string"),
                    ctrl.DefaultValue);
            }
            object mem;
            return _memory.TryGetValue(controlId, out mem) ? MiniJson.DeepClone(mem) : MiniJson.DeepClone(ctrl.DefaultValue);
        }

        public void SetValue(string controlId, object value, bool save = true, GameAdapterRunner adapterRunner = null)
        {
            ControlSpec ctrl;
            if (!Manifest.ControlsById.TryGetValue(controlId, out ctrl))
                throw new KeyNotFoundException("Unknown control id: " + controlId);
            if (ctrl.Bind == null)
            {
                if (controlId == "appearance")
                {
                    State.SetAppearance(value as string ?? "system", save);
                    return;
                }
                if (controlId == "language")
                {
                    State.SetLanguage(value as string ?? "auto", save);
                    return;
                }
                if (controlId == "update_channel")
                {
                    State.SetUpdateChannel(value as string ?? "stable", save);
                    return;
                }
                if (controlId == "check_updates_on_start")
                {
                    State.SetCheckUpdatesOnStart(value is bool ? (bool)value : true, save);
                    return;
                }
                _memory[controlId] = MiniJson.DeepClone(value);
                return;
            }
            string driver = StrProp(ctrl.Bind, "driver");
            if (driver == "adapter")
            {
                string storage = StrProp(ctrl.Bind, "storage", "memory");
                string settingKey = StrProp(ctrl.Bind, "settingKey", controlId);
                bool useJson = ctrl.Type != "secret" && storage == "launcher_json";
                bool hadPrev;
                object prevVal = null;
                if (useJson)
                {
                    hadPrev = JsonStore.Data.TryGetValue(settingKey, out prevVal);
                    if (hadPrev) prevVal = MiniJson.DeepClone(prevVal);
                    JsonStore.Set(settingKey, value, false);
                    if (save) JsonStore.Save();
                }
                else
                {
                    hadPrev = _memory.TryGetValue(controlId, out prevVal);
                    if (hadPrev) prevVal = MiniJson.DeepClone(prevVal);
                    _memory[controlId] = MiniJson.DeepClone(value);
                }
                var runner = adapterRunner ?? AdapterRunner;
                if (runner != null)
                {
                    Action rollback = () =>
                    {
                        if (useJson)
                        {
                            if (hadPrev) JsonStore.Set(settingKey, prevVal, false);
                            else JsonStore.Data.Remove(settingKey);
                            if (save) JsonStore.Save();
                        }
                        else
                        {
                            if (hadPrev) _memory[controlId] = prevVal;
                            else _memory.Remove(controlId);
                        }
                    };
                    var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "settingKey", settingKey },
                        { "value", value },
                        { "controller", BuildControllerContext() },
                    };
                    AdapterResult res;
                    try
                    {
                        res = runner.Invoke("on_setting_changed", GameDir, DataDir, AllSettingsSnapshot(false), payload, CollectSecretValues(), null);
                    }
                    catch
                    {
                        rollback();
                        throw;
                    }
                    if (!res.Ok)
                    {
                        rollback();
                        throw new InvalidOperationException(res.ErrorMessage ?? "on_setting_changed failed");
                    }
                    if (res.Result != null && BoolProp(res.Result, "refreshSettings"))
                        ReloadAllStores();
                }
                return;
            }
            if (ctrl.Type == "secret")
            {
                _memory[controlId] = MiniJson.DeepClone(value);
                return;
            }
            if (driver == "launcher_json")
            {
                bool eph = BoolProp(ctrl.Bind, "ephemeral");
                JsonStore.Set(StrProp(ctrl.Bind, "key"), value, eph);
                if (save && !eph) JsonStore.Save();
            }
            else if (driver == "launch_plan")
            {
                bool eph = BoolProp(ctrl.Bind, "ephemeral");
                if (eph)
                {
                    _memory[controlId] = MiniJson.DeepClone(value);
                }
                else
                {
                    JsonStore.Set("launch_plan." + controlId, value, false);
                    if (save) JsonStore.Save();
                }
            }
            else if (driver == "ini")
            {
                var ini = IniFor(StrProp(ctrl.Bind, "file"), StrProp(ctrl.Bind, "base", "game_dir"));
                ini.SetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), value, StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind), BoolProp(ctrl.Bind, "invert"));
                if (save) ini.Save();
            }
            else if (driver == "registry")
            {
                RegistryStore.SetTyped(
                    StrProp(ctrl.Bind, "hive", "HKCU"),
                    StrProp(ctrl.Bind, "view", "default"),
                    StrProp(ctrl.Bind, "key"),
                    StrProp(ctrl.Bind, "value"),
                    value,
                    StrProp(ctrl.Bind, "valueType", "string"));
                if (save) RegistryStore.Save();
            }
            else
            {
                _memory[controlId] = MiniJson.DeepClone(value);
            }
        }

        public bool IsVisible(IDictionary<string, object> pred)
        {
            return ManifestLoader.EvaluatePredicate(pred, GetValue, Manifest.CapabilityEnabled);
        }

        public bool IsControlEnabled(ControlSpec ctrl)
        {
            return ManifestLoader.EvaluatePredicate(ctrl.EnabledWhen, GetValue, Manifest.CapabilityEnabled);
        }

        IDictionary<string, object> SimpleModeCap()
        {
            object raw;
            if (Manifest.Capabilities != null && Manifest.Capabilities.TryGetValue("simpleMode", out raw) && raw is IDictionary<string, object>)
                return (IDictionary<string, object>)raw;
            return null;
        }

        public bool SimpleModeSupported
        {
            get
            {
                var cap = SimpleModeCap();
                object en;
                return cap != null && cap.TryGetValue("enabled", out en) && en is bool && (bool)en;
            }
        }

        public bool GetSimpleMode()
        {
            if (!SimpleModeSupported) return false;
            var cap = SimpleModeCap();
            bool def = false;
            object d;
            if (cap != null && cap.TryGetValue("default", out d) && d is bool) def = (bool)d;
            object val = JsonStore.Get("ui.simpleMode", def);
            return val is bool ? (bool)val : def;
        }

        public void SetSimpleMode(bool enabled, bool save = true)
        {
            JsonStore.Set("ui.simpleMode", enabled, false);
            if (save) JsonStore.Save();
        }

        bool IsIdInSimpleModeList(string fieldName, string id)
        {
            if (!GetSimpleMode() || string.IsNullOrEmpty(id)) return false;
            var cap = SimpleModeCap();
            object raw;
            if (cap != null && cap.TryGetValue(fieldName, out raw) && raw is IList<object>)
            {
                foreach (var item in (IList<object>)raw)
                {
                    if (item is string && string.Equals((string)item, id, StringComparison.Ordinal))
                        return true;
                }
            }
            return false;
        }

        public bool IsTabHiddenBySimpleMode(string tabId)
        {
            return IsIdInSimpleModeList("hiddenTabs", tabId);
        }

        public bool IsControlHiddenBySimpleMode(string controlId)
        {
            return IsIdInSimpleModeList("hiddenControls", controlId);
        }

        public object EffectiveHostingRuleDefault(HostingRuleSpec rule, string modeId)
        {
            if (rule.ModeDefaults != null && rule.ModeDefaults.Count > 0)
            {
                object mdVal;
                if (rule.ModeDefaults.TryGetValue(modeId ?? "", out mdVal)) return MiniJson.DeepClone(mdVal);
                if (rule.ModeDefaults.TryGetValue("*", out mdVal)) return MiniJson.DeepClone(mdVal);
            }
            return MiniJson.DeepClone(rule.DefaultValue);
        }

        public string GetHostingMode()
        {
            var hosting = Manifest.Hosting;
            if (hosting == null || hosting.Modes.Count == 0) return "";
            string defMode = hosting.Modes[0].Id;
            string val = JsonStore.Get("hosting.mode", defMode) as string;
            if (!string.IsNullOrEmpty(val))
            {
                foreach (var m in hosting.Modes)
                    if (string.Equals(m.Id, val, StringComparison.Ordinal)) return val;
            }
            return defMode;
        }

        public void SetHostingMode(string modeId, bool save = true)
        {
            string oldMode = GetHostingMode();
            string newMode = modeId ?? "";
            var hosting = Manifest.Hosting;
            if (hosting != null && !string.Equals(oldMode, newMode, StringComparison.Ordinal))
            {
                foreach (var rule in hosting.Rules)
                {
                    if (rule.ModeDefaults == null || rule.ModeDefaults.Count == 0) continue;
                    object oldDef = EffectiveHostingRuleDefault(rule, oldMode);
                    object newDef = EffectiveHostingRuleDefault(rule, newMode);
                    string rk = "hosting.rule." + rule.Key;
                    object existing;
                    if (!JsonStore.Data.TryGetValue(rk, out existing) || MiniJson.ValuesEqual(existing, oldDef))
                        JsonStore.Set(rk, newDef, false);
                }
            }
            JsonStore.Set("hosting.mode", newMode, false);
            if (save) JsonStore.Save();
        }

        public string GetHostingWorld()
        {
            var hosting = Manifest.Hosting;
            if (hosting == null || hosting.Worlds.Count == 0) return "";
            string defWorld = hosting.Worlds[0].Id;
            string val = JsonStore.Get("hosting.world", defWorld) as string;
            if (!string.IsNullOrEmpty(val))
            {
                foreach (var w in hosting.Worlds)
                    if (string.Equals(w.Id, val, StringComparison.Ordinal)) return val;
            }
            return defWorld;
        }

        public void SetHostingWorld(string worldId, bool save = true)
        {
            JsonStore.Set("hosting.world", worldId ?? "", false);
            if (save) JsonStore.Save();
        }

        public object GetHostingRule(string ruleKey)
        {
            object defVal = null;
            if (Manifest.Hosting != null)
            {
                string activeMode = GetHostingMode();
                foreach (var r in Manifest.Hosting.Rules)
                {
                    if (string.Equals(r.Key, ruleKey, StringComparison.Ordinal))
                    {
                        defVal = EffectiveHostingRuleDefault(r, activeMode);
                        break;
                    }
                }
            }
            return JsonStore.Get("hosting.rule." + ruleKey, defVal);
        }

        public void SetHostingRule(string ruleKey, object value, bool save = true)
        {
            JsonStore.Set("hosting.rule." + ruleKey, value, false);
            if (save) JsonStore.Save();
        }

        public string GetHostingRoomName()
        {
            return JsonStore.Get("hosting.room_name", "") as string ?? "";
        }

        public void SetHostingRoomName(string value, bool save = true)
        {
            string s = value ?? "";
            if (s.Length > 64) s = s.Substring(0, 64);
            JsonStore.Set("hosting.room_name", s, false);
            if (save) JsonStore.Save();
        }

        public string GetHostingVisibility()
        {
            string v = JsonStore.Get("hosting.visibility", "anyone") as string ?? "anyone";
            return (v == "anyone" || v == "friends" || v == "local") ? v : "anyone";
        }

        public void SetHostingVisibility(string value, bool save = true)
        {
            string v = (value == "anyone" || value == "friends" || value == "local") ? value : "anyone";
            JsonStore.Set("hosting.visibility", v, false);
            if (save) JsonStore.Save();
        }

        public int GetHostingPort()
        {
            int defPort = Manifest.Hosting != null && Manifest.Hosting.SessionFields != null ? Manifest.Hosting.SessionFields.DefaultPort : 27777;
            object val = JsonStore.Get("hosting.port", defPort);
            if (MiniJson.IsNumber(val) && !(val is bool))
            {
                double d = Convert.ToDouble(val, CultureInfo.InvariantCulture);
                if (!double.IsNaN(d) && !double.IsInfinity(d) && d >= 1 && d <= 65535)
                    return (int)Math.Round(d);
            }
            return defPort;
        }

        public void SetHostingPort(int value, bool save = true)
        {
            int p = Math.Max(1, Math.Min(65535, value));
            JsonStore.Set("hosting.port", p, false);
            if (save) JsonStore.Save();
        }

        public string GetHostingSaveSlot()
        {
            return JsonStore.Get("hosting.save_slot", "") as string ?? "";
        }

        public void SetHostingSaveSlot(string value, bool save = true)
        {
            string s = value ?? "";
            if (s.Length > 32) s = s.Substring(0, 32);
            JsonStore.Set("hosting.save_slot", s, false);
            if (save) JsonStore.Save();
        }

        public string GetHostingRoomCode()
        {
            object val;
            return _memory.TryGetValue("hosting_room_code", out val) ? (val as string ?? "") : "";
        }

        public void SetHostingRoomCode(string value)
        {
            string s = value ?? "";
            if (s.Length > 32) s = s.Substring(0, 32);
            _memory["hosting_room_code"] = s;
        }

        public string GetHostingPassword()
        {
            object val;
            return _memory.TryGetValue("hosting_password", out val) ? (val as string ?? "") : "";
        }

        public void SetHostingPassword(string value)
        {
            string s = value ?? "";
            if (s.Length > 64) s = s.Substring(0, 64);
            _memory["hosting_password"] = s;
        }

        public bool RestoreHostingDefaults(bool save = true)
        {
            var hosting = Manifest.Hosting;
            if (hosting == null) return false;
            string defMode = hosting.Modes.Count > 0 ? hosting.Modes[0].Id : "";
            int defPort = hosting.SessionFields != null ? hosting.SessionFields.DefaultPort : 27777;
            if (hosting.Modes.Count > 0) JsonStore.Set("hosting.mode", defMode, false);
            if (hosting.Worlds.Count > 0) JsonStore.Set("hosting.world", hosting.Worlds[0].Id, false);
            JsonStore.Set("hosting.room_name", "", false);
            JsonStore.Set("hosting.visibility", "anyone", false);
            JsonStore.Set("hosting.port", defPort, false);
            JsonStore.Set("hosting.save_slot", "", false);
            _memory.Remove("hosting_room_code");
            _memory.Remove("hosting_password");
            foreach (var r in hosting.Rules)
                JsonStore.Set("hosting.rule." + r.Key, EffectiveHostingRuleDefault(r, defMode), false);
            if (save) JsonStore.Save();
            return true;
        }

        public bool RestoreTabDefaults(string tabId, bool save = true)
        {
            var tab = Manifest.TabById(tabId);
            if (tab == null || !tab.RestoreDefaults) return false;
            if (tab.Kind == "hosting" || tab.Kind == "multiplayer") return RestoreHostingDefaults(save);
            bool touchedJson = false;
            bool touchedReg = false;
            var touchedIni = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sec in tab.Sections)
            {
                foreach (var ctrl in sec.Controls)
                {
                    if (!ctrl.HasDefault && ctrl.Type != "text" && ctrl.Type != "secret" && ctrl.Type != "ordered_list" && ctrl.Type != "rebind_table" && ctrl.Type != "controller_diagram")
                        continue;
                    if (ctrl.Type == "action_row" || ctrl.Type == "info_row" || ctrl.Type == "subtitle_preview" || ctrl.Type == "radial_wheel_preview") continue;
                    object defVal = ctrl.DefaultValue;
                    if (ctrl.Type == "rebind_table" && ctrl.Actions != null && ctrl.Actions.Count > 0)
                    {
                        var rawMap = InputNames.DefaultBindingsMap(ctrl.Actions);
                        var boxed = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var kv in rawMap)
                        {
                            var sub = new Dictionary<string, object>(StringComparer.Ordinal);
                            foreach (var skv in kv.Value) sub[skv.Key] = skv.Value;
                            boxed[kv.Key] = sub;
                        }
                        defVal = boxed;
                    }
                    if (ctrl.Bind == null)
                    {
                        if (ctrl.Id == "appearance") State.SetAppearance(defVal as string ?? "system", save);
                        else if (ctrl.Id == "language") State.SetLanguage(defVal as string ?? "auto", save);
                        else if (ctrl.Id == "update_channel")
                        {
                            var fallbackChannel = LauncherState.DefaultUpdateChannel(Manifest.ProductVersion);
                            var targetChannel = defVal as string;
                            if (string.IsNullOrEmpty(targetChannel) || (targetChannel == "stable" && fallbackChannel == "prerelease"))
                                targetChannel = fallbackChannel;
                            State.SetUpdateChannel(targetChannel, save);
                        }
                        else if (ctrl.Id == "check_updates_on_start") State.SetCheckUpdatesOnStart(defVal is bool ? (bool)defVal : true, save);
                        else _memory[ctrl.Id] = MiniJson.DeepClone(defVal);
                        continue;
                    }
                    if (ctrl.Type == "secret")
                    {
                        _memory[ctrl.Id] = MiniJson.DeepClone(defVal);
                        continue;
                    }
                    string driver = StrProp(ctrl.Bind, "driver");
                    if (driver == "adapter")
                    {
                        string storage = StrProp(ctrl.Bind, "storage", "memory");
                        string settingKey = StrProp(ctrl.Bind, "settingKey", ctrl.Id);
                        object prev = GetValue(ctrl.Id);
                        if (storage == "launcher_json")
                        {
                            JsonStore.Set(settingKey, defVal, false);
                            touchedJson = true;
                        }
                        else
                        {
                            _memory[ctrl.Id] = MiniJson.DeepClone(defVal);
                        }
                        if (AdapterRunner != null)
                        {
                            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "settingKey", settingKey },
                                { "value", defVal },
                                { "controller", BuildControllerContext() },
                            };
                            var res = AdapterRunner.Invoke("on_setting_changed", GameDir, DataDir, AllSettingsSnapshot(false), payload, CollectSecretValues(), null);
                            if (!res.Ok)
                            {
                                if (storage == "launcher_json") JsonStore.Set(settingKey, prev, false);
                                else _memory[ctrl.Id] = MiniJson.DeepClone(prev);
                                throw new InvalidOperationException(res.ErrorMessage ?? "on_setting_changed failed for " + ctrl.Id);
                            }
                        }
                    }
                    else if (driver == "launcher_json")
                    {
                        bool eph = BoolProp(ctrl.Bind, "ephemeral");
                        JsonStore.Set(StrProp(ctrl.Bind, "key"), defVal, eph);
                        if (!eph) touchedJson = true;
                    }
                    else if (driver == "launch_plan")
                    {
                        if (BoolProp(ctrl.Bind, "ephemeral"))
                        {
                            _memory[ctrl.Id] = MiniJson.DeepClone(defVal);
                        }
                        else
                        {
                            JsonStore.Set("launch_plan." + ctrl.Id, defVal, false);
                            touchedJson = true;
                        }
                    }
                    else if (driver == "ini")
                    {
                        var ini = IniFor(StrProp(ctrl.Bind, "file"), StrProp(ctrl.Bind, "base", "game_dir"));
                        ini.SetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), defVal, StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind), BoolProp(ctrl.Bind, "invert"));
                        touchedIni.Add(ini.FilePath);
                    }
                    else if (driver == "registry")
                    {
                        RegistryStore.SetTyped(
                            StrProp(ctrl.Bind, "hive", "HKCU"),
                            StrProp(ctrl.Bind, "view", "default"),
                            StrProp(ctrl.Bind, "key"),
                            StrProp(ctrl.Bind, "value"),
                            defVal,
                            StrProp(ctrl.Bind, "valueType", "string"));
                        touchedReg = true;
                    }
                    else
                    {
                        _memory[ctrl.Id] = MiniJson.DeepClone(defVal);
                    }
                }
            }
            if (save)
            {
                if (touchedJson) JsonStore.Save();
                if (touchedReg) RegistryStore.Save();
                foreach (var p in touchedIni) _iniDrivers[p].Save();
            }
            return true;
        }

        public Dictionary<string, object> AllSettingsSnapshot(bool includeSecrets = false)
        {
            var snap = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in Manifest.ControlsById)
            {
                if (kv.Value.Type == "secret" && !includeSecrets) continue;
                if (kv.Value.Type == "action_row" || kv.Value.Type == "info_row" || kv.Value.Type == "subtitle_preview" || kv.Value.Type == "radial_wheel_preview") continue;
                snap[kv.Key] = GetValue(kv.Key);
            }
            return snap;
        }

        public Dictionary<string, string> CollectSecretMap()
        {
            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in Manifest.ControlsById)
            {
                if (kv.Value.Type == "secret")
                {
                    var s = GetValue(kv.Key) as string;
                    if (!string.IsNullOrEmpty(s)) secrets[kv.Key] = s;
                }
            }
            foreach (var hk in new[] { "hosting_room_code", "hosting_password" })
            {
                object hv;
                if (_memory.TryGetValue(hk, out hv) && hv is string && !string.IsNullOrEmpty((string)hv))
                    secrets[hk] = (string)hv;
            }
            return secrets;
        }

        public List<string> CollectSecretValues()
        {
            return new List<string>(CollectSecretMap().Values);
        }

        public Dictionary<string, object> BuildHostingContext()
        {
            var hosting = Manifest.Hosting;
            if (hosting == null) return null;
            string mode = GetHostingMode();
            string world = GetHostingWorld();
            var rules = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var rule in hosting.Rules)
            {
                if (rule.Modes != null && rule.Modes.Count > 0 && !rule.Modes.Contains(mode)) continue;
                rules[rule.Key] = GetHostingRule(rule.Key);
            }
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "mode", mode },
                { "world", world },
                { "roomName", GetHostingRoomName() },
                { "visibility", GetHostingVisibility() },
                { "port", GetHostingPort() },
                { "saveSlot", GetHostingSaveSlot() },
                { "rules", rules },
            };
        }

        public string GetPsyNetServerOverride()
        {
            var val = JsonStore.Get("psynet.listingServer", "") as string;
            return val != null ? val.Trim() : "";
        }

        public bool SetPsyNetServerOverride(string raw, bool save = true)
        {
            string text = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(text))
            {
                JsonStore.Set("psynet.listingServer", "", false);
                if (save) JsonStore.Save();
                return true;
            }
            string host;
            int port;
            if (!PsyNetClient.TryParseHostPort(text, out host, out port))
                return false;
            string formatted = host.IndexOf(':') >= 0
                ? ("[" + host + "]:" + port.ToString(CultureInfo.InvariantCulture))
                : (host + ":" + port.ToString(CultureInfo.InvariantCulture));
            JsonStore.Set("psynet.listingServer", formatted, false);
            if (save) JsonStore.Save();
            return true;
        }

        public Dictionary<string, object> BuildLaunchSessionPayload(
            string launchMode = "default",
            IDictionary<string, object> invite = null,
            PsyNetEndpoint endpoint = null,
            DateTimeOffset? nowUtc = null)
        {
            object mpObj, enObj, gidObj, pvObj;
            if (Manifest.Capabilities == null || !Manifest.Capabilities.TryGetValue("multiplayer", out mpObj))
                return null;
            var mp = mpObj as IDictionary<string, object>;
            if (mp == null || !mp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj)
                return null;
            string role;
            if (launchMode == "multiplayer_host") role = "host";
            else if (launchMode == "multiplayer_join" || invite != null) role = "join";
            else if (launchMode == "multiplayer_menu") role = "menu";
            else return null;
            string gameId = (mp.TryGetValue("psynetGameId", out gidObj) && gidObj is string) ? ((string)gidObj).Trim() : "";
            if (string.IsNullOrEmpty(gameId)) return null;
            long pv = 1;
            if (mp.TryGetValue("protocolVersion", out pvObj) && MiniJson.IsNumber(pvObj))
                pv = Math.Max(1L, Convert.ToInt64(pvObj, CultureInfo.InvariantCulture));
            DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "schemaVersion", 1L },
                { "gameId", gameId },
                { "protocolVersion", pv },
                { "role", role },
                { "createdAtUtc", now.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) },
                { "createdAtUnix", now.ToUnixTimeSeconds() },
                { "ttlSeconds", (long)PsyNetFiles.SessionTtlSeconds },
            };
            if (role != "menu")
            {
                var ep = endpoint ?? PsyNetClient.DiscoverServer(Manifest.Capabilities, DataDir, null, null, GetPsyNetServerOverride());
                string host = "";
                int port = 0;
                if (role == "join" && invite != null)
                {
                    object hObj, pObj;
                    if (invite.TryGetValue("host", out hObj) && hObj is string && invite.TryGetValue("port", out pObj) && MiniJson.IsNumber(pObj))
                    {
                        string h = ((string)hObj).Trim();
                        int p = Convert.ToInt32(pObj, CultureInfo.InvariantCulture);
                        if (!string.IsNullOrEmpty(h) && p >= 1 && p <= 65535)
                        {
                            host = h;
                            port = p;
                        }
                    }
                }
                if (string.IsNullOrEmpty(host) || port <= 0)
                {
                    if (ep != null)
                    {
                        host = ep.Host;
                        port = ep.Port;
                    }
                    else if (role == "host")
                    {
                        int hp = GetHostingPort();
                        host = "127.0.0.1";
                        port = (hp >= 1 && hp <= 65535) ? hp : PsyNetClient.DefaultPort;
                    }
                }
                if (string.IsNullOrEmpty(host) || port < 1 || port > 65535) return null;
                var room = new Dictionary<string, object>(StringComparer.Ordinal);
                string code = "";
                if (role == "join" && invite != null)
                {
                    object cObj;
                    if (invite.TryGetValue("code", out cObj) && cObj is string) code = ((string)cObj).Trim();
                }
                else
                {
                    code = (GetHostingRoomCode() ?? "").Trim();
                }
                if (!string.IsNullOrEmpty(code) && code.Length <= 32)
                    room["code"] = code;
                if (role == "host")
                {
                    string rname = (GetHostingRoomName() ?? "").Trim();
                    if (!string.IsNullOrEmpty(rname))
                        room["name"] = rname.Length > 64 ? rname.Substring(0, 64) : rname;
                    room["public"] = string.Equals(GetHostingVisibility(), "anyone", StringComparison.Ordinal);
                    room["hasPassword"] = !string.IsNullOrEmpty(GetHostingPassword());
                }
                else
                {
                    if (!string.IsNullOrEmpty(GetHostingPassword()))
                        room["hasPassword"] = true;
                    if (invite != null)
                    {
                        object fpObj;
                        if (invite.TryGetValue("fingerprint", out fpObj) && fpObj is string)
                        {
                            string fp = ((string)fpObj).Trim();
                            if (!string.IsNullOrEmpty(fp)) room["fingerprint"] = fp;
                        }
                    }
                }
                payload["server"] = new Dictionary<string, object>(StringComparer.Ordinal) { { "host", host }, { "port", (long)port } };
                payload["room"] = room;
            }
            if (role == "host")
            {
                var hctx = BuildHostingContext();
                if (hctx != null)
                {
                    string mode = StrProp(hctx, "mode", "");
                    if (!string.IsNullOrEmpty(mode))
                    {
                        var safeRules = new Dictionary<string, object>(StringComparer.Ordinal);
                        object rulesObj;
                        if (hctx.TryGetValue("rules", out rulesObj) && rulesObj is IDictionary<string, object>)
                        {
                            foreach (var kv in (IDictionary<string, object>)rulesObj)
                            {
                                var probe = new Dictionary<string, object>(StringComparer.Ordinal) { { kv.Key, kv.Value } };
                                if (!PsyNetFiles.HasSensitiveKey(probe))
                                    safeRules[kv.Key] = kv.Value;
                            }
                        }
                        var hdoc = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "mode", mode },
                            { "world", StrProp(hctx, "world", "") },
                            { "rules", safeRules },
                        };
                        string vis = StrProp(hctx, "visibility", "");
                        if (vis == "anyone" || vis == "friends" || vis == "local")
                            hdoc["visibility"] = vis;
                        int hport = GetHostingPort();
                        if (hport >= 1 && hport <= 65535)
                            hdoc["port"] = (long)hport;
                        string slot = (GetHostingSaveSlot() ?? "").Trim();
                        if (!string.IsNullOrEmpty(slot))
                            hdoc["saveSlot"] = slot.Length > 64 ? slot.Substring(0, 64) : slot;
                        payload["hosting"] = hdoc;
                    }
                }
            }
            return payload;
        }

        public LaunchPlan AssembleLaunchPlan(GameAdapterRunner runner, string launchMode = "default", IDictionary<string, object> invite = null)
        {
            var plan = new LaunchPlan();
            plan.Cwd = GameDir;
            if (runner != null)
            {
                var secretMap = CollectSecretMap();
                var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "launchMode", string.IsNullOrEmpty(launchMode) ? "default" : launchMode },
                    { "controller", BuildControllerContext() },
                };
                if (!string.IsNullOrEmpty(State.PreferredRuntime)) payload["runtime"] = State.PreferredRuntime;
                var hostingCtx = BuildHostingContext();
                if (hostingCtx != null) payload["hosting"] = hostingCtx;
                if (invite != null) payload["invite"] = invite;
                if (secretMap.Count > 0)
                {
                    var secObj = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var kv in secretMap) secObj[kv.Key] = kv.Value;
                    payload["secrets"] = secObj;
                }
                var res = runner.Invoke("build_launch_plan", GameDir, DataDir, AllSettingsSnapshot(false), payload, new List<string>(secretMap.Values), null);
                if (!res.Ok || res.Result == null)
                    throw new InvalidOperationException(res.ErrorMessage ?? "build_launch_plan failed");
                plan.Executable = StrProp(res.Result, "executable");
                object argsObj;
                if (res.Result.TryGetValue("args", out argsObj) && argsObj is IList<object>)
                    foreach (var a in (IList<object>)argsObj) plan.Args.Add(Convert.ToString(a, CultureInfo.InvariantCulture));
                string cwd = StrProp(res.Result, "cwd", null);
                if (!string.IsNullOrEmpty(cwd)) plan.Cwd = cwd;
                object envObj;
                if (res.Result.TryGetValue("env", out envObj) && envObj is IDictionary<string, object>)
                    foreach (var kv in (IDictionary<string, object>)envObj)
                        plan.Env[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                object secretEnvObj;
                if (res.Result.TryGetValue("secretEnv", out secretEnvObj) && secretEnvObj is IDictionary<string, object>)
                    foreach (var kv in (IDictionary<string, object>)secretEnvObj)
                        plan.SecretEnv[kv.Key] = Convert.ToString(kv.Value, CultureInfo.InvariantCulture);
                object unsetEnvObj;
                if (res.Result.TryGetValue("unsetEnv", out unsetEnvObj) && unsetEnvObj is IList<object>)
                {
                    foreach (var u in (IList<object>)unsetEnvObj)
                    {
                        string name = (u as string ?? "").Trim();
                        if (name.Length > 0 && !plan.UnsetEnv.Contains(name))
                            plan.UnsetEnv.Add(name);
                    }
                }
                object gsObj;
                if (res.Result.TryGetValue("gamescope", out gsObj) && gsObj is IDictionary<string, object>)
                    plan.Gamescope = new Dictionary<string, object>((IDictionary<string, object>)gsObj, StringComparer.Ordinal);
                Func<string, string, bool> secretLeaked = (secVal, cand) =>
                {
                    if (cand == null) return false;
                    if (secVal.Length >= 4) return cand.IndexOf(secVal, StringComparison.Ordinal) >= 0;
                    return string.Equals(cand, secVal, StringComparison.Ordinal) || cand.EndsWith("=" + secVal, StringComparison.Ordinal);
                };
                foreach (var secVal in secretMap.Values)
                {
                    if (string.IsNullOrEmpty(secVal)) continue;
                    foreach (var a in plan.Args)
                        if (secretLeaked(secVal, a))
                            throw new InvalidOperationException("Adapter launch plan leaked a secret value into args or env");
                    foreach (var kv in plan.Env)
                        if (secretLeaked(secVal, kv.Value))
                            throw new InvalidOperationException("Adapter launch plan leaked a secret value into args or env");
                    foreach (var u in plan.UnsetEnv)
                        if (secretLeaked(secVal, u))
                            throw new InvalidOperationException("Adapter launch plan leaked a secret value into args or env");
                    if (plan.Gamescope != null)
                    {
                        object gsExtraObj, gsInnerObj;
                        if (plan.Gamescope.TryGetValue("extraArgs", out gsExtraObj) && gsExtraObj is IList<object>)
                            foreach (var a in (IList<object>)gsExtraObj)
                                if (secretLeaked(secVal, Convert.ToString(a, CultureInfo.InvariantCulture)))
                                    throw new InvalidOperationException("Adapter launch plan leaked a secret value into args or env");
                        if (plan.Gamescope.TryGetValue("innerEnv", out gsInnerObj) && gsInnerObj is IDictionary<string, object>)
                            foreach (var kv in (IDictionary<string, object>)gsInnerObj)
                                if (secretLeaked(secVal, Convert.ToString(kv.Value, CultureInfo.InvariantCulture)))
                                    throw new InvalidOperationException("Adapter launch plan leaked a secret value into args or env");
                    }
                }
                object warnObj;
                if (res.Result.TryGetValue("preflightWarnings", out warnObj) && warnObj is IList<object>)
                    foreach (var w in (IList<object>)warnObj) plan.PreflightWarnings.Add(Convert.ToString(w, CultureInfo.InvariantCulture));
            }

            Func<string, List<string>> splitArgTemplate = text =>
            {
                var tokens = new List<string>();
                var cur = new StringBuilder();
                char quote = '\0';
                bool hasTok = false;
                for (int i = 0; i < text.Length; i++)
                {
                    char ch = text[i];
                    if (quote != '\0')
                    {
                        if (ch == quote) quote = '\0';
                        else if (ch == '\\' && quote == '"' && i + 1 < text.Length && text[i + 1] == '"') { i++; cur.Append('"'); }
                        else cur.Append(ch);
                    }
                    else if (ch == '"' || ch == '\'')
                    {
                        quote = ch;
                        hasTok = true;
                    }
                    else if (char.IsWhiteSpace(ch))
                    {
                        if (hasTok || cur.Length > 0)
                        {
                            tokens.Add(cur.ToString());
                            cur.Length = 0;
                            hasTok = false;
                        }
                    }
                    else
                    {
                        cur.Append(ch);
                        hasTok = true;
                    }
                }
                if (quote != '\0')
                {
                    var fallback = new List<string>();
                    foreach (var part in text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                        fallback.Add(part);
                    return fallback;
                }
                if (hasTok || cur.Length > 0) tokens.Add(cur.ToString());
                var nonEmpty = new List<string>();
                foreach (var t in tokens) if (t.Length > 0) nonEmpty.Add(t);
                return nonEmpty;
            };

            foreach (var tab in Manifest.Tabs)
            {
                foreach (var sec in tab.Sections)
                {
                    foreach (var ctrl in sec.Controls)
                    {
                        if (ctrl.Bind == null || ctrl.Type == "secret" || StrProp(ctrl.Bind, "driver") != "launch_plan")
                            continue;
                        object val = GetValue(ctrl.Id);
                        string envVar = StrProp(ctrl.Bind, "envVar", null);
                        if (!string.IsNullOrEmpty(envVar))
                        {
                            if (val is bool) plan.Env[envVar] = (bool)val ? "1" : "0";
                            else if (val != null) plan.Env[envVar] = Convert.ToString(val, CultureInfo.InvariantCulture);
                        }
                        string arg = StrProp(ctrl.Bind, "arg", null);
                        if (!string.IsNullOrEmpty(arg))
                        {
                            if (val is bool) { if ((bool)val && !plan.Args.Contains(arg)) plan.Args.Add(arg); }
                            else if (val != null && !string.IsNullOrEmpty(Convert.ToString(val, CultureInfo.InvariantCulture)) && !plan.Args.Contains(arg))
                                plan.Args.Add(arg);
                        }
                        string tpl = StrProp(ctrl.Bind, "argTemplate", null);
                        if (!string.IsNullOrEmpty(tpl) && val != null)
                        {
                            string vs = Convert.ToString(val, CultureInfo.InvariantCulture);
                            if (!string.IsNullOrEmpty(vs))
                            {
                                string rendered = tpl.Replace("{value}", vs);
                                foreach (var tok in splitArgTemplate(rendered))
                                    plan.Args.Add(tok);
                            }
                        }
                    }
                }
            }
            object ctrlCapObj;
            if (Manifest.Capabilities != null && Manifest.Capabilities.TryGetValue("controller", out ctrlCapObj))
            {
                var ctrlCap = ctrlCapObj as IDictionary<string, object>;
                if (ctrlCap != null && BoolProp(ctrlCap, "injectSdlGamecontrollerConfig"))
                {
                    string swapSetting = (StrProp(ctrlCap, "sdlSwapAbxySetting", "") ?? "").Trim();
                    bool swapAbxy = false;
                    if (!string.IsNullOrEmpty(swapSetting))
                    {
                        object sv = GetValue(swapSetting);
                        if (sv is bool) swapAbxy = (bool)sv;
                    }
                    string existingSdl;
                    if (!plan.Env.TryGetValue("SDL_GAMECONTROLLERCONFIG", out existingSdl) || string.IsNullOrEmpty(existingSdl))
                        existingSdl = Environment.GetEnvironmentVariable("SDL_GAMECONTROLLERCONFIG");
                    plan.Env["SDL_GAMECONTROLLERCONFIG"] = ControllerNavProcessor.MergeSdlGamecontrollerConfig(
                        existingSdl,
                        ControllerNavProcessor.BuildSdlGamecontrollerConfig(swapAbxy));
                }
            }
            return plan;
        }
    }

    public static class PsyNetFiles
    {
        public const string SessionFilename = "psynet-session.json";
        public const string StatusFilename = "psynet-status.json";
        public const int MaxBytes = 65536;
        public const int SessionTtlSeconds = 300;
        public const int StatusTtlSeconds = 60;

        static readonly HashSet<string> ValidRoles = new HashSet<string>(StringComparer.Ordinal) { "host", "join", "menu" };
        static readonly HashSet<string> ValidStates = new HashSet<string>(StringComparer.Ordinal)
        {
            "idle", "connecting", "in_room", "hosting", "connected", "error", "failed", "disconnected"
        };
        static readonly HashSet<string> ValidVisibilities = new HashSet<string>(StringComparer.Ordinal) { "anyone", "friends", "local" };
        static readonly Dictionary<string, string> StatusKeyAliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "game_id", "gameId" },
            { "room_code", "roomCode" },
            { "max_players", "maxPlayers" },
            { "error_code", "errorCode" },
            { "updated_at_unix", "updatedAtUnix" },
        };

        internal static bool HasSensitiveKey(object obj)
        {
            var dict = obj as IDictionary<string, object>;
            if (dict != null)
            {
                foreach (var kv in dict)
                {
                    string kl = (kv.Key ?? "").ToLowerInvariant();
                    if (kl != "haspassword" && (kl.Contains("password") || kl.Contains("passcode") || kl.Contains("secret") || kl.Contains("token")))
                        return true;
                    if (HasSensitiveKey(kv.Value)) return true;
                }
                return false;
            }
            var list = obj as IList<object>;
            if (list != null)
            {
                foreach (var item in list)
                {
                    if (HasSensitiveKey(item)) return true;
                }
            }
            return false;
        }

        static bool TryStrictInt(object val, out long result)
        {
            result = 0;
            if (val is long) { result = (long)val; return true; }
            if (val is int) { result = (int)val; return true; }
            return false;
        }

        static bool TryParseUtc(object raw, out DateTimeOffset dto)
        {
            dto = DateTimeOffset.MinValue;
            string s = raw as string;
            if (string.IsNullOrEmpty(s)) return false;
            s = s.Trim();
            if (s.Length == 0) return false;
            return DateTimeOffset.TryParse(
                s,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out dto
            );
        }

        static readonly HashSet<string> AllowedSessionKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "schemaVersion", "gameId", "protocolVersion", "role", "server", "room", "hosting", "createdAtUtc", "createdAtUnix", "ttlSeconds"
        };
        static readonly HashSet<string> AllowedHostingKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "mode", "world", "rules", "visibility", "port", "saveSlot"
        };
        static readonly HashSet<string> AllowedStatusRawKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "schemaVersion", "gameId", "game_id", "state", "roomCode", "room_code", "players", "maxPlayers", "max_players", "errorCode", "error_code", "updatedAtUtc", "updatedAtUnix", "updated_at_unix"
        };

        static bool IsValidGameId(string gameId, int maxLen = 16)
        {
            if (string.IsNullOrEmpty(gameId) || gameId.Length > maxLen) return false;
            for (int i = 0; i < gameId.Length; i++)
            {
                char ch = gameId[i];
                if (!((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == '_' || ch == '-'))
                    return false;
            }
            return true;
        }

        public static IDictionary<string, object> ValidateSession(object doc, int maxAgeSeconds = SessionTtlSeconds, DateTimeOffset? nowUtc = null, bool requireCreatedUtc = false)
        {
            var dict = doc as IDictionary<string, object>;
            if (dict == null || HasSensitiveKey(dict)) return null;
            foreach (string k in dict.Keys)
            {
                if (!AllowedSessionKeys.Contains(k)) return null;
            }
            object v;
            long sv;
            if (!dict.TryGetValue("schemaVersion", out v) || !TryStrictInt(v, out sv) || sv != 1) return null;
            if (!dict.TryGetValue("gameId", out v) || !(v is string) || !IsValidGameId((string)v, 16)) return null;
            long pv;
            if (!dict.TryGetValue("protocolVersion", out v) || !TryStrictInt(v, out pv) || pv < 1) return null;
            if (!dict.TryGetValue("role", out v) || !(v is string) || !ValidRoles.Contains((string)v)) return null;
            string role = (string)v;
            bool needServerRoom = role == "host" || role == "join";
            if (needServerRoom || dict.ContainsKey("server"))
            {
                if (!dict.TryGetValue("server", out v)) return null;
                var server = v as IDictionary<string, object>;
                if (server == null) return null;
                if (!server.TryGetValue("host", out v) || !(v is string) || string.IsNullOrWhiteSpace((string)v)) return null;
                long port;
                if (!server.TryGetValue("port", out v) || !TryStrictInt(v, out port) || port < 1 || port > 65535) return null;
            }
            if (needServerRoom || dict.ContainsKey("room"))
            {
                if (!dict.TryGetValue("room", out v)) return null;
                var room = v as IDictionary<string, object>;
                if (room == null) return null;
                foreach (string rk in room.Keys)
                {
                    if (rk != "code" && rk != "name" && rk != "public" && rk != "hasPassword" && rk != "fingerprint") return null;
                }
                object rv;
                if (room.TryGetValue("code", out rv))
                {
                    var s = rv as string;
                    if (s == null || s.Length < 1 || s.Length > 32) return null;
                }
                if (room.TryGetValue("name", out rv))
                {
                    var s = rv as string;
                    if (s == null || s.Length < 1 || s.Length > 64) return null;
                }
                if (room.TryGetValue("public", out rv) && !(rv is bool)) return null;
                if (room.TryGetValue("hasPassword", out rv) && !(rv is bool)) return null;
                if (room.TryGetValue("fingerprint", out rv))
                {
                    var fp = rv as string;
                    if (fp == null || fp.Length < 1 || fp.Length > 128) return null;
                    for (int i = 0; i < fp.Length; i++)
                    {
                        char ch = fp[i];
                        if (!((ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') || ch == ':' || ch == '_' || ch == '-'))
                            return null;
                    }
                }
            }
            if (dict.TryGetValue("hosting", out v))
            {
                var hosting = v as IDictionary<string, object>;
                if (hosting == null) return null;
                foreach (string hk in hosting.Keys)
                {
                    if (!AllowedHostingKeys.Contains(hk)) return null;
                }
                object hv;
                if (!hosting.TryGetValue("mode", out hv) || !(hv is string) || ((string)hv).Length == 0) return null;
                if (!hosting.TryGetValue("world", out hv) || !(hv is string)) return null;
                if (!hosting.TryGetValue("rules", out hv) || !(hv is IDictionary<string, object>)) return null;
                if (hosting.TryGetValue("visibility", out hv) && (!(hv is string) || !ValidVisibilities.Contains((string)hv))) return null;
                if (hosting.TryGetValue("port", out hv))
                {
                    long hp;
                    if (!TryStrictInt(hv, out hp) || hp < 1 || hp > 65535) return null;
                }
                if (hosting.TryGetValue("saveSlot", out hv) && (!(hv is string) || ((string)hv).Length > 64)) return null;
            }
            long? createdUnix = null;
            if (dict.TryGetValue("createdAtUnix", out v))
            {
                long cu;
                if (!TryStrictInt(v, out cu) || cu < 0) return null;
                createdUnix = cu;
            }
            int? ttlOverride = null;
            if (dict.TryGetValue("ttlSeconds", out v))
            {
                long tv;
                if (!TryStrictInt(v, out tv) || tv < 1 || tv > 86400) return null;
                ttlOverride = (int)tv;
            }
            DateTimeOffset created = DateTimeOffset.MinValue;
            bool hasCreated = dict.TryGetValue("createdAtUtc", out v) && TryParseUtc(v, out created);
            if (requireCreatedUtc && !hasCreated) return null;
            if (!hasCreated && createdUnix.HasValue)
            {
                try { created = DateTimeOffset.FromUnixTimeSeconds(createdUnix.Value); hasCreated = true; }
                catch { return null; }
            }
            if (!hasCreated) return null;
            if (maxAgeSeconds > 0)
            {
                int effectiveTtl = ttlOverride.HasValue ? Math.Min(maxAgeSeconds, ttlOverride.Value) : maxAgeSeconds;
                var now = nowUtc ?? DateTimeOffset.UtcNow;
                if ((now - created).TotalSeconds > effectiveTtl) return null;
            }
            return dict;
        }

        public static IDictionary<string, object> ValidateStatus(object doc, int maxAgeSeconds = StatusTtlSeconds, DateTimeOffset? nowUtc = null)
        {
            var dict = doc as IDictionary<string, object>;
            if (dict == null || HasSensitiveKey(dict)) return null;
            foreach (string k in dict.Keys)
            {
                if (!AllowedStatusRawKeys.Contains(k)) return null;
            }
            var norm = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in dict)
            {
                string canon;
                if (!StatusKeyAliases.TryGetValue(kv.Key, out canon)) canon = kv.Key;
                if (!norm.ContainsKey(canon) || string.Equals(kv.Key, canon, StringComparison.Ordinal))
                    norm[canon] = kv.Value;
            }
            object v;
            long sv;
            if (!norm.TryGetValue("schemaVersion", out v) || !TryStrictInt(v, out sv) || sv != 1) return null;
            if (norm.TryGetValue("gameId", out v) && (!(v is string) || !IsValidGameId((string)v, 32))) return null;
            if (!norm.TryGetValue("state", out v) || !(v is string) || !ValidStates.Contains((string)v)) return null;
            long players;
            if (!norm.TryGetValue("players", out v) || !TryStrictInt(v, out players) || players < 0) return null;
            long maxPlayers;
            if (!norm.TryGetValue("maxPlayers", out v) || !TryStrictInt(v, out maxPlayers) || maxPlayers < 0) return null;
            long? updatedUnix = null;
            if (norm.TryGetValue("updatedAtUnix", out v))
            {
                long uu;
                if (!TryStrictInt(v, out uu) || uu < 0) return null;
                updatedUnix = uu;
            }
            DateTimeOffset updated = DateTimeOffset.MinValue;
            bool hasUpdated = norm.TryGetValue("updatedAtUtc", out v) && TryParseUtc(v, out updated);
            if (!hasUpdated && updatedUnix.HasValue)
            {
                try { updated = DateTimeOffset.FromUnixTimeSeconds(updatedUnix.Value); hasUpdated = true; }
                catch { return null; }
            }
            if (!hasUpdated) return null;
            if (maxAgeSeconds > 0)
            {
                var now = nowUtc ?? DateTimeOffset.UtcNow;
                if ((now - updated).TotalSeconds > maxAgeSeconds) return null;
            }
            return norm;
        }

        public static string FormatStatus(IDictionary<string, object> status, IDictionary<string, string> uiStrings)
        {
            if (status == null || uiStrings == null) return "";
            object sObj, pObj, mObj, rObj, eObj;
            string state = status.TryGetValue("state", out sObj) && sObj is string ? (string)sObj : "";
            string players = status.TryGetValue("players", out pObj) && pObj != null ? Convert.ToString(pObj, CultureInfo.InvariantCulture) : "0";
            string maxPlayers = status.TryGetValue("maxPlayers", out mObj) && mObj != null ? Convert.ToString(mObj, CultureInfo.InvariantCulture) : "0";
            string room = status.TryGetValue("roomCode", out rObj) && rObj is string ? (string)rObj : "";
            if (state == "connecting")
                return ManifestLoader.UiText(uiStrings, "ui.psynet.status.connecting");
            if (state == "hosting")
                return ManifestLoader.UiText(uiStrings, "ui.psynet.status.hosting",
                    new KeyValuePair<string, string>("room", room),
                    new KeyValuePair<string, string>("players", players),
                    new KeyValuePair<string, string>("max", maxPlayers));
            if (state == "in_room")
                return ManifestLoader.UiText(uiStrings, "ui.psynet.status.in_room",
                    new KeyValuePair<string, string>("room", room),
                    new KeyValuePair<string, string>("players", players),
                    new KeyValuePair<string, string>("max", maxPlayers));
            if (state == "connected")
                return ManifestLoader.UiText(uiStrings, "ui.psynet.status.connected",
                    new KeyValuePair<string, string>("players", players),
                    new KeyValuePair<string, string>("max", maxPlayers));
            if (state == "error" || state == "failed")
            {
                string code = status.TryGetValue("errorCode", out eObj) && eObj is string && ((string)eObj).Length > 0 ? (string)eObj : state;
                return ManifestLoader.UiText(uiStrings, "ui.psynet.status.error",
                    new KeyValuePair<string, string>("code", code));
            }
            return "";
        }

        public static string WriteSession(string dataDir, IDictionary<string, object> session)
        {
            if (ValidateSession(session, 0, null, true) == null)
                throw new ArgumentException("Invalid psynet-session.json payload");
            string text = MiniJson.Write(session, true) + "\n";
            if (Encoding.UTF8.GetByteCount(text) > MaxBytes)
                throw new ArgumentException("psynet-session.json exceeds 65536 byte limit");
            string target = Path.Combine(Path.GetFullPath(dataDir), SessionFilename);
            AtomicFiles.WriteText(target, text);
            return target;
        }

        static object ReadBoundedJson(string path)
        {
            if (!File.Exists(path)) return null;
            try
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                if (info.Length > MaxBytes) return null;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length > MaxBytes) return null;
                return MiniJson.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            }
            catch
            {
                return null;
            }
        }

        public static IDictionary<string, object> ReadSession(string dataDir, int maxAgeSeconds = SessionTtlSeconds, DateTimeOffset? nowUtc = null)
        {
            object raw = ReadBoundedJson(Path.Combine(Path.GetFullPath(dataDir), SessionFilename));
            return ValidateSession(raw, maxAgeSeconds, nowUtc);
        }

        public static bool DeleteSession(string dataDir)
        {
            string target = Path.Combine(Path.GetFullPath(dataDir), SessionFilename);
            if (!File.Exists(target)) return false;
            File.Delete(target);
            return true;
        }

        public static IDictionary<string, object> ReadStatus(string dataDir, int maxAgeSeconds = StatusTtlSeconds, DateTimeOffset? nowUtc = null)
        {
            object raw = ReadBoundedJson(Path.Combine(Path.GetFullPath(dataDir), StatusFilename));
            return ValidateStatus(raw, maxAgeSeconds, nowUtc);
        }
    }

    public static class RunningGameTracker
    {
        public const string RecordFilename = "running-game.json";
        public const string PlayLockFilename = "play-instance.lock";
        static readonly object CacheLock = new object();
        static readonly Dictionary<string, KeyValuePair<DateTime, bool>> ScanCache = new Dictionary<string, KeyValuePair<DateTime, bool>>(StringComparer.OrdinalIgnoreCase);

        public static void RecordGameStarted(string dataDir, int pid, string exePath)
        {
            if (string.IsNullOrEmpty(dataDir) || pid <= 0) return;
            try
            {
                var doc = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "pid", (long)pid },
                    { "exe", exePath ?? "" },
                    { "startedUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                };
                AtomicFiles.WriteText(Path.Combine(dataDir, RecordFilename), MiniJson.Write(doc, false));
            }
            catch { }
        }

        public static void ClearGameRecord(string dataDir, int pid = 0)
        {
            if (string.IsNullOrEmpty(dataDir)) return;
            string path = Path.Combine(dataDir, RecordFilename);
            try
            {
                if (!File.Exists(path)) return;
                if (pid > 0)
                {
                    var doc = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as IDictionary<string, object>;
                    object pObj;
                    if (doc != null && doc.TryGetValue("pid", out pObj) && MiniJson.IsNumber(pObj))
                    {
                        if (Convert.ToInt32(pObj, CultureInfo.InvariantCulture) != pid) return;
                    }
                }
                File.Delete(path);
            }
            catch { }
        }

        public static FileStream TryAcquirePlayInstanceLock(string dataDir)
        {
            if (string.IsNullOrEmpty(dataDir)) return null;
            try
            {
                Directory.CreateDirectory(dataDir);
                return new FileStream(Path.Combine(dataDir, PlayLockFilename), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static bool IsRecordProcessAlive(string dataDir)
        {
            string path = Path.Combine(dataDir, RecordFilename);
            if (!File.Exists(path)) return false;
            try
            {
                var doc = MiniJson.Parse(File.ReadAllText(path, Encoding.UTF8)) as IDictionary<string, object>;
                if (doc == null) return false;
                object pObj, exeObj;
                if (!doc.TryGetValue("pid", out pObj) || !MiniJson.IsNumber(pObj)) return false;
                int pid = Convert.ToInt32(pObj, CultureInfo.InvariantCulture);
                if (pid <= 0) return false;
                string exe = doc.TryGetValue("exe", out exeObj) ? (exeObj as string ?? "") : "";
                string expectedName = string.IsNullOrEmpty(exe) ? "" : Path.GetFileNameWithoutExtension(exe);
                using (var proc = Process.GetProcessById(pid))
                {
                    if (proc.HasExited) return false;
                    if (!string.IsNullOrEmpty(expectedName) &&
                        !string.Equals(proc.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool IsGameRunningExternally(
            string dataDir,
            string gameDir,
            ResolvedManifest manifest,
            GameAdapterRunner runner = null,
            bool isDemo = false,
            double minScanIntervalSeconds = 2.5)
        {
            if (isDemo)
                return false;
            if (!string.IsNullOrEmpty(dataDir) && IsRecordProcessAlive(dataDir))
                return true;

            string cacheKey = (dataDir ?? "") + "|" + (gameDir ?? "") + "|" + (isDemo ? "1" : "0");
            lock (CacheLock)
            {
                KeyValuePair<DateTime, bool> cached;
                if (ScanCache.TryGetValue(cacheKey, out cached) && (DateTime.UtcNow - cached.Key).TotalSeconds < minScanIntervalSeconds)
                    return cached.Value;
            }

            bool found = false;
            if (!isDemo && !string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir))
            {
                string rootPrefix;
                try { rootPrefix = Path.GetFullPath(gameDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar; }
                catch { rootPrefix = ""; }
                if (rootPrefix.Length > 1)
                {
                    try
                    {
                        foreach (var proc in Process.GetProcesses())
                        {
                            try
                            {
                                string modPath = proc.MainModule != null ? proc.MainModule.FileName : null;
                                if (!string.IsNullOrEmpty(modPath) &&
                                    Path.GetFullPath(modPath).StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                                {
                                    found = true;
                                }
                            }
                            catch { }
                            finally { proc.Dispose(); }
                            if (found) break;
                        }
                    }
                    catch { }
                }
            }

            if (!found && runner != null)
            {
                var res = runner.InvokeOptional("check_game_running", gameDir, dataDir, null, null, null, 3000);
                if (res != null && res.Ok && res.Result != null)
                {
                    object rObj;
                    if (res.Result.TryGetValue("running", out rObj) && rObj is bool && (bool)rObj)
                        found = true;
                }
            }

            lock (CacheLock)
            {
                ScanCache[cacheKey] = new KeyValuePair<DateTime, bool>(DateTime.UtcNow, found);
            }
            return found;
        }
    }
}
