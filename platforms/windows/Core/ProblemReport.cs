// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public static class ProblemReportGenerator
    {
        const int MaxLogBytes = 2 * 1024 * 1024;
        static readonly string[] SensitiveKeyParts = { "password", "passwd", "token", "secret", "api_key", "apikey", "authorization", "room_code", "roomcode", "invite" };

        static readonly KeyValuePair<Regex, string>[] DefaultRules = {
            new KeyValuePair<Regex, string>(new Regex(@"([\\/]+(?:Users|home|run[\\/]+media|media)[\\/]+)[^\\/]+", RegexOptions.IgnoreCase | RegexOptions.Compiled), "(user)"),
            new KeyValuePair<Regex, string>(new Regex(@"()\b[a-z][a-z0-9+.-]*://(?:join|invite|room)/\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<INVITE>"),
            new KeyValuePair<Regex, string>(new Regex(@"()\b(?!https?://)[a-z][a-z0-9+.-]*://[^\s/]+/[A-Za-z0-9_-]{1,32}(?:#\S+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<INVITE>"),
            new KeyValuePair<Regex, string>(new Regex(@"()(?<![\w-])[\w-]{2,32}@[\w.-]+:\d{1,5}(?:#\S+)?", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<INVITE>"),
            new KeyValuePair<Regex, string>(new Regex(@"()\bPSY(?:-[0-9A-F]{4}){3}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<INVITE>"),
            new KeyValuePair<Regex, string>(new Regex(@"()\b(?:https?://)?(?:discord\.gg|discord(?:app)?\.com/invite|discord-\d+:/)/\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<INVITE>"),
            new KeyValuePair<Regex, string>(new Regex(@"((?:password|passwd|token|secret|api[_-]?key|room[_-]?code|authorization)\w*\s*[=:]\s*)[^\s(](?:[^\r\n()]*[^\s()])?", RegexOptions.IgnoreCase | RegexOptions.Compiled), "(password)"),
            new KeyValuePair<Regex, string>(new Regex(@"()[\w.+-]+@[\w-]+(?:\.[\w-]+)+", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<EMAIL>"),
            new KeyValuePair<Regex, string>(new Regex(@"()(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?::\d{1,5})?(?!\d|\.\d)", RegexOptions.Compiled), "<IP>"),
            new KeyValuePair<Regex, string>(new Regex(@"()(?<![\w:])(?=[0-9a-f:]*\d)(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?::(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?(?![\w:])", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<IP>"),
            new KeyValuePair<Regex, string>(new Regex(@"()(?<![\w:])(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{1,4}(?![\w:])", RegexOptions.IgnoreCase | RegexOptions.Compiled), "<IP>"),
            new KeyValuePair<Regex, string>(new Regex(@"()\b7656119\d{10}\b", RegexOptions.Compiled), "<STEAM_ID>"),
        };

        static string ReplaceExactPath(string text, string rawPath, string token)
        {
            if (string.IsNullOrEmpty(rawPath)) return text;
            string clean = rawPath.TrimEnd('\\', '/');
            if (clean.Length <= 3) return text;
            var re = new Regex(Regex.Escape(clean) + @"(?=[\\/\s'"":;,)]|$)", RegexOptions.IgnoreCase);
            return re.Replace(text, token.Replace("$", "$$"));
        }

        public static string Redact(
            string text,
            string home = "",
            string gameDir = "",
            string dataDir = "",
            IList<string> extraSecrets = null,
            IList<string> customPatterns = null)
        {
            string o = (text ?? "").Replace("\r", "");
            if (!string.IsNullOrEmpty(dataDir)) o = ReplaceExactPath(o, dataDir, "<DATA_DIR>");
            if (!string.IsNullOrEmpty(gameDir)) o = ReplaceExactPath(o, gameDir, "<GAME_DIR>");
            if (!string.IsNullOrEmpty(home)) o = ReplaceExactPath(o, home, "<HOME>");

            if (extraSecrets != null)
            {
                foreach (string s in extraSecrets)
                {
                    if (!string.IsNullOrEmpty(s)) o = o.Replace(s, "[REDACTED]");
                }
            }

            var customRegexes = new List<Regex>();
            if (customPatterns != null)
            {
                foreach (string pat in customPatterns)
                {
                    if (!string.IsNullOrEmpty(pat))
                    {
                        try { customRegexes.Add(new Regex(pat, RegexOptions.IgnoreCase)); }
                        catch (ArgumentException) { }
                    }
                }
            }

            string[] rawLines = o.Split('\n');
            for (int i = 0; i < rawLines.Length; i++)
            {
                string line = rawLines[i];
                for (int c = 0; c < customRegexes.Count; c++)
                    line = customRegexes[c].Replace(line, "[REDACTED]");
                for (int r = 0; r < DefaultRules.Length; r++)
                {
                    string rep = DefaultRules[r].Value;
                    line = DefaultRules[r].Key.Replace(line, m => m.Groups[1].Value + rep);
                }
                rawLines[i] = line;
            }
            return string.Join("\n", rawLines);
        }

        static bool IsSensitiveKey(string key)
        {
            string low = (key ?? "").ToLowerInvariant();
            foreach (string part in SensitiveKeyParts)
                if (low.IndexOf(part, StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        static string TailFile(string path, int maxLines)
        {
            try
            {
                if (!File.Exists(path)) return null;
                byte[] buf;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long len = fs.Length;
                    long start = Math.Max(0, len - MaxLogBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    int toRead = (int)(len - start);
                    buf = new byte[toRead];
                    int offset = 0;
                    while (offset < toRead)
                    {
                        int n = fs.Read(buf, offset, toRead - offset);
                        if (n <= 0) break;
                        offset += n;
                    }
                }
                string text = Encoding.UTF8.GetString(buf).Replace("\r", "").Trim('\n');
                if (text.Length == 0) return "";
                string[] lines = text.Split('\n');
                if (lines.Length > maxLines)
                {
                    var trimmed = new List<string> { "(" + (lines.Length - maxLines) + " earlier lines left out)" };
                    for (int i = lines.Length - maxLines; i < lines.Length; i++) trimmed.Add(lines[i]);
                    return string.Join("\n", trimmed.ToArray());
                }
                return text;
            }
            catch
            {
                return null;
            }
        }

        public static List<string> CollectEnvSecrets()
        {
            var secrets = new List<string>();
            foreach (DictionaryEntry de in Environment.GetEnvironmentVariables())
            {
                string k = de.Key == null ? "" : de.Key.ToString();
                string v = de.Value == null ? "" : de.Value.ToString();
                if (IsSensitiveKey(k) && v.Length >= 4) secrets.Add(v);
            }
            return secrets;
        }

        public static string Generate(
            ResolvedManifest manifest,
            string dataDir,
            string gameDir,
            string editionStatus = "unknown",
            string editionLabel = "",
            IDictionary<string, object> settings = null,
            IList<string> extraSecrets = null,
            string homeDir = null,
            GameAdapterRunner adapterRunner = null)
        {
            object prObj;
            var prCap = manifest.Capabilities != null && manifest.Capabilities.TryGetValue("problemReport", out prObj)
                ? prObj as IDictionary<string, object> : null;
            var customPatterns = new List<string>();
            var logFiles = new List<string>();
            int maxLines = 500;
            if (prCap != null)
            {
                object patObj, logObj, maxObj;
                if (prCap.TryGetValue("redactPatterns", out patObj) && patObj is IList<object>)
                    foreach (var p in (IList<object>)patObj) if (p is string) customPatterns.Add((string)p);
                if (prCap.TryGetValue("logFiles", out logObj) && logObj is IList<object>)
                    foreach (var l in (IList<object>)logObj) if (l is string) logFiles.Add((string)l);
                if (prCap.TryGetValue("maxLogLines", out maxObj) && MiniJson.IsNumber(maxObj))
                    maxLines = Convert.ToInt32(maxObj, CultureInfo.InvariantCulture);
            }

            string home = !string.IsNullOrEmpty(homeDir) ? homeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var allSecrets = CollectEnvSecrets();
            if (extraSecrets != null) allSecrets.AddRange(extraSecrets);

            var lines = new List<string>
            {
                manifest.ProductName + " Problem Report",
                "",
                "Local paths, usernames, IP addresses, invites, passwords, and secrets were removed.",
                "Review this file before sharing it.",
                "",
                "Product: " + manifest.ProductName + " v" + manifest.ProductVersion,
                "Platform: " + manifest.Platform + " (" + manifest.Environment + ")",
                "System: " + Environment.OSVersion.VersionString,
                "Edition: " + editionStatus + (string.IsNullOrEmpty(editionLabel) ? "" : " (" + editionLabel + ")"),
                "",
                "== Settings ==",
            };

            int shown = 0;
            if (settings != null)
            {
                var keys = new List<string>(settings.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    ControlSpec ctrl;
                    if ((manifest.ControlsById != null && manifest.ControlsById.TryGetValue(key, out ctrl) && ctrl.Type == "secret") || IsSensitiveKey(key))
                        continue;
                    object val = settings[key];
                    if (val is bool) { lines.Add(key + ": " + ((bool)val ? "on" : "off")); shown++; }
                    else if (MiniJson.IsNumber(val)) { lines.Add(key + ": " + Convert.ToString(val, CultureInfo.InvariantCulture)); shown++; }
                    else if (val is string)
                    {
                        string sv = (string)val;
                        if (sv.Length <= 64 && sv.IndexOf('/') < 0 && sv.IndexOf('\\') < 0)
                        {
                            lines.Add(key + ": " + sv);
                            shown++;
                        }
                    }
                }
            }
            if (shown == 0) lines.Add("None");

            if (adapterRunner != null)
            {
                var diagRes = adapterRunner.InvokeOptional("diagnose", gameDir, dataDir, settings, null, allSecrets, null);
                if (diagRes != null && diagRes.Ok && diagRes.Result != null)
                {
                    var diagLines = new List<string>();
                    object mapObj, warnObj, secObj;
                    if (diagRes.Result.TryGetValue("diagnostics", out mapObj) && mapObj is IDictionary<string, object>)
                    {
                        var diagMap = (IDictionary<string, object>)mapObj;
                        var dKeys = new List<string>(diagMap.Keys);
                        dKeys.Sort(StringComparer.Ordinal);
                        foreach (string dk in dKeys)
                        {
                            if (IsSensitiveKey(dk)) continue;
                            diagLines.Add(dk + ": " + Convert.ToString(diagMap[dk], CultureInfo.InvariantCulture));
                        }
                    }
                    if (diagRes.Result.TryGetValue("warnings", out warnObj) && warnObj is IList<object>)
                    {
                        foreach (var w in (IList<object>)warnObj)
                        {
                            string wt = Convert.ToString(w, CultureInfo.InvariantCulture);
                            if (!string.IsNullOrEmpty(wt) && wt.Trim().Length > 0)
                                diagLines.Add("WARNING: " + wt.Trim());
                        }
                    }
                    if (diagRes.Result.TryGetValue("sections", out secObj) && secObj is IList<object>)
                    {
                        foreach (var s in (IList<object>)secObj)
                        {
                            var sd = s as IDictionary<string, object>;
                            object titleObj, bodyObj;
                            if (sd != null && sd.TryGetValue("title", out titleObj) && titleObj is string && ((string)titleObj).Length > 0)
                            {
                                sd.TryGetValue("body", out bodyObj);
                                diagLines.Add("--- " + (string)titleObj + " ---");
                                diagLines.Add(Convert.ToString(bodyObj, CultureInfo.InvariantCulture) ?? "");
                            }
                        }
                    }
                    if (diagLines.Count > 0)
                    {
                        lines.Add("");
                        lines.Add("== Adapter Diagnostics ==");
                        lines.AddRange(diagLines);
                    }
                }
            }

            var seenLogs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var effectiveLogs = new List<string>(logFiles);
            foreach (string rel in logFiles) seenLogs.Add(rel);
            foreach (string builtinLog in new[] { "launcher.log", "crash.log" })
            {
                if (!seenLogs.Contains(builtinLog) && File.Exists(Path.Combine(dataDir, builtinLog)))
                    effectiveLogs.Add(builtinLog);
            }

            foreach (string rel in effectiveLogs)
            {
                try
                {
                    string safePath = ManifestLoader.ResolveSafePath(dataDir, rel, "problemReport.logFiles");
                    string content = TailFile(safePath, maxLines);
                    if (content != null)
                    {
                        lines.Add("");
                        lines.Add("== " + rel + " ==");
                        lines.Add(content.Length == 0 ? "Empty" : content);
                    }
                }
                catch { }
            }

            string raw = string.Join("\n", lines.ToArray()) + "\n";
            return Redact(raw, home, gameDir ?? "", dataDir ?? "", allSecrets, customPatterns);
        }

        public static void Write(string destPath, string reportText)
        {
            AtomicFiles.WriteText(destPath, reportText);
        }
    }

    public sealed class LauncherLogger
    {
        public const long DefaultMaxBytes = 512 * 1024;
        readonly object _lock = new object();
        readonly string _dataDir;
        readonly string _homeDir;
        readonly long _maxBytes;
        readonly List<string> _customPatterns;
        string _gameDir;
        List<string> _extraSecrets;

        public string LogPath { get { return Path.Combine(_dataDir, "launcher.log"); } }
        public string CrashLogPath { get { return Path.Combine(_dataDir, "crash.log"); } }

        public LauncherLogger(
            string dataDir,
            string gameDir = "",
            string homeDir = null,
            IEnumerable<string> extraSecrets = null,
            IEnumerable<string> customPatterns = null,
            long maxBytes = DefaultMaxBytes)
        {
            _dataDir = Path.GetFullPath(dataDir);
            _gameDir = gameDir ?? "";
            _homeDir = !string.IsNullOrEmpty(homeDir) ? homeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            _extraSecrets = extraSecrets != null ? new List<string>(extraSecrets) : new List<string>();
            _customPatterns = customPatterns != null ? new List<string>(customPatterns) : new List<string>();
            _maxBytes = Math.Max(1024L, maxBytes);
        }

        public void SetContext(string gameDir, IEnumerable<string> extraSecrets = null)
        {
            lock (_lock)
            {
                _gameDir = gameDir ?? "";
                if (extraSecrets != null)
                    _extraSecrets = new List<string>(extraSecrets);
            }
        }

        public void Info(string message) { Log("INFO", message); }
        public void Warn(string message) { Log("WARN", message); }
        public void Error(string message) { Log("ERROR", message); }

        public void Log(string level, string message)
        {
            WriteEntry(LogPath, level, message);
        }

        public void LogCrash(string context, string detail)
        {
            string body = string.IsNullOrEmpty(context) ? (detail ?? "") : (context + "\n" + (detail ?? ""));
            WriteEntry(CrashLogPath, "FATAL", body);
            WriteEntry(LogPath, "ERROR", "Unhandled crash (" + (context ?? "unknown") + "): " + FirstLine(detail));
        }

        static string FirstLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            int idx = text.IndexOfAny(new[] { '\r', '\n' });
            return idx >= 0 ? text.Substring(0, idx) : text;
        }

        void WriteEntry(string path, string level, string message)
        {
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(_dataDir);
                    RotateIfNeeded(path);
                    var secrets = new List<string>(_extraSecrets);
                    secrets.AddRange(ProblemReportGenerator.CollectEnvSecrets());
                    string redacted = ProblemReportGenerator.Redact(
                        message ?? "",
                        _homeDir,
                        _gameDir,
                        _dataDir,
                        secrets,
                        _customPatterns);
                    string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    string line = ts + " [" + (level ?? "INFO").ToUpperInvariant() + "] " + redacted.TrimEnd() + "\n";
                    File.AppendAllText(path, line, Encoding.UTF8);
                }
                catch { }
            }
        }

        void RotateIfNeeded(string path)
        {
            if (!File.Exists(path)) return;
            var info = new FileInfo(path);
            if (info.Length < _maxBytes) return;
            string backup = path + ".1";
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(path, backup);
        }
    }
}
