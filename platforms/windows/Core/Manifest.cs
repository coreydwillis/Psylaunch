// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class ManifestException : Exception
    {
        public ManifestException(string message) : base(message) { }
    }

    public sealed class ChoiceOption
    {
        public object Value { get; set; }
        public string Label { get; set; }
    }

    public sealed class ControlSpec
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public List<string> Keywords { get; set; }
        public object DefaultValue { get; set; }
        public bool HasDefault { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public double? Step { get; set; }
        public List<ChoiceOption> Choices { get; set; }
        public string DynamicSource { get; set; }
        public IDictionary<string, object> Bind { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public IDictionary<string, object> EnabledWhen { get; set; }
        public string BuiltinAction { get; set; }
        public string ActionId { get; set; }
        public string Unit { get; set; }
        public string Placeholder { get; set; }
        public string ButtonLabel { get; set; }
        public string PickerMode { get; set; }
        public List<RebindActionSpec> Actions { get; set; }
        public List<RebindPresetSpec> Presets { get; set; }
        public string BindingControlId { get; set; }
        public string RebindControlId { get; set; }
        public List<string> SupportedTypes { get; set; }
        public Dictionary<string, string> Callouts { get; set; }
        public Dictionary<string, string> SlotControls { get; set; }
        public List<DiagramHintSpec> ExtraHints { get; set; }
        public string LinkKey { get; set; }
        public SubtitlePreviewSpec SubtitlePreview { get; set; }
        public bool DetailsPane { get; set; }
        public bool ShowConflicts { get; set; }
        public bool AllowZipDrop { get; set; }
    }

    public sealed class DiagramHintSpec
    {
        public string Template { get; set; }
        public List<string> Layouts { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public Dictionary<string, string> Vars { get; set; }
    }

    public sealed class SubtitlePreviewSpec
    {
        public string Speaker { get; set; }
        public string Sample { get; set; }
        public string EnabledControlId { get; set; }
        public string ColorControlId { get; set; }
        public string ColorPresetControlId { get; set; }
        public string SizeControlId { get; set; }
        public string BackgroundControlId { get; set; }
    }

    public sealed class RebindActionSpec
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public string Group { get; set; }
        public List<string> AllowedDevices { get; set; }
        public Dictionary<string, string> DefaultBindings { get; set; }
        public bool AllowEmpty { get; set; }
    }

    public sealed class RebindPresetSpec
    {
        public string Id { get; set; }
        public string Label { get; set; }
        public Dictionary<string, Dictionary<string, string>> Bindings { get; set; }
    }

    public sealed class SectionSpec
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public List<ControlSpec> Controls { get; set; }
        public bool Collapsible { get; set; }
        public bool DefaultCollapsed { get; set; }
    }

    public sealed class TabSpec
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Kind { get; set; }
        public string Icon { get; set; }
        public bool RestoreDefaults { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public List<SectionSpec> Sections { get; set; }
    }

    public sealed class HomeRowSpec
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Badge { get; set; }
        public string Icon { get; set; }
        public string DynamicBadge { get; set; }
        public string ActionKind { get; set; }
        public string ActionTarget { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public IDictionary<string, object> EnabledWhen { get; set; }
    }

    public sealed class HomeSpec
    {
        public string LaunchTitle { get; set; }
        public string LaunchSubtitle { get; set; }
        public List<HomeRowSpec> Rows { get; set; }
    }

    public sealed class HostingSessionFields
    {
        public bool ShowRoomName { get; set; }
        public bool ShowVisibility { get; set; }
        public bool ShowRoomCode { get; set; }
        public bool ShowPassword { get; set; }
        public bool ShowPort { get; set; }
        public bool ShowSaveSlot { get; set; }
        public bool ShowLanAddress { get; set; }
        public int DefaultPort { get; set; }

        public HostingSessionFields()
        {
            ShowRoomName = true;
            ShowVisibility = true;
            ShowRoomCode = true;
            ShowPassword = true;
            ShowPort = true;
            ShowSaveSlot = true;
            ShowLanAddress = false;
            DefaultPort = 27777;
        }
    }

    public sealed class HostingGroupSpec
    {
        public string Id { get; set; }
        public string TitleKey { get; set; }
        public string Title { get; set; }
        public bool UseModeTitle { get; set; }
    }

    public sealed class HostingModeSpec
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Help { get; set; }
        public bool PicksWorld { get; set; }
        public string WorldVisibleWhenRule { get; set; }
        public object WorldVisibleWhenEquals { get; set; }
    }

    public sealed class HostingWorldSpec
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string GroupKey { get; set; }
    }

    public sealed class HostingRuleSpec
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Help { get; set; }
        public string GroupKey { get; set; }
        public string Type { get; set; }
        public object DefaultValue { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public double? Step { get; set; }
        public bool Whole { get; set; }
        public List<ChoiceOption> Choices { get; set; }
        public List<string> Modes { get; set; }
        public Dictionary<string, object> ModeDefaults { get; set; }
    }

    public sealed class HostingSpec
    {
        public List<HostingGroupSpec> Groups { get; set; }
        public List<HostingModeSpec> Modes { get; set; }
        public List<HostingWorldSpec> Worlds { get; set; }
        public List<HostingRuleSpec> Rules { get; set; }
        public HostingSessionFields SessionFields { get; set; }
    }

    public sealed class RadialWheelTheme
    {
        public string SectorBackground { get; set; }
        public double SectorAlpha { get; set; }
        public string SelectedBackground { get; set; }
        public double SelectedAlpha { get; set; }
        public string Border { get; set; }
        public string SelectedBorder { get; set; }
        public double SelectedBorderWidth { get; set; }
        public string Icon { get; set; }
        public string SelectedIcon { get; set; }
        public double DiameterViewportRatio { get; set; }
        public double MinDiameter { get; set; }
        public double MaxDiameter { get; set; }
        public double InnerRadiusRatio { get; set; }
        public int SlotCount { get; set; }
        public double Deadzone { get; set; }

        public RadialWheelTheme()
        {
            SectorBackground = "#14161A";
            SectorAlpha = 0.88;
            SelectedBackground = "#2A2E36";
            SelectedAlpha = 0.94;
            Border = "#3C4048";
            SelectedBorder = "#FFFFFF";
            SelectedBorderWidth = 2.0;
            Icon = "#F2F2F5";
            SelectedIcon = "#FFFFFF";
            DiameterViewportRatio = 0.58;
            MinDiameter = 280.0;
            MaxDiameter = 720.0;
            InnerRadiusRatio = 0.34;
            SlotCount = 8;
            Deadzone = 0.5;
        }

        static string ValidHex(IDictionary<string, object> block, string key, string fallback)
        {
            object raw;
            if (block == null || !block.TryGetValue(key, out raw) || !(raw is string)) return fallback;
            string s = ((string)raw).Trim();
            if (s.Length != 7 || s[0] != '#') return fallback;
            for (int i = 1; i < 7; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return fallback;
            }
            return s.ToUpperInvariant();
        }

        static double ClampedNum(IDictionary<string, object> block, string key, double fallback, double lo, double hi)
        {
            object raw;
            if (block == null || !block.TryGetValue(key, out raw) || !MiniJson.IsNumber(raw)) return fallback;
            double v = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            if (v < lo) return lo;
            if (v > hi) return hi;
            return v;
        }

        public static RadialWheelTheme Load(string manifestDir, string stdCatalogPath)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(manifestDir))
            {
                candidates.Add(Path.Combine(manifestDir, "theme_tokens.json"));
                candidates.Add(Path.Combine(manifestDir, "core", "theme_tokens.json"));
            }
            if (!string.IsNullOrEmpty(stdCatalogPath))
            {
                string stdDir = Path.GetDirectoryName(stdCatalogPath);
                if (!string.IsNullOrEmpty(stdDir))
                    candidates.Add(Path.Combine(stdDir, "theme_tokens.json"));
            }
            IDictionary<string, object> block = null;
            foreach (var path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    var doc = MiniJson.Parse(File.ReadAllText(path, System.Text.Encoding.UTF8)) as IDictionary<string, object>;
                    object rwObj;
                    if (doc != null && doc.TryGetValue("radialWheel", out rwObj) && rwObj is IDictionary<string, object>)
                    {
                        block = (IDictionary<string, object>)rwObj;
                        break;
                    }
                }
                catch { }
            }
            var t = new RadialWheelTheme();
            if (block == null) return t;
            t.SectorBackground = ValidHex(block, "sectorBackground", t.SectorBackground);
            t.SectorAlpha = ClampedNum(block, "sectorAlpha", t.SectorAlpha, 0.0, 1.0);
            t.SelectedBackground = ValidHex(block, "selectedBackground", t.SelectedBackground);
            t.SelectedAlpha = ClampedNum(block, "selectedAlpha", t.SelectedAlpha, 0.0, 1.0);
            t.Border = ValidHex(block, "border", t.Border);
            t.SelectedBorder = ValidHex(block, "selectedBorder", t.SelectedBorder);
            t.SelectedBorderWidth = ClampedNum(block, "selectedBorderWidth", t.SelectedBorderWidth, 1.0, 8.0);
            t.Icon = ValidHex(block, "icon", t.Icon);
            t.SelectedIcon = ValidHex(block, "selectedIcon", t.SelectedIcon);
            t.DiameterViewportRatio = ClampedNum(block, "diameterViewportRatio", t.DiameterViewportRatio, 0.2, 0.95);
            t.MinDiameter = ClampedNum(block, "minDiameter", t.MinDiameter, 120.0, 1200.0);
            t.MaxDiameter = ClampedNum(block, "maxDiameter", t.MaxDiameter, t.MinDiameter, 2000.0);
            t.InnerRadiusRatio = ClampedNum(block, "innerRadiusRatio", t.InnerRadiusRatio, 0.1, 0.75);
            t.SlotCount = (int)Math.Round(ClampedNum(block, "slotCount", t.SlotCount, 2.0, 16.0));
            t.Deadzone = ClampedNum(block, "deadzone", t.Deadzone, 0.1, 0.95);
            return t;
        }
    }

    public sealed class ResolvedManifest
    {
        public string ManifestDir { get; set; }
        public string Platform { get; set; }
        public string Environment { get; set; }
        public IDictionary<string, object> Product { get; set; }
        public IDictionary<string, object> Capabilities { get; set; }
        public IDictionary<string, object> SettingsSchema { get; set; }
        public IDictionary<string, object> Adapter { get; set; }
        public IDictionary<string, object> HostingOptions { get; set; }
        public List<TabSpec> Tabs { get; set; }
        public Dictionary<string, ControlSpec> ControlsById { get; set; }
        public Dictionary<string, string> UiStrings { get; set; }
        public string ProductName { get; set; }
        public string ProductEyebrow { get; set; }
        public string ProductSubtitle { get; set; }
        public string ProductVersion { get; set; }
        public string ProductIconPath { get; set; }
        public Dictionary<string, string> Editions { get; set; }
        public HomeSpec Home { get; set; }
        public HostingSpec Hosting { get; set; }
        public List<ChoiceOption> ControllerPrompts { get; set; }
        public Dictionary<string, string> ProductTheme { get; set; }
        public string Locale { get; set; }
        public List<ChoiceOption> AvailableLocales { get; set; }
        public List<string> SupportedControllerTypes { get; set; }
        public string ControllerDefaultLayout { get; set; }
        public bool NintendoConfirmEast { get; set; }
        public RadialWheelTheme RadialWheelTheme { get; set; }
        public List<ChoiceOption> InstallerRuntimes { get; set; }

        public ResolvedManifest()
        {
            RadialWheelTheme = new RadialWheelTheme();
            InstallerRuntimes = new List<ChoiceOption>();
        }

        public bool CapabilityEnabled(string name)
        {
            if (name == "controller_xbox")
                return CapabilityEnabled("controller") && SupportedControllerTypes != null && SupportedControllerTypes.Contains("xbox");
            if (name == "controller_playstation")
                return CapabilityEnabled("controller") && SupportedControllerTypes != null && SupportedControllerTypes.Contains("playstation");
            if (name == "controller_nintendo")
                return CapabilityEnabled("controller") && SupportedControllerTypes != null && SupportedControllerTypes.Contains("nintendo");
            object raw;
            if (Capabilities == null || !Capabilities.TryGetValue(name, out raw)) return false;
            var d = raw as IDictionary<string, object>;
            object en;
            return d != null && d.TryGetValue("enabled", out en) && (en is bool) && (bool)en;
        }

        bool PreparationFlag(string fieldName, string actionId)
        {
            object instRaw = null, recompRaw = null;
            if (Capabilities != null)
            {
                Capabilities.TryGetValue("installer", out instRaw);
                Capabilities.TryGetValue("recomp", out recompRaw);
            }
            var inst = instRaw as IDictionary<string, object>;
            var recomp = recompRaw as IDictionary<string, object>;
            string aid = (actionId ?? "").Trim();
            object val;
            if (string.Equals(aid, "prepare_recomp", StringComparison.Ordinal))
            {
                if (recomp != null && recomp.TryGetValue(fieldName, out val) && val is bool) return (bool)val;
                return true;
            }
            if (string.Equals(aid, "prepare_install", StringComparison.Ordinal))
            {
                if (inst != null && inst.TryGetValue(fieldName, out val) && val is bool) return (bool)val;
                object instEn;
                bool instEnabled = inst != null && inst.TryGetValue("enabled", out instEn) && (instEn is bool) && (bool)instEn;
                if (!instEnabled && recomp != null && recomp.TryGetValue(fieldName, out val) && val is bool) return (bool)val;
                return true;
            }
            if (inst != null && inst.TryGetValue(fieldName, out val) && val is bool) return (bool)val;
            if (recomp != null && recomp.TryGetValue(fieldName, out val) && val is bool) return (bool)val;
            return true;
        }

        public bool PreparationSupportsCancel(string actionId = null)
        {
            return PreparationFlag("supportsCancel", actionId);
        }

        public bool PreparationSupportsHide(string actionId = null)
        {
            return PreparationFlag("supportsHide", actionId);
        }

        public TabSpec TabById(string tabId)
        {
            foreach (var tab in Tabs)
                if (string.Equals(tab.Id, tabId, StringComparison.Ordinal)) return tab;
            return null;
        }
    }

    public static class ManifestLoader
    {
        static readonly Regex RelativePathRegex = new Regex(
            @"^(?!/)(?![A-Za-z]:)(?!.*\\)(?!.*(?:^|/)\.\.(?:/|$))[A-Za-z0-9._/-]+$",
            RegexOptions.Compiled);

        static void RejectReparsePoint(string path, string fieldName, string relPath)
        {
            FileAttributes attrs;
            try
            {
                attrs = File.GetAttributes(path);
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new ManifestException(fieldName + ": path '" + relPath + "' traverses a symbolic link or reparse point");
            }
        }

        public static string ResolveSafePath(string baseDir, string relPath, string fieldName)
        {
            if (string.IsNullOrEmpty(relPath) || !RelativePathRegex.IsMatch(relPath))
                throw new ManifestException(fieldName + ": path '" + (relPath ?? "") + "' must be a safe relative path");
            string root = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            RejectReparsePoint(root, fieldName, relPath);
            string cur = root;
            foreach (var part in relPath.Split('/'))
            {
                if (string.IsNullOrEmpty(part) || part == ".") continue;
                cur = Path.Combine(cur, part);
                RejectReparsePoint(cur, fieldName, relPath);
            }
            string combined = Path.GetFullPath(Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = root + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(prefix, StringComparison.Ordinal))
                throw new ManifestException(fieldName + ": path '" + relPath + "' escapes " + root);
            return combined;
        }

        static IDictionary<string, object> LoadJsonObject(string path)
        {
            try
            {
                string text = File.ReadAllText(path, Encoding.UTF8);
                var obj = MiniJson.Parse(text) as IDictionary<string, object>;
                if (obj == null) throw new ManifestException(path + ": root must be an object");
                return obj;
            }
            catch (ManifestException) { throw; }
            catch (Exception ex)
            {
                throw new ManifestException(path + ": failed to load JSON (" + ex.Message + ")");
            }
        }

        static bool MatchesContext(IDictionary<string, object> item, string platform, string environment)
        {
            object rawP;
            if (item.TryGetValue("platforms", out rawP) && rawP is IList<object>)
            {
                bool found = false;
                foreach (var p in (IList<object>)rawP)
                    if (string.Equals(p as string, platform, StringComparison.Ordinal)) { found = true; break; }
                if (!found) return false;
            }
            object rawE;
            if (item.TryGetValue("environments", out rawE) && rawE is IList<object>)
            {
                bool found = false;
                foreach (var e in (IList<object>)rawE)
                    if (string.Equals(e as string, environment, StringComparison.Ordinal)) { found = true; break; }
                if (!found) return false;
            }
            return true;
        }

        static string GetString(IDictionary<string, object> d, string key, string fallback = "")
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v is string) return (string)v;
            return fallback;
        }

        static IDictionary<string, object> GetDict(IDictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as IDictionary<string, object>;
            return null;
        }

        static IList<object> GetList(IDictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v as IList<object>;
            return null;
        }

        static double? GetDouble(IDictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && MiniJson.IsNumber(v))
                return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture);
            return null;
        }

        static string StringEntry(
            string key,
            IDictionary<string, object> strings,
            IDictionary<string, object> stdStrings,
            bool allowStdFallback,
            out List<string> keywords)
        {
            keywords = new List<string>();
            object raw = null;
            if (strings == null || !strings.TryGetValue(key, out raw))
            {
                if (allowStdFallback && stdStrings != null) stdStrings.TryGetValue(key, out raw);
            }
            if (raw is string) return (string)raw;
            var obj = raw as IDictionary<string, object>;
            if (obj != null)
            {
                var kws = GetList(obj, "keywords");
                if (kws != null)
                {
                    foreach (var k in kws)
                        if (k is string && ((string)k).Length > 0) keywords.Add((string)k);
                }
                return GetString(obj, "text", key);
            }
            return key ?? "";
        }

        static readonly Dictionary<string, string> LocaleAutonyms = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "en", "English" },
            { "en-US", "English (US)" },
            { "en-GB", "English (UK)" },
            { "de", "Deutsch" },
            { "de-AT", "Deutsch (Österreich)" },
            { "de-DE", "Deutsch (Deutschland)" },
            { "es", "Español" },
            { "fr", "Français" },
            { "ja", "日本語" },
            { "cs", "Čeština" },
            { "it", "Italiano" },
            { "pt", "Português" },
            { "pt-BR", "Português (Brasil)" },
            { "zh", "中文" },
            { "ko", "한국어" },
            { "ru", "Русский" },
            { "pl", "Polski" },
        };

        public static string DetectOSLocale()
        {
            try
            {
                string name = System.Globalization.CultureInfo.CurrentUICulture != null ? System.Globalization.CultureInfo.CurrentUICulture.Name : "";
                return string.IsNullOrWhiteSpace(name) ? null : name.Replace('_', '-');
            }
            catch { return null; }
        }

        public static List<string> BuildLocaleCandidates(string requested, string osLocale, string defaultLocale)
        {
            string reqTrim = (requested ?? "").Trim();
            string eff = (!string.IsNullOrEmpty(reqTrim) && !string.Equals(reqTrim, "auto", StringComparison.OrdinalIgnoreCase))
                ? reqTrim
                : (string.IsNullOrEmpty(osLocale) ? defaultLocale : osLocale);
            eff = (eff ?? "en").Replace('_', '-');
            var parts = new List<string>();
            foreach (string p in eff.Split('-'))
                if (!string.IsNullOrEmpty(p)) parts.Add(p);
            var outList = new List<string>();
            for (int i = parts.Count; i >= 1; i--)
            {
                string cand = string.Join("-", parts.GetRange(0, i).ToArray());
                if (!outList.Contains(cand)) outList.Add(cand);
            }
            if (!string.IsNullOrEmpty(defaultLocale) && !outList.Contains(defaultLocale))
                outList.Add(defaultLocale);
            return outList;
        }

        static void MergeStringCatalog(IDictionary<string, object> target, IDictionary<string, object> overlay, IDictionary<string, object> baseCat)
        {
            if (overlay == null) return;
            foreach (var kv in overlay)
            {
                var baseKws = new List<string>();
                object baseRaw;
                if (baseCat != null && baseCat.TryGetValue(kv.Key, out baseRaw))
                {
                    var baseDict = baseRaw as IDictionary<string, object>;
                    var rawKws = baseDict != null ? GetList(baseDict, "keywords") : null;
                    if (rawKws != null)
                        foreach (var item in rawKws)
                            if (item is string && ((string)item).Length > 0) baseKws.Add((string)item);
                }
                if (kv.Value is string && ((string)kv.Value).Length > 0)
                {
                    if (baseKws.Count > 0)
                    {
                        var kwsObj = new List<object>();
                        foreach (var bkw in baseKws) kwsObj.Add(bkw);
                        target[kv.Key] = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "text", (string)kv.Value },
                            { "keywords", kwsObj },
                        };
                    }
                    else
                    {
                        target[kv.Key] = (string)kv.Value;
                    }
                }
                else if (kv.Value is IDictionary<string, object>)
                {
                    var d = new Dictionary<string, object>((IDictionary<string, object>)kv.Value, StringComparer.Ordinal);
                    string txt = GetString(d, "text", null);
                    if (!string.IsNullOrEmpty(txt))
                    {
                        var kwsObj = new List<object>();
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        var rawKws = GetList(d, "keywords");
                        if (rawKws != null)
                            foreach (var item in rawKws)
                                if (item is string && ((string)item).Length > 0 && seen.Add((string)item)) kwsObj.Add((string)item);
                        foreach (var bkw in baseKws)
                            if (seen.Add(bkw)) kwsObj.Add(bkw);
                        if (kwsObj.Count > 0) d["keywords"] = kwsObj;
                        target[kv.Key] = d;
                    }
                }
            }
        }

        public static ResolvedManifest Load(string manifestDir, string platform, string environment, string stdCatalogPath, string locale = null)
        {
            string root = Path.GetFullPath(manifestDir);
            var launcher = LoadJsonObject(Path.Combine(root, "launcher.json"));
            string stringsRel = GetString(launcher, "stringsFile", "strings.json");
            var stringsDoc = LoadJsonObject(ResolveSafePath(root, stringsRel, "stringsFile"));
            var baseStrings = GetDict(stringsDoc, "strings") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var strings = new Dictionary<string, object>(baseStrings, StringComparer.Ordinal);

            string defaultLocale = GetString(launcher, "defaultLocale", null) ?? GetString(stringsDoc, "locale", "en");
            var stringsLocales = new Dictionary<string, string>(StringComparer.Ordinal);
            var rawLoc = GetDict(launcher, "stringsLocales");
            if (rawLoc != null)
                foreach (var kv in rawLoc)
                    if (kv.Value is string && ((string)kv.Value).Length > 0) stringsLocales[kv.Key] = (string)kv.Value;

            var stdDoc = LoadJsonObject(stdCatalogPath);
            var stdControls = GetDict(stdDoc, "controls") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var baseStdStrings = GetDict(stdDoc, "defaultStrings") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var stdStrings = new Dictionary<string, object>(baseStdStrings, StringComparer.Ordinal);
            var stdUiStrings = GetDict(stdDoc, "uiStrings") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var stdDynamicChoices = GetDict(stdDoc, "dynamicChoices") ?? new Dictionary<string, object>(StringComparer.Ordinal);

            string osLoc = DetectOSLocale();
            var candidates = BuildLocaleCandidates(locale, osLoc, defaultLocale);
            string coreLocalesDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(stdCatalogPath)), "locales");

            var uiStrings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in stdUiStrings)
                if (kv.Value is string) uiStrings[kv.Key] = (string)kv.Value;

            string resolvedLocale = defaultLocale;
            for (int i = candidates.Count - 1; i >= 0; i--)
            {
                string cand = candidates[i];
                if (string.Equals(cand, defaultLocale, StringComparison.OrdinalIgnoreCase)) continue;
                string coreLocPath = Path.Combine(coreLocalesDir, cand + ".json");
                if (File.Exists(coreLocPath))
                {
                    var coreLocDoc = LoadJsonObject(coreLocPath);
                    var coreLocStrings = GetDict(coreLocDoc, "strings");
                    MergeStringCatalog(stdStrings, coreLocStrings, baseStdStrings);
                    if (coreLocStrings != null)
                    {
                        foreach (var kv in coreLocStrings)
                        {
                            if (!kv.Key.StartsWith("ui.", StringComparison.Ordinal)) continue;
                            List<string> uiKws;
                            string txt = StringEntry(kv.Key, coreLocStrings, new Dictionary<string, object>(StringComparer.Ordinal), false, out uiKws);
                            if (!string.IsNullOrEmpty(txt)) uiStrings[kv.Key] = txt;
                        }
                    }
                    resolvedLocale = cand;
                }
                string locRel = null;
                foreach (var kv in stringsLocales)
                {
                    if (string.Equals(kv.Key, cand, StringComparison.OrdinalIgnoreCase)) { locRel = kv.Value; break; }
                }
                if (!string.IsNullOrEmpty(locRel))
                {
                    var locDoc = LoadJsonObject(ResolveSafePath(root, locRel, "stringsLocales." + cand));
                    MergeStringCatalog(strings, GetDict(locDoc, "strings"), baseStrings);
                    resolvedLocale = cand;
                }
            }

            foreach (var kv in strings)
            {
                if (kv.Key.StartsWith("ui.", StringComparison.Ordinal))
                {
                    List<string> uiKws;
                    string txt = StringEntry(kv.Key, strings, new Dictionary<string, object>(StringComparer.Ordinal), false, out uiKws);
                    if (!string.IsNullOrEmpty(txt)) uiStrings[kv.Key] = txt;
                }
            }

            var availTags = new List<string> { defaultLocale };
            var sortedLocKeys = new List<string>(stringsLocales.Keys);
            sortedLocKeys.Sort(StringComparer.Ordinal);
            foreach (string lk in sortedLocKeys)
                if (!availTags.Contains(lk)) availTags.Add(lk);
            if (stringsLocales.Count == 0 && Directory.Exists(coreLocalesDir))
            {
                var files = Directory.GetFiles(coreLocalesDir, "*.json");
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string f in files)
                {
                    string stem = Path.GetFileNameWithoutExtension(f);
                    if (!availTags.Contains(stem)) availTags.Add(stem);
                }
            }
            var availableLocales = new List<ChoiceOption>();
            foreach (string tag in availTags)
            {
                string label;
                if (!LocaleAutonyms.TryGetValue(tag, out label)) label = tag;
                availableLocales.Add(new ChoiceOption { Value = tag, Label = label });
            }

            List<string> unused;
            var product = GetDict(launcher, "product") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            string icon = GetString(product, "icon", null);
            string productIconPath = !string.IsNullOrEmpty(icon) ? ResolveSafePath(root, icon, "product.icon") : null;
            string nameKey = GetString(product, "nameKey", null);
            string eyeKey = GetString(product, "eyebrowKey", null);
            string subProdKey = GetString(product, "subtitleKey", null);
            string productName = !string.IsNullOrEmpty(nameKey) ? StringEntry(nameKey, strings, stdStrings, false, out unused) : "";
            string productEyebrow = !string.IsNullOrEmpty(eyeKey) ? StringEntry(eyeKey, strings, stdStrings, false, out unused) : "";
            string productSubtitle = !string.IsNullOrEmpty(subProdKey) ? StringEntry(subProdKey, strings, stdStrings, false, out unused) : "";
            string productVersion = GetString(product, "version", "");

            var capabilities = GetDict(launcher, "capabilities") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var editions = new Dictionary<string, string>(StringComparer.Ordinal);
            var instCap = GetDict(capabilities, "installer");
            var rawEds = instCap != null ? GetList(instCap, "editions") : null;
            if (rawEds != null)
            {
                foreach (var edObj in rawEds)
                {
                    var rawEd = edObj as IDictionary<string, object>;
                    string edId = GetString(rawEd, "id", null);
                    string edKey = GetString(rawEd, "labelKey", null);
                    if (!string.IsNullOrEmpty(edId) && !string.IsNullOrEmpty(edKey))
                        editions[edId] = StringEntry(edKey, strings, stdStrings, false, out unused);
                }
            }

            var settingsSchema = GetDict(launcher, "settingsSchema");
            if (settingsSchema == null)
            {
                settingsSchema = new Dictionary<string, object>(StringComparer.Ordinal);
                settingsSchema["version"] = 1L;
                settingsSchema["storeFile"] = "settings.json";
            }
            var adapter = GetDict(launcher, "adapter");

            var rawHome = GetDict(launcher, "home") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var rawLaunch = GetDict(rawHome, "launchButton") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            string launchTitleKey = GetString(rawLaunch, "titleKey", null);
            string launchSubKey = GetString(rawLaunch, "subtitleKey", null);
            var homeRows = new List<HomeRowSpec>();
            var rawHomeRows = GetList(rawHome, "rows");
            if (rawHomeRows != null)
            {
                foreach (var rObj in rawHomeRows)
                {
                    var rawRow = rObj as IDictionary<string, object>;
                    if (rawRow == null || !MatchesContext(rawRow, platform, environment)) continue;
                    string rtk = GetString(rawRow, "titleKey", "");
                    string rsk = GetString(rawRow, "subtitleKey", null);
                    string rbk = GetString(rawRow, "badgeKey", null);
                    var act = GetDict(rawRow, "action") ?? new Dictionary<string, object>(StringComparer.Ordinal);
                    homeRows.Add(new HomeRowSpec
                    {
                        Id = GetString(rawRow, "id", ""),
                        Title = StringEntry(rtk, strings, stdStrings, false, out unused),
                        Subtitle = !string.IsNullOrEmpty(rsk) ? StringEntry(rsk, strings, stdStrings, false, out unused) : "",
                        Badge = !string.IsNullOrEmpty(rbk) ? StringEntry(rbk, strings, stdStrings, false, out unused) : "",
                        Icon = GetString(rawRow, "icon", ""),
                        DynamicBadge = GetString(rawRow, "dynamicBadge", null),
                        ActionKind = GetString(act, "kind", ""),
                        ActionTarget = GetString(act, "target", ""),
                        VisibleWhen = GetDict(rawRow, "visibleWhen"),
                        EnabledWhen = GetDict(rawRow, "enabledWhen"),
                    });
                }
            }
            var homeSpec = new HomeSpec
            {
                LaunchTitle = !string.IsNullOrEmpty(launchTitleKey) ? StringEntry(launchTitleKey, strings, stdStrings, false, out unused) : "",
                LaunchSubtitle = !string.IsNullOrEmpty(launchSubKey) ? StringEntry(launchSubKey, strings, stdStrings, false, out unused) : "",
                Rows = homeRows,
            };

            IDictionary<string, object> hostingOptions = null;
            HostingSpec hostingSpec = null;
            string hostingRel = GetString(launcher, "hostingOptionsFile", null);
            if (!string.IsNullOrEmpty(hostingRel))
            {
                hostingOptions = LoadJsonObject(ResolveSafePath(root, hostingRel, "hostingOptionsFile"));
                var rawSf = GetDict(hostingOptions, "sessionFields") ?? new Dictionary<string, object>(StringComparer.Ordinal);
                object rawPortObj;
                int defPort = 27777;
                if (rawSf.TryGetValue("defaultPort", out rawPortObj) && MiniJson.IsNumber(rawPortObj) && !(rawPortObj is bool))
                {
                    int p = Convert.ToInt32(rawPortObj, System.Globalization.CultureInfo.InvariantCulture);
                    if (p >= 1 && p <= 65535) defPort = p;
                }
                Func<string, bool> sfBool = key =>
                {
                    object fv;
                    if (rawSf.TryGetValue(key, out fv) && fv is bool) return (bool)fv;
                    return true;
                };
                object lanAddrObj;
                bool showLanAddress = rawSf.TryGetValue("showLanAddress", out lanAddrObj) && lanAddrObj is bool && (bool)lanAddrObj;
                var sf = new HostingSessionFields
                {
                    ShowRoomName = sfBool("showRoomName"),
                    ShowVisibility = sfBool("showVisibility"),
                    ShowRoomCode = sfBool("showRoomCode"),
                    ShowPassword = sfBool("showPassword"),
                    ShowPort = sfBool("showPort"),
                    ShowSaveSlot = sfBool("showSaveSlot"),
                    ShowLanAddress = showLanAddress,
                    DefaultPort = defPort,
                };
                var hGroups = new List<HostingGroupSpec>();
                var rawHG = GetList(hostingOptions, "groups");
                if (rawHG != null)
                {
                    foreach (var gObj in rawHG)
                    {
                        var g = gObj as IDictionary<string, object>;
                        if (g == null) continue;
                        string tk = GetString(g, "titleKey", "");
                        object umtObj;
                        bool umt = g.TryGetValue("useModeTitle", out umtObj) && umtObj is bool && (bool)umtObj;
                        hGroups.Add(new HostingGroupSpec
                        {
                            Id = GetString(g, "id", ""),
                            TitleKey = tk,
                            Title = StringEntry(tk, strings, stdStrings, false, out unused),
                            UseModeTitle = umt,
                        });
                    }
                }
                var hModes = new List<HostingModeSpec>();
                var rawHM = GetList(hostingOptions, "modes");
                if (rawHM != null)
                {
                    foreach (var mObj in rawHM)
                    {
                        var m = mObj as IDictionary<string, object>;
                        if (m == null) continue;
                        string hk = GetString(m, "helpKey", null);
                        object pw;
                        bool picksWorld = m.TryGetValue("picksWorld", out pw) && pw is bool && (bool)pw;
                        var wvw = GetDict(m, "worldVisibleWhen");
                        object wvwEq = null;
                        if (wvw != null) wvw.TryGetValue("equals", out wvwEq);
                        hModes.Add(new HostingModeSpec
                        {
                            Id = GetString(m, "id", ""),
                            Name = StringEntry(GetString(m, "nameKey", ""), strings, stdStrings, false, out unused),
                            Help = !string.IsNullOrEmpty(hk) ? StringEntry(hk, strings, stdStrings, false, out unused) : "",
                            PicksWorld = picksWorld,
                            WorldVisibleWhenRule = wvw != null ? GetString(wvw, "rule", "") : "",
                            WorldVisibleWhenEquals = MiniJson.DeepClone(wvwEq),
                        });
                    }
                }
                var hWorlds = new List<HostingWorldSpec>();
                var rawHW = GetList(hostingOptions, "worlds");
                if (rawHW != null)
                {
                    foreach (var wObj in rawHW)
                    {
                        var w = wObj as IDictionary<string, object>;
                        if (w == null) continue;
                        hWorlds.Add(new HostingWorldSpec
                        {
                            Id = GetString(w, "id", ""),
                            Name = StringEntry(GetString(w, "nameKey", ""), strings, stdStrings, false, out unused),
                            GroupKey = GetString(w, "groupKey", ""),
                        });
                    }
                }
                var hRules = new List<HostingRuleSpec>();
                var rawHR = GetList(hostingOptions, "rules");
                if (rawHR != null)
                {
                    foreach (var rObj in rawHR)
                    {
                        var r = rObj as IDictionary<string, object>;
                        if (r == null || !MatchesContext(r, platform, environment)) continue;
                        string hk = GetString(r, "helpKey", null);
                        var rChoices = new List<ChoiceOption>();
                        var rcList = GetList(r, "choices");
                        if (rcList != null)
                        {
                            foreach (var optObj in rcList)
                            {
                                var opt = optObj as IDictionary<string, object>;
                                if (opt == null || !MatchesContext(opt, platform, environment)) continue;
                                object ov;
                                opt.TryGetValue("value", out ov);
                                rChoices.Add(new ChoiceOption
                                {
                                    Value = MiniJson.DeepClone(ov),
                                    Label = StringEntry(GetString(opt, "labelKey", ""), strings, stdStrings, false, out unused),
                                });
                            }
                        }
                        var rModes = new List<string>();
                        var rmList = GetList(r, "modes");
                        if (rmList != null)
                            foreach (var mid in rmList)
                                if (mid is string) rModes.Add((string)mid);
                        var mDefs = new Dictionary<string, object>(StringComparer.Ordinal);
                        var rawMd = GetDict(r, "modeDefaults");
                        if (rawMd != null)
                            foreach (var kv in rawMd)
                                mDefs[kv.Key] = MiniJson.DeepClone(kv.Value);
                        object wholeObj, defObj;
                        bool whole = r.TryGetValue("whole", out wholeObj) && wholeObj is bool && (bool)wholeObj;
                        r.TryGetValue("default", out defObj);
                        hRules.Add(new HostingRuleSpec
                        {
                            Key = GetString(r, "key", ""),
                            Label = StringEntry(GetString(r, "labelKey", ""), strings, stdStrings, false, out unused),
                            Help = !string.IsNullOrEmpty(hk) ? StringEntry(hk, strings, stdStrings, false, out unused) : "",
                            GroupKey = GetString(r, "groupKey", ""),
                            Type = GetString(r, "type", ""),
                            DefaultValue = MiniJson.DeepClone(defObj),
                            MinValue = GetDouble(r, "min"),
                            MaxValue = GetDouble(r, "max"),
                            Step = GetDouble(r, "step"),
                            Whole = whole,
                            Choices = rChoices,
                            Modes = rModes,
                            ModeDefaults = mDefs,
                        });
                    }
                }
                hostingSpec = new HostingSpec
                {
                    Groups = hGroups,
                    Modes = hModes,
                    Worlds = hWorlds,
                    Rules = hRules,
                    SessionFields = sf,
                };
            }

            var tabs = new List<TabSpec>();
            var controlsById = new Dictionary<string, ControlSpec>(StringComparer.Ordinal);
            var rawTabs = GetList(launcher, "tabs") ?? new List<object>();

            foreach (var tabObj in rawTabs)
            {
                var rawTab = tabObj as IDictionary<string, object>;
                if (rawTab == null || !MatchesContext(rawTab, platform, environment)) continue;
                string tabTitle = StringEntry(GetString(rawTab, "titleKey"), strings, stdStrings, false, out unused);
                object restoreRaw;
                bool restoreDefaults = !rawTab.TryGetValue("restoreDefaults", out restoreRaw) || !(restoreRaw is bool) || (bool)restoreRaw;

                var sections = new List<SectionSpec>();
                var rawSecs = GetList(rawTab, "sections");
                if (rawSecs != null)
                {
                    foreach (var secObj in rawSecs)
                    {
                        var rawSec = secObj as IDictionary<string, object>;
                        if (rawSec == null || !MatchesContext(rawSec, platform, environment)) continue;
                        string secTitle = StringEntry(GetString(rawSec, "titleKey"), strings, stdStrings, false, out unused);
                        string secSubKey = GetString(rawSec, "subtitleKey", null);
                        string secSub = string.IsNullOrEmpty(secSubKey) ? "" : StringEntry(secSubKey, strings, stdStrings, false, out unused);

                        var controls = new List<ControlSpec>();
                        var rawCtrls = GetList(rawSec, "controls") ?? new List<object>();
                        foreach (var ctrlObj in rawCtrls)
                        {
                            var rawCtrl = ctrlObj as IDictionary<string, object>;
                            if (rawCtrl == null) continue;
                            string useId = GetString(rawCtrl, "use", null);
                            bool allowStd = !string.IsNullOrEmpty(useId);
                            var merged = new Dictionary<string, object>(StringComparer.Ordinal);
                            if (allowStd)
                            {
                                object presetObj;
                                if (!stdControls.TryGetValue(useId, out presetObj) || !(presetObj is IDictionary<string, object>))
                                    throw new ManifestException("Unknown std.* control: " + useId);
                                var preset = (IDictionary<string, object>)presetObj;
                                foreach (var kv in preset) merged[kv.Key] = kv.Value;
                                foreach (var kv in rawCtrl) merged[kv.Key] = kv.Value;
                                merged["type"] = preset["type"];
                            }
                            else
                            {
                                foreach (var kv in rawCtrl) merged[kv.Key] = kv.Value;
                            }
                            if (!MatchesContext(merged, platform, environment)) continue;

                            List<string> titleKws;
                            string title = StringEntry(GetString(merged, "titleKey"), strings, stdStrings, allowStd, out titleKws);
                            string subKey = GetString(merged, "subtitleKey", null);
                            List<string> subKws = new List<string>();
                            string subtitle = string.IsNullOrEmpty(subKey) ? "" : StringEntry(subKey, strings, stdStrings, allowStd, out subKws);
                            string unitKey = GetString(merged, "unitKey", null);
                            string unit = string.IsNullOrEmpty(unitKey) ? "" : StringEntry(unitKey, strings, stdStrings, allowStd, out unused);
                            string phKey = GetString(merged, "placeholderKey", null);
                            string placeholder = string.IsNullOrEmpty(phKey) ? "" : StringEntry(phKey, strings, stdStrings, allowStd, out unused);
                            string btnKey = GetString(merged, "buttonLabelKey", null);
                            string buttonLabel = string.IsNullOrEmpty(btnKey) ? "" : StringEntry(btnKey, strings, stdStrings, allowStd, out unused);
                            string ctrlType = GetString(merged, "type");
                            string pickerMode = GetString(merged, "pickerMode", ctrlType == "path_picker" ? "directory" : "");

                            var allKws = new List<string>();
                            allKws.AddRange(titleKws);
                            allKws.AddRange(subKws);
                            var ownKws = GetList(merged, "keywords");
                            if (ownKws != null)
                            {
                                foreach (var k in ownKws)
                                    if (k is string && ((string)k).Length > 0) allKws.Add((string)k);
                            }

                            var choices = new List<ChoiceOption>();
                            string dynSrc = GetString(merged, "dynamicSource", null);
                            var rawChoices = GetList(merged, "choices");
                            bool allowChoiceStd = allowStd;
                            if ((rawChoices == null || rawChoices.Count == 0) && !string.IsNullOrEmpty(dynSrc))
                            {
                                var dynList = GetList(stdDynamicChoices, dynSrc);
                                if (dynList != null)
                                {
                                    rawChoices = dynList;
                                    allowChoiceStd = true;
                                }
                            }
                            if (rawChoices != null)
                            {
                                foreach (var optObj in rawChoices)
                                {
                                    var opt = optObj as IDictionary<string, object>;
                                    if (opt == null || !MatchesContext(opt, platform, environment)) continue;
                                    List<string> optKws;
                                    string label = StringEntry(GetString(opt, "labelKey"), strings, stdStrings, allowChoiceStd, out optKws);
                                    object optVal;
                                    opt.TryGetValue("value", out optVal);
                                    choices.Add(new ChoiceOption { Value = optVal, Label = label });
                                    allKws.AddRange(optKws);
                                }
                            }

                            var rebindActions = new List<RebindActionSpec>();
                            var rawActions = GetList(merged, "actions");
                            if (rawActions != null)
                            {
                                foreach (var actObj in rawActions)
                                {
                                    var rawAct = actObj as IDictionary<string, object>;
                                    string aid = GetString(rawAct, "id", null);
                                    if (string.IsNullOrEmpty(aid)) continue;
                                    List<string> actKws;
                                    string actLabel = StringEntry(GetString(rawAct, "labelKey", ""), strings, stdStrings, allowStd, out actKws);
                                    allKws.AddRange(actKws);
                                    var devs = new List<string>();
                                    var rawDevs = GetList(rawAct, "allowedDevices");
                                    if (rawDevs != null)
                                    {
                                        foreach (var d in rawDevs)
                                            if (d is string && ((string)d).Length > 0) devs.Add((string)d);
                                    }
                                    if (devs.Count == 0) { devs.Add("keyboard"); devs.Add("mouse"); devs.Add("wheel"); }
                                    var defMap = new Dictionary<string, string>(StringComparer.Ordinal);
                                    var rawDefB = GetDict(rawAct, "defaultBindings");
                                    if (rawDefB != null)
                                    {
                                        foreach (var kv in rawDefB)
                                            if (kv.Value is string && ((string)kv.Value).Length > 0)
                                                defMap[kv.Key == "gamepad" ? "gamepad" : "keyboard"] = (string)kv.Value;
                                    }
                                    object aeObj;
                                    bool allowEmpty = !(rawAct.TryGetValue("allowEmpty", out aeObj) && aeObj is bool && !(bool)aeObj);
                                    rebindActions.Add(new RebindActionSpec
                                    {
                                        Id = aid,
                                        Label = actLabel,
                                        Group = GetString(rawAct, "group", "default"),
                                        AllowedDevices = devs,
                                        DefaultBindings = defMap,
                                        AllowEmpty = allowEmpty,
                                    });
                                }
                            }
                            var rebindPresets = new List<RebindPresetSpec>();
                            var rawPresets = GetList(merged, "presets");
                            if (rawPresets != null)
                            {
                                foreach (var preObj in rawPresets)
                                {
                                    var rawPre = preObj as IDictionary<string, object>;
                                    string pid = GetString(rawPre, "id", null);
                                    if (string.IsNullOrEmpty(pid)) continue;
                                    List<string> preUnused;
                                    string preLabel = StringEntry(GetString(rawPre, "labelKey", ""), strings, stdStrings, allowStd, out preUnused);
                                    var preBindings = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                                    var rawPb = GetDict(rawPre, "bindings");
                                    if (rawPb != null)
                                    {
                                        foreach (var kv in rawPb)
                                        {
                                            if (kv.Value is string && ((string)kv.Value).Length > 0)
                                            {
                                                string sv = (string)kv.Value;
                                                preBindings[kv.Key] = new Dictionary<string, string>(StringComparer.Ordinal)
                                                {
                                                    { sv.StartsWith("Gamepad", StringComparison.Ordinal) ? "gamepad" : "keyboard", sv }
                                                };
                                            }
                                            else if (kv.Value is IDictionary<string, object>)
                                            {
                                                var slots = new Dictionary<string, string>(StringComparer.Ordinal);
                                                foreach (var skv in (IDictionary<string, object>)kv.Value)
                                                    if (skv.Value is string && ((string)skv.Value).Length > 0)
                                                        slots[skv.Key == "gamepad" ? "gamepad" : "keyboard"] = (string)skv.Value;
                                                if (slots.Count > 0) preBindings[kv.Key] = slots;
                                            }
                                        }
                                    }
                                    rebindPresets.Add(new RebindPresetSpec { Id = pid, Label = preLabel, Bindings = preBindings });
                                }
                            }

                            var callouts = new Dictionary<string, string>(StringComparer.Ordinal);
                            var rawCallouts = GetDict(merged, "callouts");
                            if (rawCallouts != null)
                            {
                                foreach (var kv in rawCallouts)
                                {
                                    List<string> ckws;
                                    string cval = StringEntry(kv.Value as string, strings, stdStrings, allowStd, out ckws);
                                    allKws.AddRange(ckws);
                                    callouts[kv.Key] = cval;
                                }
                            }

                            var slotControls = new Dictionary<string, string>(StringComparer.Ordinal);
                            var rawSlotControls = GetDict(merged, "slotControls");
                            if (rawSlotControls != null)
                            {
                                foreach (var kv in rawSlotControls)
                                {
                                    string refId = kv.Value as string;
                                    if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(refId))
                                        slotControls[kv.Key] = refId;
                                }
                            }

                            var extraHints = new List<DiagramHintSpec>();
                            var rawExtraHints = GetList(merged, "extraHints");
                            if (rawExtraHints != null)
                            {
                                foreach (var item in rawExtraHints)
                                {
                                    var rawHint = item as IDictionary<string, object>;
                                    if (rawHint == null) continue;
                                    string tmplKey = GetString(rawHint, "templateKey", "");
                                    List<string> hkws;
                                    string tmplTxt = StringEntry(tmplKey, strings, stdStrings, allowStd, out hkws);
                                    var hVars = new Dictionary<string, string>(StringComparer.Ordinal);
                                    var rawVars = GetDict(rawHint, "vars");
                                    if (rawVars != null)
                                    {
                                        foreach (var vkv in rawVars)
                                        {
                                            string vref = vkv.Value as string;
                                            if (!string.IsNullOrEmpty(vkv.Key) && !string.IsNullOrEmpty(vref))
                                                hVars[vkv.Key] = vref;
                                        }
                                    }
                                    extraHints.Add(new DiagramHintSpec
                                    {
                                        Template = tmplTxt,
                                        Layouts = ParseControllerTypeList(GetList(rawHint, "layouts")),
                                        VisibleWhen = GetDict(rawHint, "visibleWhen"),
                                        Vars = hVars,
                                    });
                                }
                            }

                            IDictionary<string, object> resolvedBind = null;
                            var bbp = GetDict(merged, "bindByPlatform");
                            if (bbp != null)
                                resolvedBind = GetDict(bbp, platform);
                            if (resolvedBind == null)
                                resolvedBind = GetDict(merged, "bind");

                            SubtitlePreviewSpec subPreview = null;
                            var rawSp = GetDict(merged, "subtitlePreview");
                            if (rawSp != null)
                            {
                                List<string> spUnused;
                                string speakerTxt = StringEntry(GetString(rawSp, "speakerKey", ""), strings, stdStrings, false, out spUnused);
                                string sampleTxt = StringEntry(GetString(rawSp, "sampleKey", ""), strings, stdStrings, false, out spUnused);
                                subPreview = new SubtitlePreviewSpec
                                {
                                    Speaker = speakerTxt,
                                    Sample = sampleTxt,
                                    EnabledControlId = GetString(rawSp, "enabledControlId", ""),
                                    ColorControlId = GetString(rawSp, "colorControlId", ""),
                                    ColorPresetControlId = GetString(rawSp, "colorPresetControlId", ""),
                                    SizeControlId = GetString(rawSp, "sizeControlId", ""),
                                    BackgroundControlId = GetString(rawSp, "backgroundControlId", ""),
                                };
                            }

                            string linkKey = GetString(merged, "linkKey", null);
                            if (string.IsNullOrEmpty(linkKey)) linkKey = null;

                            object defVal = null;
                            bool hasDefault = merged.TryGetValue("default", out defVal);
                            var spec = new ControlSpec
                            {
                                Id = GetString(merged, "id"),
                                Type = ctrlType,
                                Title = title,
                                Subtitle = subtitle,
                                Keywords = allKws,
                                DefaultValue = hasDefault ? MiniJson.DeepClone(defVal) : null,
                                HasDefault = hasDefault,
                                MinValue = GetDouble(merged, "min"),
                                MaxValue = GetDouble(merged, "max"),
                                Step = GetDouble(merged, "step"),
                                Choices = choices,
                                DynamicSource = dynSrc,
                                Bind = resolvedBind,
                                VisibleWhen = GetDict(merged, "visibleWhen"),
                                EnabledWhen = GetDict(merged, "enabledWhen"),
                                BuiltinAction = GetString(merged, "builtinAction", null),
                                ActionId = GetString(merged, "actionId", null),
                                Unit = unit,
                                Placeholder = placeholder,
                                ButtonLabel = buttonLabel,
                                PickerMode = pickerMode,
                                Actions = rebindActions,
                                Presets = rebindPresets,
                                BindingControlId = GetString(merged, "bindingControlId", null),
                                RebindControlId = GetString(merged, "rebindControlId", null),
                                SupportedTypes = ParseControllerTypeList(GetList(merged, "supportedTypes")),
                                Callouts = callouts,
                                SlotControls = slotControls,
                                ExtraHints = extraHints,
                                LinkKey = linkKey,
                                SubtitlePreview = subPreview,
                                DetailsPane = merged.ContainsKey("detailsPane") && merged["detailsPane"] is bool && (bool)merged["detailsPane"],
                                ShowConflicts = merged.ContainsKey("showConflicts") && merged["showConflicts"] is bool && (bool)merged["showConflicts"],
                                AllowZipDrop = merged.ContainsKey("allowZipDrop") && merged["allowZipDrop"] is bool && (bool)merged["allowZipDrop"],
                            };
                            controls.Add(spec);
                            controlsById[spec.Id] = spec;
                        }

                        object colRaw, defColRaw;
                        bool isCollapsible = rawSec.TryGetValue("collapsible", out colRaw) && colRaw is bool && (bool)colRaw;
                        bool isDefaultCollapsed = isCollapsible && rawSec.TryGetValue("defaultCollapsed", out defColRaw) && defColRaw is bool && (bool)defColRaw;
                        sections.Add(new SectionSpec
                        {
                            Id = GetString(rawSec, "id"),
                            Title = secTitle,
                            Subtitle = secSub,
                            VisibleWhen = GetDict(rawSec, "visibleWhen"),
                            Controls = controls,
                            Collapsible = isCollapsible,
                            DefaultCollapsed = isDefaultCollapsed,
                        });
                    }
                }

                tabs.Add(new TabSpec
                {
                    Id = GetString(rawTab, "id"),
                    Title = tabTitle,
                    Kind = GetString(rawTab, "kind"),
                    Icon = GetString(rawTab, "icon", ""),
                    RestoreDefaults = restoreDefaults,
                    VisibleWhen = GetDict(rawTab, "visibleWhen"),
                    Sections = sections,
                });
            }

            var controllerPrompts = new List<ChoiceOption>();
            var rawPrompts = GetList(capabilities, "controllerPrompts");
            if (rawPrompts != null)
            {
                foreach (var optObj in rawPrompts)
                {
                    var opt = optObj as IDictionary<string, object>;
                    if (opt == null || !MatchesContext(opt, platform, environment)) continue;
                    string lk = GetString(opt, "labelKey", null);
                    string lbl;
                    if (!string.IsNullOrEmpty(lk))
                    {
                        List<string> pKws;
                        lbl = StringEntry(lk, strings, stdStrings, false, out pKws);
                    }
                    else
                    {
                        lbl = GetString(opt, "label", "");
                    }
                    object optVal;
                    opt.TryGetValue("value", out optVal);
                    controllerPrompts.Add(new ChoiceOption { Value = optVal, Label = string.IsNullOrEmpty(lbl) ? (optVal == null ? "" : optVal.ToString()) : lbl });
                }
            }

            var controllerCap = GetDict(capabilities, "controller");
            var supportedControllerTypes = controllerCap != null ? ParseControllerTypeList(GetList(controllerCap, "supportedTypes")) : new List<string>();
            if (supportedControllerTypes.Count == 0)
            {
                foreach (var opt in controllerPrompts)
                {
                    string s = Convert.ToString(opt.Value, CultureInfo.InvariantCulture) ?? "";
                    s = s.Trim().ToLowerInvariant();
                    if ((s == "xbox" || s == "playstation" || s == "nintendo") && !supportedControllerTypes.Contains(s))
                        supportedControllerTypes.Add(s);
                }
            }
            if (supportedControllerTypes.Count == 0)
            {
                supportedControllerTypes.Add("xbox");
                supportedControllerTypes.Add("playstation");
            }
            string rawDefLayout = (GetString(controllerCap, "defaultLayout", "auto") ?? "auto").Trim().ToLowerInvariant();
            string controllerDefaultLayout = (rawDefLayout == "xbox" || rawDefLayout == "playstation" || rawDefLayout == "nintendo") ? rawDefLayout : "auto";
            bool nintendoConfirmEast = !string.Equals((GetString(controllerCap, "nintendoConfirmStyle", "east") ?? "east").Trim(), "south", StringComparison.OrdinalIgnoreCase);

            var installerCap = GetDict(capabilities, "installer");
            var installerRuntimes = new List<ChoiceOption>();
            var rawRuntimes = installerCap != null ? GetList(installerCap, "runtimes") : null;
            if (rawRuntimes != null)
            {
                foreach (var rtObj in rawRuntimes)
                {
                    var rt = rtObj as IDictionary<string, object>;
                    if (rt == null || !MatchesContext(rt, platform, environment)) continue;
                    string rtId = (GetString(rt, "id", "") ?? "").Trim();
                    if (rtId.Length == 0) continue;
                    string lk = GetString(rt, "labelKey", null);
                    string lbl = rtId;
                    if (!string.IsNullOrEmpty(lk))
                    {
                        List<string> rtKws;
                        lbl = StringEntry(lk, strings, stdStrings, false, out rtKws);
                    }
                    installerRuntimes.Add(new ChoiceOption { Value = rtId, Label = string.IsNullOrEmpty(lbl) ? rtId : lbl });
                }
            }

            var productTheme = new Dictionary<string, string>(StringComparer.Ordinal);
            var rawTheme = GetDict(product, "theme");
            if (rawTheme != null)
            {
                foreach (var kv in rawTheme)
                    if (kv.Value is string && ((string)kv.Value).Length > 0) productTheme[kv.Key] = (string)kv.Value;
            }

            return new ResolvedManifest
            {
                ManifestDir = root,
                Platform = platform,
                Environment = environment,
                Product = product,
                Capabilities = capabilities,
                SettingsSchema = settingsSchema,
                Adapter = adapter,
                HostingOptions = hostingOptions,
                Tabs = tabs,
                ControlsById = controlsById,
                UiStrings = uiStrings,
                ProductName = productName,
                ProductEyebrow = productEyebrow,
                ProductSubtitle = productSubtitle,
                ProductVersion = productVersion,
                ProductIconPath = productIconPath,
                Editions = editions,
                Home = homeSpec,
                Hosting = hostingSpec,
                ControllerPrompts = controllerPrompts,
                ProductTheme = productTheme,
                Locale = resolvedLocale,
                AvailableLocales = availableLocales,
                SupportedControllerTypes = supportedControllerTypes,
                ControllerDefaultLayout = controllerDefaultLayout,
                NintendoConfirmEast = nintendoConfirmEast,
                RadialWheelTheme = RadialWheelTheme.Load(root, stdCatalogPath),
                InstallerRuntimes = installerRuntimes,
            };
        }

        static List<string> ParseControllerTypeList(IList<object> raw)
        {
            var result = new List<string>();
            if (raw == null) return result;
            foreach (var item in raw)
            {
                string s = (Convert.ToString(item, CultureInfo.InvariantCulture) ?? "").Trim().ToLowerInvariant();
                if ((s == "xbox" || s == "playstation" || s == "nintendo") && !result.Contains(s))
                    result.Add(s);
            }
            return result;
        }

        public static string UiText(IDictionary<string, string> uiStrings, string key, params KeyValuePair<string, string>[] args)
        {
            string text;
            if (uiStrings == null || !uiStrings.TryGetValue(key, out text))
                throw new InvalidOperationException("Missing uiString: " + key);
            if (args != null)
                foreach (var kv in args)
                    text = text.Replace("{" + kv.Key + "}", kv.Value ?? "");
            return text;
        }

        public static bool EvaluatePredicate(
            IDictionary<string, object> pred,
            Func<string, object> getSetting,
            Func<string, bool> getCapability)
        {
            if (pred == null) return true;
            object settingObj;
            if (pred.TryGetValue("setting", out settingObj) && settingObj is string)
            {
                object actual = getSetting((string)settingObj);
                object eq;
                if (pred.TryGetValue("equals", out eq) && !MiniJson.ValuesEqual(actual, eq)) return false;
                object neq;
                if (pred.TryGetValue("notEquals", out neq) && MiniJson.ValuesEqual(actual, neq)) return false;
                object inObj;
                if (pred.TryGetValue("in", out inObj) && inObj is IList<object>)
                {
                    bool found = false;
                    foreach (var item in (IList<object>)inObj)
                        if (MiniJson.ValuesEqual(actual, item)) { found = true; break; }
                    if (!found) return false;
                }
                return true;
            }
            object capObj;
            if (pred.TryGetValue("capability", out capObj) && capObj is string)
            {
                object eq;
                bool want = pred.TryGetValue("equals", out eq) && (eq is bool) && (bool)eq;
                return getCapability((string)capObj) == want;
            }
            object allObj;
            if (pred.TryGetValue("all", out allObj) && allObj is IList<object>)
            {
                foreach (var sub in (IList<object>)allObj)
                    if (!EvaluatePredicate(sub as IDictionary<string, object>, getSetting, getCapability)) return false;
                return true;
            }
            object anyObj;
            if (pred.TryGetValue("any", out anyObj) && anyObj is IList<object>)
            {
                foreach (var sub in (IList<object>)anyObj)
                    if (EvaluatePredicate(sub as IDictionary<string, object>, getSetting, getCapability)) return true;
                return false;
            }
            return true;
        }
    }
}
