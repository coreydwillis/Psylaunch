// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class InstallerCanceledException : Exception
    {
        public InstallerCanceledException(string message) : base(message) { }
    }

    public sealed class GameInstallCandidate
    {
        public string Path { get; set; }
        public string Source { get; set; }
        public string Label { get; set; }
    }

    public sealed class EditionVerification
    {
        public bool Ready { get; set; }
        public string Status { get; set; }
        public string EditionId { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public List<string> MissingFiles { get; set; }

        public EditionVerification()
        {
            Status = "missing";
            Title = "";
            Subtitle = "";
            MissingFiles = new List<string>();
        }
    }

    public sealed class GogInstallerInfo
    {
        public string InstallerExe { get; set; }
        public List<string> ExpectedParts { get; set; }
        public List<string> MissingParts { get; set; }

        public bool Found { get { return !string.IsNullOrEmpty(InstallerExe); } }
        public bool Complete { get { return Found && MissingParts.Count == 0; } }

        public GogInstallerInfo()
        {
            ExpectedParts = new List<string>();
            MissingParts = new List<string>();
        }
    }

    public sealed class SearchEnvironment
    {
        public string HomeDir { get; set; }
        public string Platform { get; set; }
        public List<string> SteamRoots { get; set; }
        public List<string> GogRegistryPaths { get; set; }
        public List<string> FixedDrives { get; set; }
        public List<string> RemovableRoots { get; set; }
        public List<string> ExtraRoots { get; set; }
        public Dictionary<string, string> EnvVars { get; set; }
        public Dictionary<string, string> RegistryValues { get; set; }

        public SearchEnvironment()
        {
            Platform = "windows";
            SteamRoots = new List<string>();
            GogRegistryPaths = new List<string>();
            FixedDrives = new List<string>();
            RemovableRoots = new List<string>();
            ExtraRoots = new List<string>();
        }
    }

    public static class GameInstaller
    {
        static readonly Regex PortalDocRegex = new Regex(@"^/run/user/\d+/doc(?:/|$)", RegexOptions.Compiled);
        static readonly Regex VdfPathRegex = new Regex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex AcfDirRegex = new Regex("\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex BinPartRegex = new Regex(@"-(\d+)\.bin$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex DrivePrefixRegex = new Regex(@"^[A-Za-z]:", RegexOptions.Compiled);
        const int MaxDiscoveryDirs = 2000;

        static readonly HashSet<string> DefaultSkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "$recycle.bin", "system volume information", "node_modules", ".git", ".hg", ".svn",
            ".cache", ".trash", ".trash-1000", "windows", "winsxs", "system32", "syswow64",
            "__pycache__", "proc", "sys", "dev",
        };

        public static bool IsPortalPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return PortalDocRegex.IsMatch(path.Replace('\\', '/'));
        }

        public static string NormalizeGamePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            if (IsPortalPath(path)) return path.Replace('\\', '/').TrimEnd('/');
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                if (!string.IsNullOrEmpty(root) && full.Length > root.Length)
                    full = full.TrimEnd('\\', '/');
                return full;
            }
            catch
            {
                return path;
            }
        }

        public static string DisplayGamePath(string path, bool shortenHome = false, string homeDir = null)
        {
            string norm = NormalizeGamePath(path);
            if (shortenHome && !string.IsNullOrEmpty(norm))
            {
                string home = !string.IsNullOrEmpty(homeDir) ? homeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrEmpty(home))
                {
                    home = home.TrimEnd('\\', '/');
                    if (norm.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        norm.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase))
                        return "~" + norm.Substring(home.Length);
                }
            }
            return norm;
        }

        public static string Sha256File(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(path))
                {
                    byte[] hash = sha.ComputeHash(fs);
                    var sb = new StringBuilder(hash.Length * 2);
                    for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                    return sb.ToString();
                }
            }
            catch
            {
                return null;
            }
        }

        static string FormatBytes(long bytes)
        {
            double val = Math.Max(0L, bytes);
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int idx = 0;
            while (val >= 1024.0 && idx + 1 < units.Length)
            {
                val /= 1024.0;
                idx++;
            }
            if (idx == 0) return ((long)val).ToString(CultureInfo.InvariantCulture) + " B";
            return val.ToString("0.0", CultureInfo.InvariantCulture) + " " + units[idx];
        }

        static bool IsUnsafeRelative(string entry)
        {
            if (string.IsNullOrEmpty(entry) || entry.IndexOf('\0') >= 0) return true;
            string norm = entry.Replace('\\', '/');
            if (norm.StartsWith("/", StringComparison.Ordinal) || DrivePrefixRegex.IsMatch(norm)) return true;
            foreach (string part in norm.Split('/'))
                if (part == "..") return true;
            return false;
        }

        static IDictionary<string, object> InstallerCap(ResolvedManifest manifest)
        {
            object obj;
            if (manifest.Capabilities != null && manifest.Capabilities.TryGetValue("installer", out obj))
                return obj as IDictionary<string, object>;
            return null;
        }

        static List<string> DirNames(ResolvedManifest manifest)
        {
            var names = new List<string>();
            var inst = InstallerCap(manifest);
            object rawObj;
            if (inst != null && inst.TryGetValue("installDirNames", out rawObj) && rawObj is IList<object>)
            {
                foreach (var item in (IList<object>)rawObj)
                {
                    string s = item == null ? "" : item.ToString().Trim();
                    if (s.Length > 0 && !IsUnsafeRelative(s) && !names.Contains(s)) names.Add(s);
                }
            }
            if (!string.IsNullOrEmpty(manifest.ProductName) && !IsUnsafeRelative(manifest.ProductName) && !names.Contains(manifest.ProductName))
                names.Add(manifest.ProductName);
            object pidObj;
            if (manifest.Product != null && manifest.Product.TryGetValue("id", out pidObj) && pidObj is string)
            {
                string pid = (string)pidObj;
                if (!string.IsNullOrEmpty(pid) && !IsUnsafeRelative(pid) && !names.Contains(pid)) names.Add(pid);
            }
            return names;
        }

        internal static string ResolveContainedNoReparse(string rootDir, string relPath)
        {
            if (string.IsNullOrEmpty(rootDir) || IsUnsafeRelative(relPath)) return null;
            try
            {
                string root = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!Directory.Exists(root)) return null;
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return null;
                string cur = root;
                foreach (string part in relPath.Replace('\\', '/').Split('/'))
                {
                    if (string.IsNullOrEmpty(part) || part == ".") continue;
                    string next = Path.Combine(cur, part);
                    if (!File.Exists(next) && !Directory.Exists(next) && Directory.Exists(cur))
                    {
                        string ciMatch = null;
                        foreach (string entry in Directory.GetFileSystemEntries(cur))
                        {
                            if (string.Equals(Path.GetFileName(entry), part, StringComparison.OrdinalIgnoreCase))
                            {
                                ciMatch = entry;
                                break;
                            }
                        }
                        if (ciMatch != null) next = ciMatch;
                    }
                    cur = next;
                    if (File.Exists(cur) || Directory.Exists(cur))
                    {
                        if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return null;
                    }
                }
                string full = Path.GetFullPath(cur);
                string prefix = root + Path.DirectorySeparatorChar;
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
                return full;
            }
            catch
            {
                return null;
            }
        }

        public static bool HasFileMarkers(string dir, ResolvedManifest manifest, out List<string> missing)
        {
            missing = new List<string>();
            var inst = InstallerCap(manifest);
            object mObj;
            var markers = inst != null && inst.TryGetValue("fileMarkers", out mObj) ? mObj as IList<object> : null;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                if (markers != null)
                {
                    foreach (var m in markers)
                        if (m != null && !string.IsNullOrEmpty(m.ToString())) missing.Add(m.ToString());
                }
                return false;
            }
            if (markers != null)
            {
                foreach (var m in markers)
                {
                    string rel = m == null ? "" : m.ToString();
                    if (rel.Length == 0) continue;
                    string full = ResolveContainedNoReparse(dir, rel);
                    if (full == null || (!File.Exists(full) && !Directory.Exists(full)))
                        missing.Add(rel);
                }
            }
            return missing.Count == 0;
        }

        public static List<string> ParseSteamLibraries(string vdfPath)
        {
            var libs = new List<string>();
            try
            {
                if (!File.Exists(vdfPath)) return libs;
                string text = File.ReadAllText(vdfPath, Encoding.UTF8);
                foreach (Match m in VdfPathRegex.Matches(text))
                {
                    string p = m.Groups[1].Value.Replace(@"\\", @"\").Trim();
                    if (p.Length > 0) libs.Add(p);
                }
            }
            catch { }
            return libs;
        }

        static string ParseAcfInstallDir(string acfPath)
        {
            try
            {
                if (!File.Exists(acfPath)) return null;
                string text = File.ReadAllText(acfPath, Encoding.UTF8);
                Match m = AcfDirRegex.Match(text);
                if (m.Success)
                {
                    string val = m.Groups[1].Value.Trim();
                    if (!string.IsNullOrEmpty(val) && !IsUnsafeRelative(val)) return val;
                }
            }
            catch { }
            return null;
        }

        static string CleanRegistryPath(string raw, bool stripFilename)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return "";
            if (text.StartsWith("\"", StringComparison.Ordinal))
            {
                int end = text.IndexOf('"', 1);
                text = end > 1 ? text.Substring(1, end - 1) : text.Trim('"');
            }
            else
            {
                Match exeM = Regex.Match(text, @"^(.+?\.exe)\b", RegexOptions.IgnoreCase);
                if (exeM.Success) text = exeM.Groups[1].Value;
                else if (Regex.IsMatch(text, @",\s*-?\d+$"))
                    text = text.Substring(0, text.LastIndexOf(','));
            }
            text = text.Trim().Trim('"');
            if (text.Length == 0) return "";
            string low = text.ToLowerInvariant();
            if (stripFilename || low.EndsWith(".exe", StringComparison.Ordinal) || low.EndsWith(".dll", StringComparison.Ordinal) || low.EndsWith(".ico", StringComparison.Ordinal))
            {
                string norm = text.Replace('\\', '/');
                int slash = norm.LastIndexOf('/');
                if (slash > 0) return norm.Substring(0, slash);
            }
            return text;
        }

        static string LookupRegMap(Dictionary<string, string> lowerMap, string hive, string key, string valueName, string view)
        {
            string normHive = (hive ?? "HKLM").ToUpperInvariant();
            string normKey = (key ?? "").Replace('/', '\\').Trim('\\');
            string normVal = valueName == "(Default)" ? "" : (valueName ?? "");
            var cands = new List<string>();
            if (view == "registry32" || view == "registry64")
                cands.Add(normHive + "\\" + view + "\\" + normKey + "\\" + normVal);
            cands.Add(normHive + "\\" + normKey + "\\" + normVal);
            if (normVal.Length == 0) cands.Add(normHive + "\\" + normKey + "\\(Default)");
            foreach (string c in cands)
            {
                string v;
                if (lowerMap.TryGetValue(c.ToLowerInvariant(), out v) && !string.IsNullOrEmpty(v.Trim()))
                    return v;
            }
            return null;
        }

        static List<string> Wow64Variants(string key, string view)
        {
            string normKey = (key ?? "").Replace('/', '\\').Trim('\\');
            string low = normKey.ToLowerInvariant();
            if (view == "registry64") return new List<string> { normKey };
            if (view == "registry32")
            {
                if (low.StartsWith("software\\", StringComparison.Ordinal) && low.IndexOf("wow6432node\\", StringComparison.Ordinal) < 0)
                    return new List<string> { @"SOFTWARE\WOW6432Node\" + normKey.Substring(@"SOFTWARE\".Length) };
                return new List<string> { normKey };
            }
            var list = new List<string> { normKey };
            if (low.StartsWith("software\\", StringComparison.Ordinal) && low.IndexOf("wow6432node\\", StringComparison.Ordinal) < 0)
                list.Add(@"SOFTWARE\WOW6432Node\" + normKey.Substring(@"SOFTWARE\".Length));
            return list;
        }

        static string ReadSystemRegistryValue(string hive, string keyPath, string valueName, string view)
        {
            if (Path.DirectorySeparatorChar != '\\') return null;
            try
            {
                Type regKeyType = Type.GetType("Microsoft.Win32.RegistryKey, mscorlib");
                Type hiveType = Type.GetType("Microsoft.Win32.RegistryHive, mscorlib");
                Type viewType = Type.GetType("Microsoft.Win32.RegistryView, mscorlib");
                if (regKeyType != null && hiveType != null && viewType != null)
                {
                    object hiveVal = Enum.Parse(hiveType, string.Equals(hive, "HKCU", StringComparison.OrdinalIgnoreCase) ? "CurrentUser" : "LocalMachine");
                    string viewName = view == "registry32" ? "Registry32" : (view == "registry64" ? "Registry64" : "Default");
                    object viewVal = Enum.Parse(viewType, viewName);
                    MethodInfo openBase = regKeyType.GetMethod("OpenBaseKey", new[] { hiveType, viewType });
                    if (openBase != null)
                    {
                        using (IDisposable baseKey = openBase.Invoke(null, new[] { hiveVal, viewVal }) as IDisposable)
                        {
                            if (baseKey != null)
                            {
                                MethodInfo openSub = baseKey.GetType().GetMethod("OpenSubKey", new[] { typeof(string) });
                                if (openSub != null)
                                {
                                    using (IDisposable sub = openSub.Invoke(baseKey, new object[] { keyPath }) as IDisposable)
                                    {
                                        if (sub != null)
                                        {
                                            MethodInfo getVal = sub.GetType().GetMethod("GetValue", new[] { typeof(string) });
                                            if (getVal != null)
                                            {
                                                object rv = getVal.Invoke(sub, new object[] { valueName ?? "" });
                                                return rv == null ? null : rv.ToString();
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        static List<string> EvaluateRegistryLocators(IList<object> regRules, Dictionary<string, string> registryValues)
        {
            var results = new List<string>();
            if (regRules == null || regRules.Count == 0) return results;
            Dictionary<string, string> lowerMap = null;
            if (registryValues != null)
            {
                lowerMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in registryValues)
                    lowerMap[kv.Key.Replace('/', '\\').ToLowerInvariant()] = kv.Value;
            }
            else if (Path.DirectorySeparatorChar != '\\')
            {
                return results;
            }

            foreach (var item in regRules)
            {
                var rr = item as IDictionary<string, object>;
                if (rr == null) continue;
                object hiveObj, keyObj, valObj, viewObj, kindObj, stripObj;
                string hive = (rr.TryGetValue("hive", out hiveObj) && hiveObj is string ? (string)hiveObj : "HKLM").ToUpperInvariant();
                string rawKey = (rr.TryGetValue("key", out keyObj) && keyObj is string ? (string)keyObj : "").Replace('/', '\\').Trim('\\');
                if (rawKey.Length == 0) continue;
                string kind = rr.TryGetValue("kind", out kindObj) && kindObj is string ? (string)kindObj : "path";
                string view = rr.TryGetValue("view", out viewObj) && viewObj is string ? (string)viewObj : "auto";
                bool stripFn = rr.TryGetValue("stripFilename", out stripObj) && stripObj is bool && (bool)stripObj;
                string valOpt = rr.TryGetValue("value", out valObj) && valObj is string ? (string)valObj : null;

                Func<string, string, string> getVal = (k, vn) => lowerMap != null
                    ? LookupRegMap(lowerMap, hive, k, vn, view)
                    : ReadSystemRegistryValue(hive, k, vn, view);

                if (kind == "uninstall")
                {
                    var keys = rawKey.StartsWith("software\\", StringComparison.OrdinalIgnoreCase)
                        ? Wow64Variants(rawKey, view)
                        : Wow64Variants(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + rawKey, view);
                    string[] namesToTry = valOpt != null ? new[] { valOpt } : new[] { "InstallLocation", "UninstallString", "DisplayIcon" };
                    foreach (string k in keys)
                    {
                        foreach (string vn in namesToTry)
                        {
                            string raw = getVal(k, vn);
                            if (!string.IsNullOrEmpty(raw))
                            {
                                string c = CleanRegistryPath(raw, stripFn || vn == "UninstallString" || vn == "DisplayIcon");
                                if (c.Length > 0) results.Add(c);
                            }
                        }
                    }
                }
                else if (kind == "app_paths")
                {
                    var keys = rawKey.StartsWith("software\\", StringComparison.OrdinalIgnoreCase)
                        ? Wow64Variants(rawKey, view)
                        : Wow64Variants(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + rawKey, view);
                    string[] namesToTry = valOpt != null ? new[] { valOpt } : new[] { "Path", "" };
                    foreach (string k in keys)
                    {
                        foreach (string vn in namesToTry)
                        {
                            string raw = getVal(k, vn);
                            if (!string.IsNullOrEmpty(raw))
                            {
                                string c = CleanRegistryPath(raw, stripFn || vn.Length == 0);
                                if (c.Length > 0) results.Add(c);
                            }
                        }
                    }
                }
                else
                {
                    var keys = Wow64Variants(rawKey, view);
                    string vn = valOpt ?? "";
                    foreach (string k in keys)
                    {
                        string raw = getVal(k, vn);
                        if (!string.IsNullOrEmpty(raw))
                        {
                            string c = CleanRegistryPath(raw, stripFn);
                            if (c.Length > 0) results.Add(c);
                        }
                    }
                }
            }
            return results;
        }

        static void ReadWindowsRegistryPaths(List<string> steamRoots, List<string> gogPaths)
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            try
            {
                Type regType = Type.GetType("Microsoft.Win32.Registry, mscorlib");
                if (regType == null) return;
                FieldInfo hkcuField = regType.GetField("CurrentUser", BindingFlags.Public | BindingFlags.Static);
                FieldInfo hklmField = regType.GetField("LocalMachine", BindingFlags.Public | BindingFlags.Static);
                object hkcu = hkcuField != null ? hkcuField.GetValue(null) : null;
                object hklm = hklmField != null ? hklmField.GetValue(null) : null;
                if (hkcu != null)
                {
                    MethodInfo openSub = hkcu.GetType().GetMethod("OpenSubKey", new[] { typeof(string) });
                    if (openSub != null)
                    {
                        using (IDisposable key = openSub.Invoke(hkcu, new object[] { @"Software\Valve\Steam" }) as IDisposable)
                        {
                            if (key != null)
                            {
                                MethodInfo getVal = key.GetType().GetMethod("GetValue", new[] { typeof(string) });
                                string sp = getVal != null ? getVal.Invoke(key, new object[] { "SteamPath" }) as string : null;
                                if (!string.IsNullOrEmpty(sp)) steamRoots.Add(sp.Replace('/', '\\'));
                            }
                        }
                    }
                }
                if (hklm != null)
                {
                    MethodInfo openSub = hklm.GetType().GetMethod("OpenSubKey", new[] { typeof(string) });
                    if (openSub == null) return;
                    foreach (string rootName in new[] { @"SOFTWARE\WOW6432Node\GOG.com\Games", @"SOFTWARE\GOG.com\Games" })
                    {
                        using (IDisposable games = openSub.Invoke(hklm, new object[] { rootName }) as IDisposable)
                        {
                            if (games == null) continue;
                            MethodInfo getNames = games.GetType().GetMethod("GetSubKeyNames", Type.EmptyTypes);
                            MethodInfo openChild = games.GetType().GetMethod("OpenSubKey", new[] { typeof(string) });
                            if (getNames == null || openChild == null) continue;
                            string[] ids = getNames.Invoke(games, null) as string[];
                            if (ids == null) continue;
                            foreach (string id in ids)
                            {
                                using (IDisposable game = openChild.Invoke(games, new object[] { id }) as IDisposable)
                                {
                                    if (game == null) continue;
                                    MethodInfo getVal = game.GetType().GetMethod("GetValue", new[] { typeof(string) });
                                    string gp = getVal != null ? getVal.Invoke(game, new object[] { "path" }) as string : null;
                                    if (!string.IsNullOrEmpty(gp)) gogPaths.Add(gp);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
        }

        static List<string> DefaultRemovableRoots(string platform)
        {
            var roots = new List<string>();
            if (platform == "windows" && Path.DirectorySeparatorChar == '\\')
            {
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                        if (d.DriveType == DriveType.Removable && d.IsReady) roots.Add(d.Name);
                }
                catch { }
            }
            else if (platform == "linux")
            {
                Action<string> addDir = p =>
                {
                    try { if (Directory.Exists(p) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0 && !roots.Contains(p)) roots.Add(p); }
                    catch { }
                };
                addDir("/run/media/mmcblk0p1");
                foreach (string baseDir in new[] { "/run/media", "/media", "/mnt" })
                {
                    try
                    {
                        if (!Directory.Exists(baseDir)) continue;
                        foreach (string child in Directory.GetDirectories(baseDir))
                        {
                            addDir(child);
                            if (baseDir != "/mnt")
                            {
                                try { foreach (string sub in Directory.GetDirectories(child)) addDir(sub); }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return roots;
        }

        static bool WildcardMatch(string text, string pattern)
        {
            string t = (text ?? "").ToLowerInvariant();
            string p = (pattern ?? "").ToLowerInvariant();
            int ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
            while (ti < t.Length)
            {
                if (pi < p.Length && (p[pi] == '?' || p[pi] == t[ti])) { ti++; pi++; }
                else if (pi < p.Length && p[pi] == '*') { starIdx = pi; matchIdx = ti; pi++; }
                else if (starIdx != -1) { pi = starIdx + 1; matchIdx++; ti = matchIdx; }
                else return false;
            }
            while (pi < p.Length && p[pi] == '*') pi++;
            return pi == p.Length;
        }

        static List<string> ExpandGlobPattern(string pattern, HashSet<string> skipDirs)
        {
            string norm = (pattern ?? "").Replace('\\', '/');
            if (norm.IndexOf('*') < 0 && norm.IndexOf('?') < 0)
                return new List<string> { norm.Replace('/', Path.DirectorySeparatorChar) };
            bool isAbs = norm.StartsWith("/", StringComparison.Ordinal);
            bool hasDrive = DrivePrefixRegex.IsMatch(norm);
            var parts = new List<string>();
            foreach (string s in norm.Split('/'))
                if (s.Length > 0) parts.Add(s);
            if (parts.Count == 0) return new List<string>();

            var cur = new List<string>();
            int startIdx = 0;
            if (hasDrive) { cur.Add(parts[0] + Path.DirectorySeparatorChar); startIdx = 1; }
            else if (isAbs) cur.Add("/");
            else cur.Add(".");

            int visited = 0;
            for (int i = startIdx; i < parts.Count; i++)
            {
                string seg = parts[i];
                bool hasWild = seg.IndexOf('*') >= 0 || seg.IndexOf('?') >= 0;
                bool isLast = i == parts.Count - 1;
                var next = new List<string>();
                foreach (string b in cur)
                {
                    if (visited >= MaxDiscoveryDirs) break;
                    if (!hasWild)
                    {
                        string cand = Path.Combine(b, seg);
                        if (isLast || (Directory.Exists(cand) && (File.GetAttributes(cand) & FileAttributes.ReparsePoint) == 0))
                            next.Add(cand);
                        continue;
                    }
                    if (!Directory.Exists(b)) continue;
                    string[] children;
                    try { children = Directory.GetDirectories(b); }
                    catch { continue; }
                    Array.Sort(children, StringComparer.OrdinalIgnoreCase);
                    foreach (string child in children)
                    {
                        visited++;
                        if (visited > MaxDiscoveryDirs) break;
                        try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; }
                        catch { continue; }
                        string cname = Path.GetFileName(child);
                        if (skipDirs.Contains(cname)) continue;
                        if (WildcardMatch(cname, seg)) next.Add(child);
                    }
                }
                cur = next;
                if (cur.Count == 0) break;
            }
            return cur;
        }

        static List<string> WalkBoundedDirs(string root, int maxDepth, HashSet<string> skipDirs)
        {
            var outList = new List<string> { root };
            try
            {
                if (maxDepth <= 0 || !Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                    return outList;
            }
            catch { return outList; }

            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(root, 0));
            int visited = 0;
            while (queue.Count > 0 && visited < MaxDiscoveryDirs)
            {
                var item = queue.Dequeue();
                if (item.Value >= maxDepth) continue;
                string[] children;
                try { children = Directory.GetDirectories(item.Key); }
                catch { continue; }
                Array.Sort(children, StringComparer.OrdinalIgnoreCase);
                foreach (string child in children)
                {
                    visited++;
                    if (visited > MaxDiscoveryDirs) break;
                    try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; }
                    catch { continue; }
                    string cname = Path.GetFileName(child);
                    if (skipDirs.Contains(cname)) continue;
                    outList.Add(child);
                    if (item.Value + 1 < maxDepth) queue.Enqueue(new KeyValuePair<string, int>(child, item.Value + 1));
                }
            }
            return outList;
        }

        static string GetEnv(SearchEnvironment env, string key, string fallback)
        {
            string v;
            if (env.EnvVars != null && env.EnvVars.TryGetValue(key, out v) && !string.IsNullOrEmpty(v)) return v;
            string sys = Environment.GetEnvironmentVariable(key);
            return !string.IsNullOrEmpty(sys) ? sys : fallback;
        }

        static List<string> ExpandLocator(string raw, string home, SearchEnvironment env, List<string> fixedDrives, List<string> removableRoots, bool allowRemovable)
        {
            string text = raw;
            if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
                text = home + text.Substring(1);
            text = text.Replace("$GAMES", Path.Combine(home, "Games"));
            text = text.Replace("$LOCALAPPDATA", GetEnv(env, "LOCALAPPDATA", Path.Combine(home, "AppData", "Local")));
            text = text.Replace("$APPDATA", GetEnv(env, "APPDATA", Path.Combine(home, "AppData", "Roaming")));
            text = text.Replace("$PROGRAMFILES_X86", GetEnv(env, "ProgramFiles(x86)", Path.Combine(home, "Program Files (x86)")));
            text = text.Replace("$PROGRAMFILES", GetEnv(env, "ProgramFiles", Path.Combine(home, "Program Files")));

            var expanded = new List<string> { text };
            if (text.IndexOf("$REMOVABLE", StringComparison.Ordinal) >= 0)
            {
                if (!allowRemovable || removableRoots.Count == 0) return new List<string>();
                var next = new List<string>();
                foreach (string r in removableRoots)
                    next.Add(text.Replace("$REMOVABLE", r.TrimEnd('\\', '/')));
                expanded = next;
            }
            bool hasDriveTok = false;
            foreach (string item in expanded)
                if (item.IndexOf("$DRIVE_C", StringComparison.Ordinal) >= 0) { hasDriveTok = true; break; }
            if (hasDriveTok)
            {
                var drives = new List<string>();
                foreach (string d in fixedDrives) drives.Add(d.TrimEnd('\\', '/'));
                if (allowRemovable) foreach (string r in removableRoots) drives.Add(r.TrimEnd('\\', '/'));
                if (drives.Count == 0) drives.Add(GetEnv(env, "SystemDrive", "C:").TrimEnd('\\', '/'));
                var next = new List<string>();
                foreach (string item in expanded)
                {
                    if (item.IndexOf("$DRIVE_C", StringComparison.Ordinal) >= 0)
                        foreach (string d in drives) next.Add(item.Replace("$DRIVE_C", d + Path.DirectorySeparatorChar));
                    else next.Add(item);
                }
                expanded = next;
            }
            for (int i = 0; i < expanded.Count; i++)
                expanded[i] = expanded[i].Replace('/', Path.DirectorySeparatorChar);
            return expanded;
        }

        public static List<GameInstallCandidate> DiscoverGameInstalls(
            ResolvedManifest manifest,
            SearchEnvironment env = null,
            GameAdapterRunner adapterRunner = null,
            string dataDir = null,
            string gameDir = null)
        {
            var cfg = env ?? new SearchEnvironment { Platform = manifest.Platform };
            string home = !string.IsNullOrEmpty(cfg.HomeDir) ? cfg.HomeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var inst = InstallerCap(manifest);
            var names = DirNames(manifest);
            object appIdObj, scanRemObj;
            string steamAppId = inst != null && inst.TryGetValue("steamAppId", out appIdObj) && appIdObj != null ? appIdObj.ToString().Trim() : "";
            bool scanRemovable = !(inst != null && inst.TryGetValue("scanRemovableMedia", out scanRemObj) && scanRemObj is bool && !(bool)scanRemObj);

            var removableRoots = new List<string>(cfg.RemovableRoots);
            if (removableRoots.Count == 0 && scanRemovable)
                removableRoots.AddRange(DefaultRemovableRoots(cfg.Platform));

            var drives = new List<string>(cfg.FixedDrives);
            if (drives.Count == 0 && cfg.Platform == "windows" && Path.DirectorySeparatorChar == '\\')
            {
                try
                {
                    foreach (var d in DriveInfo.GetDrives())
                        if (d.DriveType == DriveType.Fixed) drives.Add(d.Name);
                }
                catch { }
            }

            var rawCandidates = new List<KeyValuePair<string, string>>();
            foreach (string extra in cfg.ExtraRoots)
            {
                rawCandidates.Add(new KeyValuePair<string, string>(extra, "native"));
                foreach (string n in names) rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(extra, n), "native"));
            }

            object locObj;
            if (inst != null && inst.TryGetValue("locators", out locObj) && locObj is IList<object>)
            {
                foreach (var rObj in (IList<object>)locObj)
                {
                    var rule = rObj as IDictionary<string, object>;
                    if (rule == null) continue;
                    object pObj;
                    if (rule.TryGetValue("platforms", out pObj) && pObj is IList<object>)
                    {
                        bool match = false;
                        foreach (var pl in (IList<object>)pObj)
                            if (pl != null && string.Equals(pl.ToString(), cfg.Platform, StringComparison.OrdinalIgnoreCase)) { match = true; break; }
                        if (!match) continue;
                    }
                    object srcObj, pathsObj, regObj, allowRemObj, depthObj, skipObj;
                    string src = rule.TryGetValue("source", out srcObj) && srcObj is string ? (string)srcObj : "native";
                    bool allowRem = rule.TryGetValue("allowRemovable", out allowRemObj) && allowRemObj is bool ? (bool)allowRemObj : scanRemovable;
                    int maxDepth = rule.TryGetValue("maxDepth", out depthObj) && MiniJson.IsNumber(depthObj) ? Math.Max(0, Convert.ToInt32(depthObj, CultureInfo.InvariantCulture)) : 0;
                    var skipDirs = new HashSet<string>(DefaultSkipDirs, StringComparer.OrdinalIgnoreCase);
                    if (rule.TryGetValue("skipDirs", out skipObj) && skipObj is IList<object>)
                    {
                        foreach (var sItem in (IList<object>)skipObj)
                        {
                            string sd = sItem == null ? "" : sItem.ToString().Trim();
                            if (sd.Length > 0) skipDirs.Add(sd);
                        }
                    }

                    if (rule.TryGetValue("paths", out pathsObj) && pathsObj is IList<object>)
                    {
                        foreach (var po in (IList<object>)pathsObj)
                        {
                            string rp = po == null ? "" : po.ToString();
                            if (rp.Length == 0) continue;
                            bool hasDotDot = false;
                            foreach (string seg in rp.Replace('\\', '/').Split('/'))
                                if (seg == "..") { hasDotDot = true; break; }
                            if (hasDotDot) continue;
                            foreach (string expanded in ExpandLocator(rp, home, cfg, drives, removableRoots, allowRem))
                            {
                                foreach (string matched in ExpandGlobPattern(expanded, skipDirs))
                                {
                                    if (maxDepth > 0)
                                    {
                                        foreach (string walked in WalkBoundedDirs(matched, maxDepth, skipDirs))
                                            rawCandidates.Add(new KeyValuePair<string, string>(walked, src));
                                    }
                                    else
                                    {
                                        rawCandidates.Add(new KeyValuePair<string, string>(matched, src));
                                    }
                                }
                            }
                        }
                    }
                    if (rule.TryGetValue("registry", out regObj) && regObj is IList<object>)
                    {
                        foreach (string rpath in EvaluateRegistryLocators((IList<object>)regObj, cfg.RegistryValues))
                            rawCandidates.Add(new KeyValuePair<string, string>(rpath, src));
                    }
                }
            }

            var steamRoots = new List<string>(cfg.SteamRoots);
            var gogPaths = new List<string>(cfg.GogRegistryPaths);
            if (cfg.RegistryValues != null)
            {
                if (!string.IsNullOrEmpty(steamAppId))
                {
                    var sRule = new Dictionary<string, object>(StringComparer.Ordinal) { { "hive", "HKLM" }, { "key", "Steam App " + steamAppId }, { "kind", "uninstall" }, { "view", "auto" } };
                    foreach (string sp in EvaluateRegistryLocators(new List<object> { sRule }, cfg.RegistryValues))
                        rawCandidates.Add(new KeyValuePair<string, string>(sp, "steam"));
                }
                object gidsObj;
                if (inst != null && inst.TryGetValue("gogGameIds", out gidsObj) && gidsObj is IList<object>)
                {
                    foreach (var go in (IList<object>)gidsObj)
                    {
                        string gid = go == null ? "" : go.ToString().Trim();
                        if (gid.Length == 0) continue;
                        var gRule = new Dictionary<string, object>(StringComparer.Ordinal) { { "hive", "HKLM" }, { "key", @"SOFTWARE\GOG.com\Games\" + gid }, { "value", "path" }, { "kind", "path" }, { "view", "auto" } };
                        foreach (string gp in EvaluateRegistryLocators(new List<object> { gRule }, cfg.RegistryValues))
                            gogPaths.Add(gp);
                    }
                }
            }
            else if (cfg.SteamRoots.Count == 0 && cfg.GogRegistryPaths.Count == 0 && cfg.FixedDrives.Count == 0)
            {
                ReadWindowsRegistryPaths(steamRoots, gogPaths);
            }
            foreach (string gp in gogPaths) rawCandidates.Add(new KeyValuePair<string, string>(gp, "gog"));

            foreach (string d in drives)
            {
                steamRoots.Add(Path.Combine(d, "Program Files (x86)", "Steam"));
                steamRoots.Add(Path.Combine(d, "Program Files", "Steam"));
                steamRoots.Add(Path.Combine(d, "Steam"));
                steamRoots.Add(Path.Combine(d, "SteamLibrary"));
                foreach (string n in names)
                {
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(d, "GOG Games", n), "gog"));
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(d, "Program Files (x86)", "GOG Galaxy", "Games", n), "gog"));
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(d, "Program Files (x86)", n), "native"));
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(d, "Program Files", n), "native"));
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(d, "Games", n), "native"));
                }
            }

            var extraSteamLibs = new List<string>();
            if (scanRemovable)
            {
                foreach (string rem in removableRoots)
                {
                    foreach (string n in names)
                    {
                        rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(rem, n), "native"));
                        rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(rem, "Games", n), "native"));
                        rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(rem, "GOG Games", n), "gog"));
                    }
                    if (Directory.Exists(Path.Combine(rem, "SteamLibrary", "steamapps"))) extraSteamLibs.Add(Path.Combine(rem, "SteamLibrary"));
                    if (Directory.Exists(Path.Combine(rem, "steamapps"))) extraSteamLibs.Add(rem);
                }
            }

            foreach (string n in names)
            {
                rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(home, "Games", n), "native"));
                rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(home, "GOG Games", n), "gog"));
            }

            var allSteamLibs = new List<string>(extraSteamLibs);
            foreach (string sr in steamRoots)
            {
                allSteamLibs.Add(sr);
                allSteamLibs.AddRange(ParseSteamLibraries(Path.Combine(sr, "steamapps", "libraryfolders.vdf")));
            }
            foreach (string lib in allSteamLibs)
            {
                string sa = Path.Combine(lib, "steamapps");
                if (!string.IsNullOrEmpty(steamAppId))
                {
                    string instDir = ParseAcfInstallDir(Path.Combine(sa, "appmanifest_" + steamAppId + ".acf"));
                    if (!string.IsNullOrEmpty(instDir))
                        rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(sa, "common", instDir), "steam"));
                }
                foreach (string n in names)
                    rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(sa, "common", n), "steam"));
            }

            if (adapterRunner != null && !string.IsNullOrEmpty(dataDir))
            {
                try
                {
                    var res = adapterRunner.Invoke("detect_game", gameDir, dataDir, null, null, null, null);
                    object cObj;
                    if (res.Ok && res.Result != null && res.Result.TryGetValue("candidates", out cObj) && cObj is IList<object>)
                    {
                        foreach (var item in (IList<object>)cObj)
                        {
                            var d = item as IDictionary<string, object>;
                            object pathObj, srcObj;
                            if (d != null && d.TryGetValue("path", out pathObj) && pathObj is string)
                            {
                                string s = d.TryGetValue("source", out srcObj) && srcObj is string ? (string)srcObj : "adapter";
                                rawCandidates.Add(new KeyValuePair<string, string>((string)pathObj, s));
                            }
                        }
                    }
                }
                catch { }
            }

            var found = new List<GameInstallCandidate>();
            var seen = new HashSet<string>(cfg.Platform == "windows" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var kv in rawCandidates)
            {
                List<string> missing;
                if (!HasFileMarkers(kv.Key, manifest, out missing)) continue;
                string norm = NormalizeGamePath(kv.Key);
                if (seen.Add(norm))
                {
                    found.Add(new GameInstallCandidate { Path = norm, Source = kv.Value, Label = manifest.ProductName + " (" + kv.Value + ")" });
                }
            }
            return found;
        }

        public static string ResolveChosenGameDir(string picked, ResolvedManifest manifest)
        {
            if (string.IsNullOrEmpty(picked)) return null;
            string baseDir = NormalizeGamePath(picked);
            var inst = InstallerCap(manifest);
            object appIdObj;
            string steamAppId = inst != null && inst.TryGetValue("steamAppId", out appIdObj) && appIdObj != null ? appIdObj.ToString().Trim() : "";
            var probes = new List<string> { baseDir };
            if (!string.IsNullOrEmpty(steamAppId))
            {
                string acfName = "appmanifest_" + steamAppId + ".acf";
                string saAcf = ParseAcfInstallDir(Path.Combine(baseDir, "steamapps", acfName));
                if (!string.IsNullOrEmpty(saAcf))
                    probes.Add(Path.Combine(baseDir, "steamapps", "common", saAcf));
                string directAcf = ParseAcfInstallDir(Path.Combine(baseDir, acfName));
                if (!string.IsNullOrEmpty(directAcf))
                    probes.Add(Path.Combine(baseDir, "common", directAcf));
            }
            foreach (string n in DirNames(manifest))
            {
                probes.Add(Path.Combine(baseDir, n));
                probes.Add(Path.Combine(baseDir, "common", n));
                probes.Add(Path.Combine(baseDir, "steamapps", "common", n));
            }
            string parent = Path.GetDirectoryName(baseDir);
            if (!string.IsNullOrEmpty(parent)) probes.Add(parent);
            foreach (string p in probes)
            {
                List<string> missing;
                if (HasFileMarkers(p, manifest, out missing)) return NormalizeGamePath(p);
            }
            return null;
        }

        static string Ui(ResolvedManifest manifest, string key)
        {
            return ManifestLoader.UiText(manifest.UiStrings, key);
        }

        static EditionVerification MakeEdition(IDictionary<string, object> ed, ResolvedManifest manifest)
        {
            object idObj, stObj;
            string edId = ed.TryGetValue("id", out idObj) && idObj is string ? (string)idObj : "";
            string st = ed.TryGetValue("status", out stObj) && stObj is string ? (string)stObj : "supported";
            string label = edId;
            string mapped;
            if (manifest.Editions != null && manifest.Editions.TryGetValue(edId, out mapped) && !string.IsNullOrEmpty(mapped))
                label = mapped;
            if (st == "supported")
                return new EditionVerification { Ready = true, Status = "supported", EditionId = edId, Title = Ui(manifest, "ui.home.status.ready"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
            if (st == "compatible")
                return new EditionVerification { Ready = true, Status = "compatible", EditionId = edId, Title = Ui(manifest, "ui.home.status.compatible"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
            return new EditionVerification { Ready = false, Status = "unsupported", EditionId = edId, Title = Ui(manifest, "ui.home.status.unsupported"), Subtitle = label };
        }

        public static EditionVerification VerifyGameEdition(
            string gameDir,
            ResolvedManifest manifest,
            GameAdapterRunner adapterRunner = null,
            string dataDir = null,
            bool invokeAdapter = false)
        {
            string missingTitle = Ui(manifest, "ui.home.status.missing_game");
            List<string> missing;
            if (!HasFileMarkers(gameDir, manifest, out missing))
                return new EditionVerification { Ready = false, Status = "missing", Title = missingTitle, Subtitle = "", MissingFiles = missing };

            if (invokeAdapter && adapterRunner != null && !string.IsNullOrEmpty(dataDir))
            {
                try
                {
                    var res = adapterRunner.Invoke("verify_edition", gameDir, dataDir, null, null, null, null);
                    if (res.Ok && res.Result != null)
                    {
                        object stObj, edObj, sumObj;
                        string st = res.Result.TryGetValue("status", out stObj) && stObj is string ? (string)stObj : "unknown";
                        string edId = res.Result.TryGetValue("editionId", out edObj) ? edObj as string : null;
                        string summary = res.Result.TryGetValue("summary", out sumObj) && sumObj is string ? (string)sumObj : "";
                        string label = summary;
                        string mapped;
                        if (!string.IsNullOrEmpty(edId) && manifest.Editions != null && manifest.Editions.TryGetValue(edId, out mapped)) label = mapped;
                        if (st == "supported")
                            return new EditionVerification { Ready = true, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.ready"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
                        if (st == "compatible")
                            return new EditionVerification { Ready = true, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.compatible"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
                        if (st == "unsupported")
                            return new EditionVerification { Ready = false, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.unsupported"), Subtitle = string.IsNullOrEmpty(label) ? summary : label };
                        return new EditionVerification { Ready = true, Status = "unknown", Title = Ui(manifest, "ui.home.status.unknown_edition"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
                    }
                }
                catch { }
            }

            var inst = InstallerCap(manifest);
            var hashed = new List<IDictionary<string, object>>();
            var fallback = new List<IDictionary<string, object>>();
            object edsObj;
            if (inst != null && inst.TryGetValue("editions", out edsObj) && edsObj is IList<object>)
            {
                foreach (var eObj in (IList<object>)edsObj)
                {
                    var ed = eObj as IDictionary<string, object>;
                    if (ed == null) continue;
                    object shaObj;
                    var shaMap = ed.TryGetValue("sha256", out shaObj) ? shaObj as IDictionary<string, object> : null;
                    if (shaMap != null && shaMap.Count > 0) hashed.Add(ed);
                    else fallback.Add(ed);
                }
            }

            var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ed in hashed)
            {
                var shaMap = (IDictionary<string, object>)ed["sha256"];
                bool allMatch = true;
                foreach (var kv in shaMap)
                {
                    string digest;
                    if (!cache.TryGetValue(kv.Key, out digest))
                    {
                        string safePath = ResolveContainedNoReparse(gameDir, kv.Key);
                        digest = safePath == null ? null : Sha256File(safePath);
                        cache[kv.Key] = digest;
                    }
                    string expected = kv.Value == null ? "" : kv.Value.ToString();
                    if (!string.Equals(digest ?? "", expected, StringComparison.OrdinalIgnoreCase)) { allMatch = false; break; }
                }
                if (allMatch) return MakeEdition(ed, manifest);
            }
            if (hashed.Count == 0 && fallback.Count > 0) return MakeEdition(fallback[0], manifest);
            if (hashed.Count > 0)
                return new EditionVerification { Ready = true, Status = "unknown", Title = Ui(manifest, "ui.home.status.unknown_edition"), Subtitle = "<GAME_DIR>" };
            return new EditionVerification { Ready = true, Status = "supported", Title = Ui(manifest, "ui.home.status.ready"), Subtitle = "<GAME_DIR>" };
        }

        public const int MaxGogBinParts = 128;

        public static GogInstallerInfo InspectGogInstaller(string path, ResolvedManifest manifest)
        {
            var result = new GogInstallerInfo();
            if (string.IsNullOrEmpty(path)) return result;
            var inst = InstallerCap(manifest);
            object prefObj, partsObj;
            string prefix = (inst != null && inst.TryGetValue("gogInstallerPrefix", out prefObj) && prefObj is string ? (string)prefObj : "setup_").ToLowerInvariant();
            int declaredParts = inst != null && inst.TryGetValue("gogBinParts", out partsObj) && MiniJson.IsNumber(partsObj)
                ? Convert.ToInt32(partsObj, CultureInfo.InvariantCulture) : 0;

            string exe = null;
            if (File.Exists(path))
            {
                string low = Path.GetFileName(path).ToLowerInvariant();
                if (low.StartsWith(prefix, StringComparison.Ordinal) && low.EndsWith(".exe", StringComparison.Ordinal)) exe = path;
            }
            else if (Directory.Exists(path))
            {
                var files = Directory.GetFiles(path);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(files);
                foreach (string f in files)
                {
                    string low = Path.GetFileName(f).ToLowerInvariant();
                    if (low.StartsWith(prefix, StringComparison.Ordinal) && low.EndsWith(".exe", StringComparison.Ordinal)) { exe = f; break; }
                }
            }
            if (exe == null) return result;
            result.InstallerExe = exe;
            string folder = Path.GetDirectoryName(exe) ?? "";
            string stem = Path.GetFileNameWithoutExtension(exe);
            if (declaredParts < 0 || declaredParts > MaxGogBinParts)
            {
                result.MissingParts.Add(stem + "-invalid-part-count.bin");
                return result;
            }
            int maxPart = declaredParts;
            try
            {
                foreach (string f in Directory.GetFiles(folder))
                {
                    string name = Path.GetFileName(f);
                    if (name.StartsWith(stem + "-", StringComparison.OrdinalIgnoreCase))
                    {
                        Match m = BinPartRegex.Match(name);
                        if (m.Success)
                        {
                            int pnum;
                            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out pnum) || pnum <= 0 || pnum > MaxGogBinParts)
                            {
                                result.MissingParts.Add(name);
                                return result;
                            }
                            if (pnum > maxPart) maxPart = pnum;
                        }
                    }
                }
            }
            catch { }
            for (int i = 1; i <= maxPart; i++)
            {
                string partName = stem + "-" + i.ToString(CultureInfo.InvariantCulture) + ".bin";
                result.ExpectedParts.Add(partName);
                if (!File.Exists(Path.Combine(folder, partName))) result.MissingParts.Add(partName);
            }
            return result;
        }

        static List<string> InstallerMatchTokens(ResolvedManifest manifest)
        {
            var tokens = new List<string>();
            var rawItems = new List<string>();
            object pidObj, gidsObj;
            if (manifest.Product != null && manifest.Product.TryGetValue("id", out pidObj) && pidObj is string)
                rawItems.Add((string)pidObj);
            if (!string.IsNullOrEmpty(manifest.ProductName))
                rawItems.Add(manifest.ProductName);
            rawItems.AddRange(DirNames(manifest));
            var inst = InstallerCap(manifest);
            if (inst != null && inst.TryGetValue("gogGameIds", out gidsObj) && gidsObj is IList<object>)
            {
                foreach (var g in (IList<object>)gidsObj)
                    if (g != null) rawItems.Add(g.ToString());
            }
            foreach (string item in rawItems)
            {
                string norm = Regex.Replace(item.ToLowerInvariant(), "[^a-z0-9]+", "");
                if (norm.Length >= 3 && !tokens.Contains(norm)) tokens.Add(norm);
            }
            return tokens;
        }

        public static List<GogInstallerInfo> DiscoverGogInstallers(ResolvedManifest manifest, SearchEnvironment env = null)
        {
            var cfg = env ?? new SearchEnvironment { Platform = manifest.Platform };
            string home = !string.IsNullOrEmpty(cfg.HomeDir) ? cfg.HomeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var inst = InstallerCap(manifest);
            object prefObj;
            string prefix = (inst != null && inst.TryGetValue("gogInstallerPrefix", out prefObj) && prefObj is string ? (string)prefObj : "setup_").ToLowerInvariant();
            bool specificPrefix = prefix != "setup_";
            var tokens = InstallerMatchTokens(manifest);

            var scanDirs = new List<string>
            {
                Path.Combine(home, "Downloads"),
                Path.Combine(home, "Desktop"),
                Path.Combine(home, "Documents"),
            };
            string downloads = scanDirs[0];
            if (Directory.Exists(downloads))
            {
                try
                {
                    foreach (string child in Directory.GetDirectories(downloads))
                    {
                        string cname = Path.GetFileName(child);
                        if (!DefaultSkipDirs.Contains(cname) && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                            scanDirs.Add(child);
                    }
                }
                catch { }
            }
            scanDirs.AddRange(cfg.ExtraRoots);

            var found = new List<GogInstallerInfo>();
            var seen = new HashSet<string>(cfg.Platform == "windows" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (string d in scanDirs)
            {
                if (!Directory.Exists(d)) continue;
                string[] files;
                try { files = Directory.GetFiles(d); }
                catch { continue; }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                Array.Reverse(files);
                foreach (string f in files)
                {
                    string name = Path.GetFileName(f);
                    string low = name.ToLowerInvariant();
                    if (!low.StartsWith(prefix, StringComparison.Ordinal) || !low.EndsWith(".exe", StringComparison.Ordinal)) continue;
                    if (!specificPrefix && tokens.Count > 0)
                    {
                        string stemNorm = Regex.Replace(Path.GetFileNameWithoutExtension(f).ToLowerInvariant(), "[^a-z0-9]+", "");
                        bool matched = false;
                        foreach (string tok in tokens)
                            if (stemNorm.IndexOf(tok, StringComparison.Ordinal) >= 0) { matched = true; break; }
                        if (!matched) continue;
                    }
                    string key = NormalizeGamePath(f);
                    if (seen.Contains(key)) continue;
                    var info = InspectGogInstaller(f, manifest);
                    if (info.Found)
                    {
                        seen.Add(key);
                        found.Add(info);
                    }
                }
            }
            return found;
        }

        public static string FindExtractorTool(string name, string appDir = null, Func<string, string> whichFn = null)
        {
            string exeName = Path.DirectorySeparatorChar == '\\' && !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? name + ".exe"
                : name;
            var dirs = new List<string>();
            string envTools = Environment.GetEnvironmentVariable("PSYLAUNCH_TOOLS_DIR");
            if (!string.IsNullOrEmpty(envTools)) dirs.Add(envTools);
            if (!string.IsNullOrEmpty(appDir)) dirs.Add(Path.Combine(appDir, "tools"));
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                if (!string.IsNullOrEmpty(baseDir)) dirs.Add(Path.Combine(baseDir, "tools"));
            }
            catch { }
            foreach (string d in dirs)
            {
                try
                {
                    string cand = Path.Combine(d, exeName);
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            Func<string, string> finder = whichFn ?? FindOnPath;
            string res = finder(exeName);
            if (!string.IsNullOrEmpty(res)) return res;
            return exeName != name ? finder(name) : null;
        }

        static long InstallerTotalBytes(GogInstallerInfo info)
        {
            long total = 0;
            if (info == null || string.IsNullOrEmpty(info.InstallerExe)) return 0;
            string folder = Path.GetDirectoryName(info.InstallerExe) ?? "";
            try { total += new FileInfo(info.InstallerExe).Length; } catch { }
            foreach (string part in info.ExpectedParts)
            {
                try { total += new FileInfo(Path.Combine(folder, part)).Length; } catch { }
            }
            return total;
        }

        static long DefaultFreeBytes(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return -1;
                var di = new DriveInfo(root);
                return di.AvailableFreeSpace;
            }
            catch { return -1; }
        }

        public static string ValidateArchiveEntryPath(string destRoot, string entryPath)
        {
            if (IsUnsafeRelative(entryPath))
                throw new InvalidOperationException("Unsafe archive entry path rejected: " + entryPath);
            string root = Path.GetFullPath(destRoot);
            if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)) root += Path.DirectorySeparatorChar;
            string candidate = Path.GetFullPath(Path.Combine(root, entryPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Archive entry escapes destination: " + entryPath);
            return candidate;
        }

        public static string DefaultGogInstallDir(ResolvedManifest manifest)
        {
            object pidObj;
            string pid = manifest.Product != null && manifest.Product.TryGetValue("id", out pidObj) && pidObj is string ? (string)pidObj : "game";
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "Psylaunch", pid, "Game");
        }

        public static void ValidateExtractedTree(string stagingDir)
        {
            if (string.IsNullOrEmpty(stagingDir) || !Directory.Exists(stagingDir)) return;
            foreach (string entry in Directory.GetFileSystemEntries(stagingDir, "*", SearchOption.AllDirectories))
            {
                FileAttributes attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Unsafe reparse point rejected in extracted tree: " + Path.GetFileName(entry));
            }
        }

        static string FindOnPath(string exeName)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator))
            {
                string dir = (rawDir ?? "").Trim();
                if (dir.Length == 0) continue;
                try
                {
                    string cand = Path.Combine(dir, exeName);
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            return null;
        }

        static int RunCaptureProcess(string fileName, string[] args, out string stdoutText, out string stderrText)
        {
            var psi = new ProcessStartInfo(fileName, GameAdapterRunner.JoinQuotedArgs(args))
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using (var proc = Process.Start(psi))
            {
                if (proc == null) throw new InvalidOperationException("Failed to start " + fileName);
                stdoutText = proc.StandardOutput.ReadToEnd();
                stderrText = proc.StandardError.ReadToEnd();
                proc.WaitForExit();
                return proc.ExitCode;
            }
        }

        static int RunStreamingProcess(
            string fileName,
            string[] args,
            bool useShellExecute,
            string workingDir,
            Action<double, string> onProgress,
            Func<bool> isCancelled,
            Dictionary<string, string> uiStrings,
            out string stderrText)
        {
            stderrText = "";
            if (isCancelled != null && isCancelled())
                throw new InstallerCanceledException(ManifestLoader.UiText(uiStrings, "ui.installer.canceled"));
            var psi = new ProcessStartInfo(fileName, useShellExecute ? string.Join(" ", args) : GameAdapterRunner.JoinQuotedArgs(args))
            {
                WorkingDirectory = workingDir,
                UseShellExecute = useShellExecute,
                RedirectStandardOutput = !useShellExecute,
                RedirectStandardError = !useShellExecute,
                CreateNoWindow = !useShellExecute,
            };
            if (!useShellExecute)
            {
                string toolDir = Path.GetDirectoryName(fileName);
                if (!string.IsNullOrEmpty(toolDir))
                {
                    string curPath = Environment.GetEnvironmentVariable("PATH") ?? "";
                    psi.EnvironmentVariables["PATH"] = curPath.Length > 0 ? toolDir + Path.PathSeparator + curPath : toolDir;
                }
            }
            using (var job = new ProcessJobHandle())
            using (var proc = Process.Start(psi))
            {
                if (proc == null) throw new InvalidOperationException("Failed to start " + fileName);
                job.Assign(proc);
                string errBuf = "";
                System.Threading.Thread errThread = null;
                if (!useShellExecute)
                {
                    errThread = new System.Threading.Thread(() =>
                    {
                        try { errBuf = proc.StandardError.ReadToEnd(); } catch { }
                    }) { IsBackground = true };
                    errThread.Start();
                }
                double frac = 0.15;
                if (!useShellExecute)
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
                        if (isCancelled != null && isCancelled())
                        {
                            ProcessTreeKiller.TerminateTree(proc, job);
                            if (errThread != null) errThread.Join(500);
                            throw new InstallerCanceledException(ManifestLoader.UiText(uiStrings, "ui.installer.canceled"));
                        }
                        string trimmed = line.Trim();
                        if (onProgress != null && trimmed.Length > 0 && (trimmed.StartsWith("- \"", StringComparison.Ordinal) || trimmed.IndexOf("Extracting", StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            frac = Math.Min(0.92, frac + 0.005);
                            int pct = (int)Math.Round(frac * 100.0);
                            onProgress(frac, ManifestLoader.UiText(uiStrings, "ui.installer.extracting_progress", new KeyValuePair<string, string>("percent", pct.ToString(CultureInfo.InvariantCulture))));
                        }
                    }
                    proc.WaitForExit();
                }
                else
                {
                    while (!proc.WaitForExit(150))
                    {
                        if (isCancelled != null && isCancelled())
                        {
                            ProcessTreeKiller.TerminateTree(proc, job);
                            if (errThread != null) errThread.Join(500);
                            throw new InstallerCanceledException(ManifestLoader.UiText(uiStrings, "ui.installer.canceled"));
                        }
                    }
                }
                if (errThread != null) errThread.Join(1000);
                stderrText = errBuf;
                if (isCancelled != null && isCancelled())
                    throw new InstallerCanceledException(ManifestLoader.UiText(uiStrings, "ui.installer.canceled"));
                return proc.ExitCode;
            }
        }

        public static string ExtractGogInstaller(
            string installerPath,
            ResolvedManifest manifest,
            string destDir = null,
            Func<string, string[], int> runInstaller = null,
            string appDir = null,
            Action<double, string> onProgress = null,
            Func<bool> isCancelled = null,
            Func<string, long> freeBytesFn = null)
        {
            var info = InspectGogInstaller(installerPath, manifest);
            if (!info.Found) throw new InvalidOperationException("Selected file or folder does not contain a matching GOG installer (.exe).");
            if (!info.Complete) throw new InvalidOperationException("Missing GOG installer parts: " + string.Join(", ", info.MissingParts.ToArray()));
            if (isCancelled != null && isCancelled())
                throw new InstallerCanceledException(Ui(manifest, "ui.installer.canceled"));

            string target = string.IsNullOrEmpty(destDir) ? DefaultGogInstallDir(manifest) : destDir;
            string parent = Path.GetDirectoryName(target) ?? ".";
            Directory.CreateDirectory(parent);

            var inst = InstallerCap(manifest);
            object reqObj;
            long declaredReq = inst != null && inst.TryGetValue("requiredBytes", out reqObj) && MiniJson.IsNumber(reqObj)
                ? Convert.ToInt64(reqObj, CultureInfo.InvariantCulture) : 0L;
            long estReq = (long)(InstallerTotalBytes(info) * 2.2);
            long requiredBytes = Math.Max(declaredReq, estReq);
            if (requiredBytes > 0)
            {
                Func<string, long> availFn = freeBytesFn ?? DefaultFreeBytes;
                long avail = availFn(parent);
                if (avail >= 0 && avail < requiredBytes)
                {
                    throw new InvalidOperationException(ManifestLoader.UiText(
                        manifest.UiStrings,
                        "ui.installer.low_disk_space",
                        new KeyValuePair<string, string>("required", FormatBytes(requiredBytes)),
                        new KeyValuePair<string, string>("available", FormatBytes(avail))));
                }
            }

            if (onProgress != null) onProgress(0.05, Ui(manifest, "ui.installer.extracting"));

            string staging = Path.Combine(parent, "." + Path.GetFileName(target) + ".extracting-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(staging);
            try
            {
                string[] args = {
                    "/VERYSILENT",
                    "/SILENT",
                    "/NOGUI",
                    "/SP-",
                    "/SUPPRESSMSGBOXES",
                    "/NORESTART",
                    "/DIR=\"" + staging + "\"",
                };
                int rc;
                string inno = runInstaller == null ? FindExtractorTool("innoextract", appDir) : null;
                if (runInstaller != null)
                {
                    if (isCancelled != null && isCancelled())
                        throw new InstallerCanceledException(Ui(manifest, "ui.installer.canceled"));
                    rc = runInstaller(info.InstallerExe, args);
                    if (isCancelled != null && isCancelled())
                        throw new InstallerCanceledException(Ui(manifest, "ui.installer.canceled"));
                }
                else if (!string.IsNullOrEmpty(inno))
                {
                    string listOut, listErr;
                    int lrc = RunCaptureProcess(inno, new[] { "--list", info.InstallerExe }, out listOut, out listErr);
                    if (lrc != 0) throw new InvalidOperationException("innoextract --list failed (" + lrc + "): " + listErr.Trim());
                    foreach (string rawLine in (listOut ?? "").Split('\n'))
                    {
                        Match lm = Regex.Match(rawLine.Trim(), "^-\\s+\"([^\"]+)\"");
                        if (lm.Success) ValidateArchiveEntryPath(staging, lm.Groups[1].Value);
                    }
                    if (onProgress != null)
                    {
                        onProgress(0.15, ManifestLoader.UiText(manifest.UiStrings, "ui.installer.extracting_progress", new KeyValuePair<string, string>("percent", "15")));
                    }
                    string extErr;
                    rc = RunStreamingProcess(
                        inno,
                        new[] { "--extract", "--output-dir", staging, info.InstallerExe },
                        false,
                        Path.GetDirectoryName(info.InstallerExe) ?? "",
                        onProgress,
                        isCancelled,
                        manifest.UiStrings,
                        out extErr);
                    if (rc != 0) throw new InvalidOperationException("innoextract --extract failed (" + rc + "): " + extErr.Trim());
                }
                else
                {
                    string extErr;
                    rc = RunStreamingProcess(
                        info.InstallerExe,
                        args,
                        true,
                        Path.GetDirectoryName(info.InstallerExe) ?? "",
                        onProgress,
                        isCancelled,
                        manifest.UiStrings,
                        out extErr);
                }
                if (rc != 0) throw new InvalidOperationException("GOG installer exited with code " + rc);

                if (isCancelled != null && isCancelled())
                    throw new InstallerCanceledException(Ui(manifest, "ui.installer.canceled"));

                ValidateExtractedTree(staging);
                string candidate = staging;
                List<string> missing;
                if (!HasFileMarkers(candidate, manifest, out missing))
                {
                    string appSub = Path.Combine(staging, "app");
                    if (Directory.Exists(appSub) && HasFileMarkers(appSub, manifest, out missing)) candidate = appSub;
                }
                if (!HasFileMarkers(candidate, manifest, out missing))
                    throw new InvalidOperationException("Extracted archive is missing expected files: " + string.Join(", ", missing.ToArray()));

                string backup = null;
                if (Directory.Exists(target))
                {
                    backup = Path.Combine(parent, "." + Path.GetFileName(target) + ".bak-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.Move(target, backup);
                }
                try { Directory.Move(candidate, target); }
                catch
                {
                    if (backup != null && Directory.Exists(backup) && !Directory.Exists(target))
                        Directory.Move(backup, target);
                    throw;
                }
                if (backup != null && Directory.Exists(backup))
                {
                    try { Directory.Delete(backup, true); } catch { }
                }
                if (onProgress != null) onProgress(1.0, Ui(manifest, "ui.installer.complete"));
                return target;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); } catch { }
                }
            }
        }
    }
}
