// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Psylaunch;

namespace Psylaunch.Setup
{
    public sealed class SetupConfig
    {
        static readonly Regex ProductIdRegex = new Regex(@"^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
        static readonly Regex SchemeRegex = new Regex(@"^[A-Za-z][A-Za-z0-9+.-]*$", RegexOptions.CultureInvariant);
        static readonly char[] WinInvalidNameChars = new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

        public string ProductId { get; set; }
        public string AppName { get; set; }
        public string Eyebrow { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string RepositoryUrl { get; set; }
        public string ExeName { get; set; }
        public string SetupFileName { get; set; }
        public string DefaultInstallSubdir { get; set; }
        public string AccentColor { get; set; }
        public string HeroStart { get; set; }
        public string HeroEnd { get; set; }
        public List<string> UriSchemes { get; set; }
        public List<string> ProcessNames { get; set; }
        public Dictionary<string, string> UiStrings { get; set; }

        public SetupConfig()
        {
            ProductId = "";
            AppName = "";
            Eyebrow = "";
            Version = "";
            Publisher = "";
            RepositoryUrl = "";
            ExeName = "";
            SetupFileName = "";
            DefaultInstallSubdir = "";
            AccentColor = "";
            HeroStart = "#1b2838";
            HeroEnd = "#0f172a";
            UriSchemes = new List<string>();
            ProcessNames = new List<string>();
            UiStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public string UninstallRegistryKey
        {
            get { return @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + ProductId; }
        }

        public string ManifestFileName
        {
            get { return ".psylaunch-installed-files.txt"; }
        }

        public string ShortcutFileName
        {
            get { return SanitizeShortcutStem(AppName, ProductId) + ".lnk"; }
        }

        public string UninstallShortcutFileName
        {
            get { return "Uninstall " + SanitizeShortcutStem(AppName, ProductId) + ".lnk"; }
        }

        public string DefaultInstallDir
        {
            get
            {
                string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string sub = string.IsNullOrEmpty(DefaultInstallSubdir) ? ProductId : DefaultInstallSubdir;
                return Path.Combine(baseDir, "Programs", sub);
            }
        }

        public string TempFolderPrefix
        {
            get { return "psylaunch-setup-" + ProductId + "-"; }
        }

        public string TempUninstallExe
        {
            get { return "psylaunch-uninstall.exe"; }
        }

        static string GetString(IDictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is string)
                return ((string)val).Trim();
            return "";
        }

        static bool IsSafeExeFilename(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
            if (name.StartsWith(".", StringComparison.Ordinal) || name.Contains("..")) return false;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf(':') >= 0) return false;
            return ProductIdRegex.IsMatch(name);
        }

        static string SanitizeShortcutStem(string appName, string fallback)
        {
            string raw = string.IsNullOrWhiteSpace(appName) ? (fallback ?? "") : appName.Trim();
            var sb = new StringBuilder(raw.Length);
            char[] osInvalid = Path.GetInvalidFileNameChars();
            foreach (char ch in raw)
            {
                if (ch < 0x20 || Array.IndexOf(WinInvalidNameChars, ch) >= 0 || Array.IndexOf(osInvalid, ch) >= 0)
                    continue;
                sb.Append(ch);
            }
            string cleaned = sb.ToString().Trim().TrimEnd('.');
            return cleaned.Length > 0 ? cleaned : (fallback ?? "App");
        }

        public static SetupConfig FromJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidDataException("setup-config.json is empty.");
            var doc = MiniJson.Parse(json) as IDictionary<string, object>;
            if (doc == null)
                throw new InvalidDataException("setup-config.json must be a JSON object.");

            var cfg = new SetupConfig
            {
                ProductId = GetString(doc, "productId"),
                AppName = GetString(doc, "appName"),
                Eyebrow = GetString(doc, "eyebrow"),
                Version = GetString(doc, "version"),
                Publisher = GetString(doc, "publisher"),
                RepositoryUrl = GetString(doc, "repositoryUrl"),
                ExeName = GetString(doc, "exeName"),
                SetupFileName = GetString(doc, "setupFileName"),
                DefaultInstallSubdir = GetString(doc, "defaultInstallSubdir"),
                AccentColor = GetString(doc, "accentColor"),
            };

            string heroStart = GetString(doc, "heroStart");
            if (!string.IsNullOrEmpty(heroStart)) cfg.HeroStart = heroStart;
            string heroEnd = GetString(doc, "heroEnd");
            if (!string.IsNullOrEmpty(heroEnd)) cfg.HeroEnd = heroEnd;

            if (string.IsNullOrEmpty(cfg.ProductId) || !ProductIdRegex.IsMatch(cfg.ProductId))
                throw new InvalidDataException("Invalid productId in setup-config.json.");
            if (string.IsNullOrEmpty(cfg.AppName))
                throw new InvalidDataException("Missing appName in setup-config.json.");
            if (string.IsNullOrEmpty(cfg.Version))
                throw new InvalidDataException("Missing version in setup-config.json.");
            if (string.IsNullOrEmpty(cfg.ExeName))
                cfg.ExeName = cfg.ProductId + ".exe";
            if (!IsSafeExeFilename(cfg.ExeName))
                throw new InvalidDataException("Invalid exeName in setup-config.json: " + cfg.ExeName);
            if (string.IsNullOrEmpty(cfg.SetupFileName))
                cfg.SetupFileName = cfg.ProductId + "-setup.exe";
            if (!IsSafeExeFilename(cfg.SetupFileName))
                throw new InvalidDataException("Invalid setupFileName in setup-config.json: " + cfg.SetupFileName);
            if (!string.IsNullOrEmpty(cfg.DefaultInstallSubdir))
            {
                if (cfg.DefaultInstallSubdir.IndexOf('/') >= 0 || cfg.DefaultInstallSubdir.IndexOf('\\') >= 0 ||
                    cfg.DefaultInstallSubdir.IndexOf(':') >= 0 || cfg.DefaultInstallSubdir.Contains(".."))
                    throw new InvalidDataException("Invalid defaultInstallSubdir in setup-config.json.");
            }

            object schemesObj;
            if (doc.TryGetValue("uriSchemes", out schemesObj) && schemesObj is IList<object>)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in (IList<object>)schemesObj)
                {
                    string scheme = (item as string ?? "").Trim();
                    if (string.IsNullOrEmpty(scheme)) continue;
                    if (!SchemeRegex.IsMatch(scheme))
                        throw new InvalidDataException("Invalid URI scheme in setup-config.json: " + scheme);
                    if (seen.Add(scheme))
                        cfg.UriSchemes.Add(scheme);
                }
            }

            var procSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string exeStem = Path.GetFileNameWithoutExtension(cfg.ExeName);
            if (!string.IsNullOrEmpty(exeStem) && procSeen.Add(exeStem))
                cfg.ProcessNames.Add(exeStem);
            object procsObj;
            if (doc.TryGetValue("processNames", out procsObj) && procsObj is IList<object>)
            {
                foreach (var item in (IList<object>)procsObj)
                {
                    string name = (item as string ?? "").Trim();
                    if (!string.IsNullOrEmpty(name) && procSeen.Add(name))
                        cfg.ProcessNames.Add(name);
                }
            }

            object uiObj;
            if (doc.TryGetValue("uiStrings", out uiObj) && uiObj is IDictionary<string, object>)
            {
                foreach (var kv in (IDictionary<string, object>)uiObj)
                {
                    if (kv.Value is string)
                        cfg.UiStrings[kv.Key] = (string)kv.Value;
                }
            }
            return cfg;
        }

        public string FormatString(string key, params KeyValuePair<string, string>[] extraTokens)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string tpl;
            if (!UiStrings.TryGetValue(key, out tpl) || tpl == null)
                return key;
            string result = tpl
                .Replace("{product}", AppName ?? "")
                .Replace("{version}", Version ?? "");
            if (extraTokens != null)
            {
                for (int i = 0; i < extraTokens.Length; i++)
                    result = result.Replace("{" + extraTokens[i].Key + "}", extraTokens[i].Value ?? "");
            }
            return result;
        }

        static bool IsReservedDeviceName(string segment)
        {
            int dot = segment.IndexOf('.');
            string stem = (dot >= 0 ? segment.Substring(0, dot) : segment).TrimEnd().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL")
                return true;
            if (stem.Length == 4 &&
                (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)))
            {
                char suffix = stem[3];
                if ("0123456789\u00B9\u00B2\u00B3".IndexOf(suffix) >= 0)
                    return true;
            }
            return false;
        }

        public static string ValidatePayloadEntryPath(string rootDir, string entryName)
        {
            if (string.IsNullOrEmpty(rootDir))
                throw new InvalidDataException("Install root directory is empty.");
            if (string.IsNullOrEmpty(entryName))
                throw new InvalidDataException("The installer payload contains an empty path.");
            if (entryName.IndexOf(':') >= 0)
                throw new InvalidDataException("The installer payload contains a drive or stream path.");
            if (entryName.StartsWith("/", StringComparison.Ordinal) || entryName.StartsWith("\\", StringComparison.Ordinal))
                throw new InvalidDataException("The installer payload contains a rooted path.");
            if (Path.IsPathRooted(entryName))
                throw new InvalidDataException("The installer payload contains an absolute path.");

            string[] rawParts = entryName.Replace('\\', '/').Split('/');
            char[] osInvalid = Path.GetInvalidFileNameChars();
            for (int i = 0; i < rawParts.Length; i++)
            {
                string part = rawParts[i];
                if (part.Length == 0 || part == "." || part == "..")
                    throw new InvalidDataException("The installer payload contains an invalid path segment.");
                if (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal))
                    throw new InvalidDataException("The installer payload contains a trailing dot or space.");
                for (int c = 0; c < part.Length; c++)
                {
                    char ch = part[c];
                    if (ch < 0x20 || Array.IndexOf(WinInvalidNameChars, ch) >= 0 || Array.IndexOf(osInvalid, ch) >= 0)
                        throw new InvalidDataException("The installer payload contains an invalid character.");
                }
                if (IsReservedDeviceName(part))
                    throw new InvalidDataException("The installer payload contains a reserved device name.");
            }

            string root = Path.GetFullPath(rootDir);
            string combined = string.Join(Path.DirectorySeparatorChar.ToString(), rawParts);
            string target = Path.GetFullPath(Path.Combine(root, combined));
            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The installer payload contains a path outside the install folder.");
            return target;
        }

        public static List<string> ComputeDroppedFiles(IEnumerable<string> previousManifestLines, IEnumerable<string> currentInstalledFiles)
        {
            var current = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (currentInstalledFiles != null)
            {
                foreach (string item in currentInstalledFiles)
                {
                    string norm = (item ?? "").Trim().Replace('/', '\\');
                    if (norm.Length > 0) current.Add(norm);
                }
            }
            var dropped = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (previousManifestLines != null)
            {
                foreach (string item in previousManifestLines)
                {
                    string norm = (item ?? "").Trim().Replace('/', '\\');
                    if (norm.Length == 0 || current.Contains(norm)) continue;
                    if (seen.Add(norm)) dropped.Add(norm);
                }
            }
            dropped.Sort(StringComparer.OrdinalIgnoreCase);
            return dropped;
        }
    }

    public sealed class SetupCliArgs
    {
        public bool Install { get; set; }
        public bool Uninstall { get; set; }
        public bool Silent { get; set; }
        public bool KeepShortcuts { get; set; }
        public bool NoDesktop { get; set; }
        public bool NoStartMenu { get; set; }
        public bool OpenAfter { get; set; }
        public bool FromTemp { get; set; }
        public int WaitPid { get; set; }
        public string TargetDir { get; set; }
        public string Theme { get; set; }
        public string SnapshotDir { get; set; }

        static string TrimQuotes(string value)
        {
            if (value == null) return "";
            string trimmed = value.Trim();
            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')
                return trimmed.Substring(1, trimmed.Length - 2);
            return trimmed.Trim('"');
        }

        public static SetupCliArgs Parse(string[] args)
        {
            var parsed = new SetupCliArgs();
            if (args == null) return parsed;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.IsNullOrEmpty(a)) continue;
                if (string.Equals(a, "/install", StringComparison.OrdinalIgnoreCase)) parsed.Install = true;
                else if (string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)) parsed.Uninstall = true;
                else if (string.Equals(a, "/silent", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "/verysilent", StringComparison.OrdinalIgnoreCase)) parsed.Silent = true;
                else if (string.Equals(a, "/keepshortcuts", StringComparison.OrdinalIgnoreCase)) parsed.KeepShortcuts = true;
                else if (string.Equals(a, "/nodesktop", StringComparison.OrdinalIgnoreCase)) parsed.NoDesktop = true;
                else if (string.Equals(a, "/nostartmenu", StringComparison.OrdinalIgnoreCase)) parsed.NoStartMenu = true;
                else if (string.Equals(a, "/open", StringComparison.OrdinalIgnoreCase)) parsed.OpenAfter = true;
                else if (string.Equals(a, "/fromtemp", StringComparison.OrdinalIgnoreCase)) parsed.FromTemp = true;
                else if (a.StartsWith("/waitpid=", StringComparison.OrdinalIgnoreCase))
                {
                    int pid;
                    if (int.TryParse(TrimQuotes(a.Substring(9)), NumberStyles.Integer, CultureInfo.InvariantCulture, out pid) && pid > 0)
                        parsed.WaitPid = pid;
                }
                else if (a.StartsWith("/dir=", StringComparison.OrdinalIgnoreCase))
                    parsed.TargetDir = TrimQuotes(a.Substring(5));
                else if (a.StartsWith("/theme=", StringComparison.OrdinalIgnoreCase))
                    parsed.Theme = TrimQuotes(a.Substring(7)).ToLowerInvariant();
                else if (a.StartsWith("/snapshot=", StringComparison.OrdinalIgnoreCase))
                    parsed.SnapshotDir = TrimQuotes(a.Substring(10));
            }
            return parsed;
        }
    }
}
