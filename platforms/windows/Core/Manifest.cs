// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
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
    }

    public sealed class SectionSpec
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public IDictionary<string, object> VisibleWhen { get; set; }
        public List<ControlSpec> Controls { get; set; }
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

        public bool CapabilityEnabled(string name)
        {
            object raw;
            if (Capabilities == null || !Capabilities.TryGetValue(name, out raw)) return false;
            var d = raw as IDictionary<string, object>;
            object en;
            return d != null && d.TryGetValue("enabled", out en) && (en is bool) && (bool)en;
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

        public static ResolvedManifest Load(string manifestDir, string platform, string environment, string stdCatalogPath)
        {
            string root = Path.GetFullPath(manifestDir);
            var launcher = LoadJsonObject(Path.Combine(root, "launcher.json"));
            string stringsRel = GetString(launcher, "stringsFile", "strings.json");
            var stringsDoc = LoadJsonObject(ResolveSafePath(root, stringsRel, "stringsFile"));
            var strings = GetDict(stringsDoc, "strings") ?? new Dictionary<string, object>(StringComparer.Ordinal);

            var stdDoc = LoadJsonObject(stdCatalogPath);
            var stdControls = GetDict(stdDoc, "controls") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var stdStrings = GetDict(stdDoc, "defaultStrings") ?? new Dictionary<string, object>(StringComparer.Ordinal);

            var product = GetDict(launcher, "product") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            string icon = GetString(product, "icon", null);
            if (!string.IsNullOrEmpty(icon)) ResolveSafePath(root, icon, "product.icon");

            var capabilities = GetDict(launcher, "capabilities") ?? new Dictionary<string, object>(StringComparer.Ordinal);
            var settingsSchema = GetDict(launcher, "settingsSchema");
            if (settingsSchema == null)
            {
                settingsSchema = new Dictionary<string, object>(StringComparer.Ordinal);
                settingsSchema["version"] = 1L;
                settingsSchema["storeFile"] = "settings.json";
            }
            var adapter = GetDict(launcher, "adapter");
            IDictionary<string, object> hostingOptions = null;
            string hostingRel = GetString(launcher, "hostingOptionsFile", null);
            if (!string.IsNullOrEmpty(hostingRel))
                hostingOptions = LoadJsonObject(ResolveSafePath(root, hostingRel, "hostingOptionsFile"));

            var tabs = new List<TabSpec>();
            var controlsById = new Dictionary<string, ControlSpec>(StringComparer.Ordinal);
            var rawTabs = GetList(launcher, "tabs") ?? new List<object>();

            foreach (var tabObj in rawTabs)
            {
                var rawTab = tabObj as IDictionary<string, object>;
                if (rawTab == null || !MatchesContext(rawTab, platform, environment)) continue;
                List<string> unused;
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
                            var rawChoices = GetList(merged, "choices");
                            if (rawChoices != null)
                            {
                                foreach (var optObj in rawChoices)
                                {
                                    var opt = optObj as IDictionary<string, object>;
                                    if (opt == null || !MatchesContext(opt, platform, environment)) continue;
                                    List<string> optKws;
                                    string label = StringEntry(GetString(opt, "labelKey"), strings, stdStrings, allowStd, out optKws);
                                    object optVal;
                                    opt.TryGetValue("value", out optVal);
                                    choices.Add(new ChoiceOption { Value = optVal, Label = label });
                                    allKws.AddRange(optKws);
                                }
                            }

                            object defVal = null;
                            bool hasDefault = merged.TryGetValue("default", out defVal);
                            var spec = new ControlSpec
                            {
                                Id = GetString(merged, "id"),
                                Type = GetString(merged, "type"),
                                Title = title,
                                Subtitle = subtitle,
                                Keywords = allKws,
                                DefaultValue = hasDefault ? MiniJson.DeepClone(defVal) : null,
                                HasDefault = hasDefault,
                                MinValue = GetDouble(merged, "min"),
                                MaxValue = GetDouble(merged, "max"),
                                Step = GetDouble(merged, "step"),
                                Choices = choices,
                                DynamicSource = GetString(merged, "dynamicSource", null),
                                Bind = GetDict(merged, "bind"),
                                VisibleWhen = GetDict(merged, "visibleWhen"),
                                EnabledWhen = GetDict(merged, "enabledWhen"),
                                BuiltinAction = GetString(merged, "builtinAction", null),
                                ActionId = GetString(merged, "actionId", null),
                                Unit = unit,
                            };
                            controls.Add(spec);
                            controlsById[spec.Id] = spec;
                        }

                        sections.Add(new SectionSpec
                        {
                            Id = GetString(rawSec, "id"),
                            Title = secTitle,
                            Subtitle = secSub,
                            VisibleWhen = GetDict(rawSec, "visibleWhen"),
                            Controls = controls,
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
            };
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
