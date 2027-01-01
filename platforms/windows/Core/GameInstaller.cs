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
        public List<string> ExtraRoots { get; set; }
        public Dictionary<string, string> EnvVars { get; set; }

        public SearchEnvironment()
        {
            Platform = "windows";
            SteamRoots = new List<string>();
            GogRegistryPaths = new List<string>();
            FixedDrives = new List<string>();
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

        static string ResolveContainedNoReparse(string rootDir, string relPath)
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
                    cur = Path.Combine(cur, part);
                    if (File.Exists(cur) || Directory.Exists(cur))
                    {
                        if ((File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0) return null;
                    }
                }
                string full = Path.GetFullPath(Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar)));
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

        static string GetEnv(SearchEnvironment env, string key, string fallback)
        {
            string v;
            if (env.EnvVars != null && env.EnvVars.TryGetValue(key, out v) && !string.IsNullOrEmpty(v)) return v;
            string sys = Environment.GetEnvironmentVariable(key);
            return !string.IsNullOrEmpty(sys) ? sys : fallback;
        }

        static string ExpandLocator(string raw, string home, SearchEnvironment env)
        {
            string text = raw;
            if (text == "~" || text.StartsWith("~/", StringComparison.Ordinal) || text.StartsWith("~\\", StringComparison.Ordinal))
                text = home + text.Substring(1);
            text = text.Replace("$GAMES", Path.Combine(home, "Games"));
            text = text.Replace("$LOCALAPPDATA", GetEnv(env, "LOCALAPPDATA", Path.Combine(home, "AppData", "Local")));
            text = text.Replace("$APPDATA", GetEnv(env, "APPDATA", Path.Combine(home, "AppData", "Roaming")));
            text = text.Replace("$PROGRAMFILES_X86", GetEnv(env, "ProgramFiles(x86)", Path.Combine(home, "Program Files (x86)")));
            text = text.Replace("$PROGRAMFILES", GetEnv(env, "ProgramFiles", Path.Combine(home, "Program Files")));
            text = text.Replace("$DRIVE_C", GetEnv(env, "SystemDrive", "C:") + Path.DirectorySeparatorChar);
            return text.Replace('/', Path.DirectorySeparatorChar);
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
            object appIdObj;
            string steamAppId = inst != null && inst.TryGetValue("steamAppId", out appIdObj) && appIdObj != null ? appIdObj.ToString().Trim() : "";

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
                    object srcObj, pathsObj;
                    string src = rule.TryGetValue("source", out srcObj) && srcObj is string ? (string)srcObj : "native";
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
                            rawCandidates.Add(new KeyValuePair<string, string>(ExpandLocator(rp, home, cfg), src));
                        }
                    }
                }
            }

            var steamRoots = new List<string>(cfg.SteamRoots);
            var gogPaths = new List<string>(cfg.GogRegistryPaths);
            if (cfg.SteamRoots.Count == 0 && cfg.GogRegistryPaths.Count == 0 && cfg.FixedDrives.Count == 0)
            {
                ReadWindowsRegistryPaths(steamRoots, gogPaths);
            }
            foreach (string gp in gogPaths) rawCandidates.Add(new KeyValuePair<string, string>(gp, "gog"));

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

            foreach (string n in names)
            {
                rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(home, "Games", n), "native"));
                rawCandidates.Add(new KeyValuePair<string, string>(Path.Combine(home, "GOG Games", n), "gog"));
            }

            var allSteamLibs = new List<string>();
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

        static string Ui(ResolvedManifest manifest, string key, string fallback)
        {
            string v;
            return manifest.UiStrings != null && manifest.UiStrings.TryGetValue(key, out v) && v != null ? v : fallback;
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
                return new EditionVerification { Ready = true, Status = "supported", EditionId = edId, Title = Ui(manifest, "ui.home.status.ready", "Ready to launch"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
            if (st == "compatible")
                return new EditionVerification { Ready = true, Status = "compatible", EditionId = edId, Title = Ui(manifest, "ui.home.status.compatible", "Compatible game copy"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
            return new EditionVerification { Ready = false, Status = "unsupported", EditionId = edId, Title = Ui(manifest, "ui.home.status.unsupported", "Unsupported or encrypted game copy"), Subtitle = label };
        }

        public static EditionVerification VerifyGameEdition(
            string gameDir,
            ResolvedManifest manifest,
            GameAdapterRunner adapterRunner = null,
            string dataDir = null,
            bool invokeAdapter = false)
        {
            string missingTitle = Ui(manifest, "ui.home.status.missing_game", "No game folder selected");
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
                            return new EditionVerification { Ready = true, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.ready", "Ready to launch"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
                        if (st == "compatible")
                            return new EditionVerification { Ready = true, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.compatible", "Compatible game copy"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
                        if (st == "unsupported")
                            return new EditionVerification { Ready = false, Status = st, EditionId = edId, Title = Ui(manifest, "ui.home.status.unsupported", "Unsupported or encrypted game copy"), Subtitle = string.IsNullOrEmpty(label) ? summary : label };
                        return new EditionVerification { Ready = true, Status = "unknown", Title = Ui(manifest, "ui.home.status.unknown_edition", "Unverified game copy"), Subtitle = string.IsNullOrEmpty(label) ? "<GAME_DIR>" : label };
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
                return new EditionVerification { Ready = true, Status = "unknown", Title = Ui(manifest, "ui.home.status.unknown_edition", "Unverified game copy"), Subtitle = "<GAME_DIR>" };
            return new EditionVerification { Ready = true, Status = "supported", Title = Ui(manifest, "ui.home.status.ready", "Ready to launch"), Subtitle = "<GAME_DIR>" };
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

        public static string ExtractGogInstaller(
            string installerPath,
            ResolvedManifest manifest,
            string destDir = null,
            Func<string, string[], int> runInstaller = null)
        {
            var info = InspectGogInstaller(installerPath, manifest);
            if (!info.Found) throw new InvalidOperationException("Selected file or folder does not contain a matching GOG installer (.exe).");
            if (!info.Complete) throw new InvalidOperationException("Missing GOG installer parts: " + string.Join(", ", info.MissingParts.ToArray()));

            string target = string.IsNullOrEmpty(destDir) ? DefaultGogInstallDir(manifest) : destDir;
            string parent = Path.GetDirectoryName(target) ?? ".";
            Directory.CreateDirectory(parent);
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
                string inno = runInstaller == null ? FindOnPath("innoextract.exe") : null;
                if (runInstaller != null)
                {
                    rc = runInstaller(info.InstallerExe, args);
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
                    string extOut, extErr;
                    rc = RunCaptureProcess(inno, new[] { "--extract", "--output-dir", staging, info.InstallerExe }, out extOut, out extErr);
                    if (rc != 0) throw new InvalidOperationException("innoextract --extract failed (" + rc + "): " + extErr.Trim());
                }
                else
                {
                    var psi = new ProcessStartInfo(info.InstallerExe, string.Join(" ", args))
                    {
                        WorkingDirectory = Path.GetDirectoryName(info.InstallerExe),
                        UseShellExecute = true,
                    };
                    using (var proc = Process.Start(psi))
                    {
                        if (proc == null) throw new InvalidOperationException("Failed to start GOG installer.");
                        proc.WaitForExit();
                        rc = proc.ExitCode;
                    }
                }
                if (rc != 0) throw new InvalidOperationException("GOG installer exited with code " + rc);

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
