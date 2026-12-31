// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Psylaunch
{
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
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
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
        public Dictionary<string, object> Data { get; private set; }
        readonly Dictionary<string, object> _ephemeral = new Dictionary<string, object>(StringComparer.Ordinal);

        public JsonStoreDriver(string path, long targetVersion, IList<object> migrations)
        {
            FilePath = path;
            TargetVersion = targetVersion < 1 ? 1 : targetVersion;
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

        public static Dictionary<string, object> ApplyMigrations(
            IDictionary<string, object> input,
            long targetVersion,
            IList<IDictionary<string, object>> migrations)
        {
            var output = (Dictionary<string, object>)MiniJson.DeepClone(new Dictionary<string, object>(input, StringComparer.Ordinal));
            object verObj;
            long cur = 1;
            if (output.TryGetValue("schemaVersion", out verObj) && MiniJson.IsNumber(verObj))
                cur = Convert.ToInt64(verObj, CultureInfo.InvariantCulture);

            var bySrc = new Dictionary<long, IDictionary<string, object>>();
            if (migrations != null)
            {
                foreach (var m in migrations)
                {
                    object srcObj;
                    if (m.TryGetValue("fromVersion", out srcObj) && MiniJson.IsNumber(srcObj))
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
                                string lookup = curVal == null ? "" : Convert.ToString(curVal, CultureInfo.InvariantCulture);
                                object mapped;
                                if (mapping.TryGetValue(lookup, out mapped))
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
            output["schemaVersion"] = cur >= targetVersion ? targetVersion : cur;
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
            var raw = MiniJson.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) as IDictionary<string, object>;
            if (raw == null)
            {
                Data = new Dictionary<string, object>(StringComparer.Ordinal);
                Data["schemaVersion"] = TargetVersion;
                return;
            }
            Data = ApplyMigrations(raw, TargetVersion, Migrations);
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
                    if (inSection && !string.IsNullOrEmpty(section))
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
            return eq >= 0 ? _lines[idx].Substring(eq + 1).Trim() : fallback;
        }

        public void SetRaw(string section, string key, string value)
        {
            int end;
            bool found;
            int idx = FindLine(section, key, out end, out found);
            string entry = key + "=" + (value ?? "");
            if (idx >= 0) { _lines[idx] = entry; return; }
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

        public static string FormatValue(object value, string fmt, double scale)
        {
            if (fmt == "bool_01") return (value is bool && (bool)value) ? "1" : "0";
            if (fmt == "bool_true_false") return (value is bool && (bool)value) ? "true" : "false";
            if (fmt == "int") return Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            if (fmt == "float") return Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("G", CultureInfo.InvariantCulture);
            if (fmt == "scaled_int")
            {
                double scaled = Convert.ToDouble(value, CultureInfo.InvariantCulture) * scale;
                return Convert.ToInt64(Math.Round(scaled)).ToString(CultureInfo.InvariantCulture);
            }
            return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        public object GetTyped(string section, string key, string fmt, double scale, object fallback)
        {
            string raw = GetRaw(section, key, null);
            if (raw == null) return fallback;
            if (fmt == "bool_01" || fmt == "bool_true_false")
            {
                string low = raw.ToLowerInvariant();
                if (low == "1" || low == "true" || low == "yes") return true;
                if (low == "0" || low == "false" || low == "no") return false;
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
            if (fmt == "scaled_int")
            {
                double d;
                if (scale != 0.0 && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    return d / scale;
                return fallback;
            }
            return raw;
        }

        public void SetTyped(string section, string key, object value, string fmt, double scale)
        {
            SetRaw(section, key, FormatValue(value, fmt, scale));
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

    public sealed class RuntimeSession
    {
        public ResolvedManifest Manifest { get; private set; }
        public string DataDir { get; private set; }
        public string GameDir { get; private set; }
        public JsonStoreDriver JsonStore { get; private set; }
        readonly Dictionary<string, IniDriver> _iniDrivers = new Dictionary<string, IniDriver>(StringComparer.Ordinal);
        readonly Dictionary<string, object> _memory = new Dictionary<string, object>(StringComparer.Ordinal);

        public RuntimeSession(ResolvedManifest manifest, string dataDir, string gameDir)
        {
            Manifest = manifest;
            DataDir = Path.GetFullPath(dataDir);
            GameDir = Path.GetFullPath(gameDir);

            var schema = manifest.SettingsSchema;
            object storeObj;
            string storeRel = schema.TryGetValue("storeFile", out storeObj) && storeObj is string ? (string)storeObj : "settings.json";
            string storePath = ManifestLoader.ResolveSafePath(DataDir, storeRel, "settingsSchema.storeFile");
            object verObj;
            long version = schema.TryGetValue("version", out verObj) && MiniJson.IsNumber(verObj)
                ? Convert.ToInt64(verObj, CultureInfo.InvariantCulture) : 1;
            object migObj;
            var migs = schema.TryGetValue("migrations", out migObj) ? migObj as IList<object> : null;
            JsonStore = new JsonStoreDriver(storePath, version, migs);
        }

        IniDriver IniFor(string relFile)
        {
            string path = ManifestLoader.ResolveSafePath(GameDir, relFile, "bind.file");
            IniDriver drv;
            if (!_iniDrivers.TryGetValue(path, out drv))
            {
                drv = new IniDriver(path);
                _iniDrivers[path] = drv;
            }
            return drv;
        }

        public bool ReloadExternalEdits()
        {
            bool changed = false;
            foreach (var drv in _iniDrivers.Values)
                if (drv.ReloadIfModified()) changed = true;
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

        public object GetValue(string controlId)
        {
            ControlSpec ctrl;
            if (!Manifest.ControlsById.TryGetValue(controlId, out ctrl)) return null;
            if (ctrl.Bind == null || ctrl.Type == "secret")
            {
                object mv;
                return _memory.TryGetValue(controlId, out mv) ? MiniJson.DeepClone(mv) : MiniJson.DeepClone(ctrl.DefaultValue);
            }
            string driver = StrProp(ctrl.Bind, "driver");
            if (driver == "launcher_json")
                return JsonStore.Get(StrProp(ctrl.Bind, "key"), ctrl.DefaultValue);
            if (driver == "ini")
            {
                var ini = IniFor(StrProp(ctrl.Bind, "file"));
                return ini.GetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind), ctrl.DefaultValue);
            }
            object mem;
            return _memory.TryGetValue(controlId, out mem) ? MiniJson.DeepClone(mem) : MiniJson.DeepClone(ctrl.DefaultValue);
        }

        public void SetValue(string controlId, object value, bool save = true)
        {
            ControlSpec ctrl;
            if (!Manifest.ControlsById.TryGetValue(controlId, out ctrl))
                throw new KeyNotFoundException("Unknown control id: " + controlId);
            if (ctrl.Bind == null || ctrl.Type == "secret")
            {
                _memory[controlId] = MiniJson.DeepClone(value);
                return;
            }
            string driver = StrProp(ctrl.Bind, "driver");
            if (driver == "launcher_json")
            {
                bool eph = BoolProp(ctrl.Bind, "ephemeral");
                JsonStore.Set(StrProp(ctrl.Bind, "key"), value, eph);
                if (save && !eph) JsonStore.Save();
            }
            else if (driver == "ini")
            {
                var ini = IniFor(StrProp(ctrl.Bind, "file"));
                ini.SetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), value, StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind));
                if (save) ini.Save();
            }
            else
            {
                _memory[controlId] = MiniJson.DeepClone(value);
            }
        }

        public bool IsControlEnabled(ControlSpec ctrl)
        {
            return ManifestLoader.EvaluatePredicate(ctrl.EnabledWhen, GetValue, Manifest.CapabilityEnabled);
        }

        public bool RestoreTabDefaults(string tabId, bool save = true)
        {
            var tab = Manifest.TabById(tabId);
            if (tab == null || !tab.RestoreDefaults) return false;
            bool touchedJson = false;
            var touchedIni = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sec in tab.Sections)
            {
                foreach (var ctrl in sec.Controls)
                {
                    if (!ctrl.HasDefault && ctrl.Type != "text" && ctrl.Type != "secret" && ctrl.Type != "ordered_list")
                        continue;
                    if (ctrl.Type == "action_row" || ctrl.Type == "rebind_table") continue;
                    if (ctrl.Bind == null || ctrl.Type == "secret")
                    {
                        _memory[ctrl.Id] = MiniJson.DeepClone(ctrl.DefaultValue);
                        continue;
                    }
                    string driver = StrProp(ctrl.Bind, "driver");
                    if (driver == "launcher_json")
                    {
                        bool eph = BoolProp(ctrl.Bind, "ephemeral");
                        JsonStore.Set(StrProp(ctrl.Bind, "key"), ctrl.DefaultValue, eph);
                        if (!eph) touchedJson = true;
                    }
                    else if (driver == "ini")
                    {
                        var ini = IniFor(StrProp(ctrl.Bind, "file"));
                        ini.SetTyped(StrProp(ctrl.Bind, "section"), StrProp(ctrl.Bind, "key"), ctrl.DefaultValue, StrProp(ctrl.Bind, "format", "string"), ScaleProp(ctrl.Bind));
                        touchedIni.Add(ini.FilePath);
                    }
                    else
                    {
                        _memory[ctrl.Id] = MiniJson.DeepClone(ctrl.DefaultValue);
                    }
                }
            }
            if (save)
            {
                if (touchedJson) JsonStore.Save();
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
                if (kv.Value.Type == "action_row") continue;
                snap[kv.Key] = GetValue(kv.Key);
            }
            return snap;
        }

        public List<string> CollectSecretValues()
        {
            var secrets = new List<string>();
            foreach (var kv in Manifest.ControlsById)
            {
                if (kv.Value.Type == "secret")
                {
                    var s = GetValue(kv.Key) as string;
                    if (!string.IsNullOrEmpty(s)) secrets.Add(s);
                }
            }
            return secrets;
        }

        public LaunchPlan AssembleLaunchPlan(GameAdapterRunner runner)
        {
            var plan = new LaunchPlan();
            plan.Cwd = GameDir;
            if (runner != null)
            {
                var res = runner.Invoke("build_launch_plan", GameDir, DataDir, AllSettingsSnapshot(false), null, CollectSecretValues(), null);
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
                object warnObj;
                if (res.Result.TryGetValue("preflightWarnings", out warnObj) && warnObj is IList<object>)
                    foreach (var w in (IList<object>)warnObj) plan.PreflightWarnings.Add(Convert.ToString(w, CultureInfo.InvariantCulture));
            }

            foreach (var kv in Manifest.ControlsById)
            {
                var ctrl = kv.Value;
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
                        if (!plan.Args.Contains(rendered)) plan.Args.Add(rendered);
                    }
                }
            }
            return plan;
        }
    }
}
