// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Psylaunch
{
    public sealed class SynthesizedControl
    {
        public string Id { get; set; }
        public string RuleKey { get; set; }
        public string Type { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool Visible { get; set; }
        public bool Enabled { get; set; }
        public object Value { get; set; }
        public List<ChoiceOption> Choices { get; set; }
        public string Unit { get; set; }
        public string ButtonLabel { get; set; }
        public string BuiltinAction { get; set; }
        public double? MinValue { get; set; }
        public double? MaxValue { get; set; }
        public double? Step { get; set; }
        public string Placeholder { get; set; }
    }

    public sealed class SynthesizedSection
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool Visible { get; set; }
        public List<SynthesizedControl> Controls { get; set; }
    }

    public static class UITreeBuilder
    {
        static string UiStr(ResolvedManifest manifest, string key, string fallback)
        {
            string val;
            if (manifest.UiStrings != null && manifest.UiStrings.TryGetValue(key, out val) && val != null)
                return val;
            return fallback;
        }

        public static string NormalizeTreePath(object raw, string dataDir, string gameDir)
        {
            var str = raw as string;
            if (string.IsNullOrEmpty(str)) return "";
            if (str == "<GAME_DIR>" || str == "<DATA_DIR>") return str;
            string cleaned = str.TrimEnd('/', '\\');
            string gameNorm = Path.GetFullPath(gameDir).TrimEnd('/', '\\');
            string dataNorm = Path.GetFullPath(dataDir).TrimEnd('/', '\\');
            if (string.Equals(cleaned, gameNorm, StringComparison.OrdinalIgnoreCase)) return "<GAME_DIR>";
            if (string.Equals(cleaned, dataNorm, StringComparison.OrdinalIgnoreCase)) return "<DATA_DIR>";
            return str;
        }

        static string CanonicalScalarString(object value)
        {
            if (value == null) return "";
            if (value is bool) return (bool)value ? "true" : "false";
            if (MiniJson.IsNumber(value)) return CanonicalFormat.FormatNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture));
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }

        public static object NormalizeControlValue(
            string type,
            object raw,
            string builtinAction,
            string dataDir,
            string gameDir,
            bool gameReady)
        {
            if (type == "secret")
            {
                var s = raw as string;
                return !string.IsNullOrEmpty(s) ? "********" : "";
            }
            if (type == "color")
            {
                var s = raw as string;
                return !string.IsNullOrEmpty(s) ? s.ToUpperInvariant() : "";
            }
            if (type == "path_picker")
            {
                var s = raw as string;
                if (string.IsNullOrEmpty(s) && builtinAction == "choose_game_folder")
                    return gameReady ? "<GAME_DIR>" : "";
                return NormalizeTreePath(raw, dataDir, gameDir);
            }
            if (type == "action_row") return "";
            if (type == "toggle") return raw is bool && (bool)raw;
            if (type == "slider")
            {
                if (MiniJson.IsNumber(raw))
                {
                    double num = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                    if (!double.IsNaN(num) && !double.IsInfinity(num) && Math.Truncate(num) == num && Math.Abs(num) < 1e15)
                        return Convert.ToInt64(num, CultureInfo.InvariantCulture);
                    return num;
                }
                return 0L;
            }
            if (type == "text") return raw == null ? "" : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
            if (type == "rebind_table")
            {
                if (raw is IDictionary<string, object> || raw is IList<object>) return MiniJson.DeepClone(raw);
                return new Dictionary<string, object>(StringComparer.Ordinal);
            }
            if (type == "ordered_list")
            {
                if (raw is IList<object>) return MiniJson.DeepClone(raw);
                return new List<object>();
            }
            if (MiniJson.IsNumber(raw))
            {
                double num = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (!double.IsNaN(num) && !double.IsInfinity(num) && Math.Truncate(num) == num && Math.Abs(num) < 1e15)
                    return Convert.ToInt64(num, CultureInfo.InvariantCulture);
                return num;
            }
            return MiniJson.DeepClone(raw);
        }

        public static string FormatControlValue(
            string type,
            object value,
            IList<ChoiceOption> choices,
            string unit,
            string buttonLabel,
            IDictionary<string, string> uiStrings)
        {
            if (type == "toggle")
            {
                string onStr = uiStrings != null && uiStrings.ContainsKey("ui.value.on") ? uiStrings["ui.value.on"] : "On";
                string offStr = uiStrings != null && uiStrings.ContainsKey("ui.value.off") ? uiStrings["ui.value.off"] : "Off";
                return (value is bool && (bool)value) ? onStr : offStr;
            }
            if (type == "choice" || type == "segmented")
            {
                if (choices != null)
                {
                    foreach (var opt in choices)
                        if (MiniJson.ValuesEqual(value, opt.Value)) return opt.Label;
                }
                return CanonicalScalarString(value);
            }
            if (type == "slider")
            {
                string numStr = MiniJson.IsNumber(value)
                    ? CanonicalFormat.FormatNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture))
                    : "0";
                if (string.IsNullOrEmpty(unit)) return numStr;
                if (unit == "%") return numStr + "%";
                return numStr + " " + unit;
            }
            if (type == "text") return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (type == "secret")
            {
                var s = value as string;
                return !string.IsNullOrEmpty(s) ? "********" : "";
            }
            if (type == "color") return value is string ? ((string)value).ToUpperInvariant() : "";
            if (type == "path_picker") return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (type == "action_row") return buttonLabel ?? "";
            if (type == "rebind_table")
            {
                string fallback = uiStrings != null && uiStrings.ContainsKey("ui.rebind.default_summary")
                    ? uiStrings["ui.rebind.default_summary"] : "Default bindings";
                var d = value as IDictionary<string, object>;
                if (d != null) return d.Count == 0 ? fallback : d.Count + " bindings";
                var l = value as IList<object>;
                if (l != null) return l.Count == 0 ? fallback : l.Count + " bindings";
                return fallback;
            }
            if (type == "ordered_list")
            {
                var l = value as IList<object>;
                return (l == null ? 0 : l.Count) + " items";
            }
            return CanonicalScalarString(value);
        }

        public static string HostingRuleControlType(HostingRuleSpec rule)
        {
            if (rule.Type == "number") return rule.Choices != null && rule.Choices.Count > 0 ? "choice" : "slider";
            if (rule.Type == "toggle" || rule.Type == "choice" || rule.Type == "text") return rule.Type;
            return "text";
        }

        public static List<SynthesizedSection> SynthesizeHostingSections(RuntimeSession session)
        {
            var manifest = session.Manifest;
            var hosting = manifest.Hosting;
            var sections = new List<SynthesizedSection>();
            if (hosting == null) return sections;

            string activeModeId = session.GetHostingMode();
            HostingModeSpec activeMode = null;
            foreach (var m in hosting.Modes)
                if (string.Equals(m.Id, activeModeId, StringComparison.Ordinal)) { activeMode = m; break; }
            if (activeMode == null && hosting.Modes.Count > 0) activeMode = hosting.Modes[0];
            string activeWorldId = session.GetHostingWorld();

            var modeChoices = new List<ChoiceOption>();
            foreach (var m in hosting.Modes) modeChoices.Add(new ChoiceOption { Value = m.Id, Label = m.Name });
            var worldChoices = new List<ChoiceOption>();
            foreach (var w in hosting.Worlds) worldChoices.Add(new ChoiceOption { Value = w.Id, Label = w.Name });

            sections.Add(new SynthesizedSection
            {
                Id = "session",
                Title = UiStr(manifest, "ui.hosting.section_session", "Session Setup"),
                Subtitle = "",
                Visible = true,
                Controls = new List<SynthesizedControl>
                {
                    new SynthesizedControl
                    {
                        Id = "hosting_mode",
                        Type = "choice",
                        Title = UiStr(manifest, "ui.hosting.mode", "Game Mode"),
                        Subtitle = activeMode != null ? activeMode.Help : "",
                        Visible = true,
                        Enabled = true,
                        Value = activeModeId,
                        Choices = modeChoices,
                        Unit = "",
                        ButtonLabel = "",
                        Placeholder = "",
                    },
                    new SynthesizedControl
                    {
                        Id = "hosting_world",
                        Type = "choice",
                        Title = UiStr(manifest, "ui.hosting.world", "World"),
                        Subtitle = "",
                        Visible = activeMode != null && activeMode.PicksWorld,
                        Enabled = true,
                        Value = activeWorldId,
                        Choices = worldChoices,
                        Unit = "",
                        ButtonLabel = "",
                        Placeholder = "",
                    },
                },
            });

            var groupsByKey = new Dictionary<string, HostingGroupSpec>(StringComparer.Ordinal);
            var groupedRules = new Dictionary<string, List<HostingRuleSpec>>(StringComparer.Ordinal);
            var groupOrder = new List<string>();
            foreach (var g in hosting.Groups)
            {
                groupsByKey[g.TitleKey] = g;
                groupedRules[g.TitleKey] = new List<HostingRuleSpec>();
                groupOrder.Add(g.TitleKey);
            }
            foreach (var r in hosting.Rules)
            {
                string gk = groupsByKey.ContainsKey(r.GroupKey) ? r.GroupKey : "general";
                if (!groupedRules.ContainsKey(gk))
                {
                    groupedRules[gk] = new List<HostingRuleSpec>();
                    groupOrder.Add(gk);
                }
                groupedRules[gk].Add(r);
            }

            foreach (var gk in groupOrder)
            {
                var rules = groupedRules[gk];
                if (rules.Count == 0) continue;
                HostingGroupSpec grp;
                bool hasGrp = groupsByKey.TryGetValue(gk, out grp);
                var ctrls = new List<SynthesizedControl>();
                foreach (var r in rules)
                {
                    bool vis = r.Modes == null || r.Modes.Count == 0 || r.Modes.Contains(activeModeId);
                    ctrls.Add(new SynthesizedControl
                    {
                        Id = "hosting_rule_" + r.Key,
                        RuleKey = r.Key,
                        Type = HostingRuleControlType(r),
                        Title = r.Label,
                        Subtitle = r.Help,
                        Visible = vis,
                        Enabled = true,
                        Value = session.GetHostingRule(r.Key),
                        Choices = r.Choices ?? new List<ChoiceOption>(),
                        Unit = "",
                        ButtonLabel = "",
                        MinValue = r.MinValue,
                        MaxValue = r.MaxValue,
                        Step = r.Step,
                        Placeholder = "",
                    });
                }
                sections.Add(new SynthesizedSection
                {
                    Id = hasGrp ? grp.Id : "general",
                    Title = hasGrp ? grp.Title : UiStr(manifest, "ui.hosting.section_session", "Session Setup"),
                    Subtitle = "",
                    Visible = true,
                    Controls = ctrls,
                });
            }
            return sections;
        }

        public static void DetectGameEditionStatus(RuntimeSession session, out bool ready, out string title, out string subtitle)
        {
            var manifest = session.Manifest;
            object rawInst;
            IDictionary<string, object> instCap = manifest.Capabilities != null && manifest.Capabilities.TryGetValue("installer", out rawInst)
                ? rawInst as IDictionary<string, object> : null;
            object rawMarkers;
            var markers = instCap != null && instCap.TryGetValue("fileMarkers", out rawMarkers) ? rawMarkers as IList<object> : null;
            ready = Directory.Exists(session.GameDir);
            if (ready && markers != null)
            {
                foreach (var m in markers)
                {
                    var name = m as string;
                    if (!string.IsNullOrEmpty(name) && !File.Exists(Path.Combine(session.GameDir, name)) && !Directory.Exists(Path.Combine(session.GameDir, name)))
                    {
                        ready = false;
                        break;
                    }
                }
            }
            if (!ready)
            {
                title = UiStr(manifest, "ui.home.status.missing_game", "No game folder selected");
                subtitle = "";
                return;
            }
            string edLabel = "";
            object rawEds;
            if (instCap != null && instCap.TryGetValue("editions", out rawEds) && rawEds is IList<object>)
            {
                foreach (var item in (IList<object>)rawEds)
                {
                    var d = item as IDictionary<string, object>;
                    object st, idObj;
                    if (d != null && d.TryGetValue("status", out st) && string.Equals(st as string, "supported", StringComparison.Ordinal)
                        && d.TryGetValue("id", out idObj) && idObj is string)
                    {
                        string lbl;
                        if (manifest.Editions != null && manifest.Editions.TryGetValue((string)idObj, out lbl))
                        {
                            edLabel = lbl;
                            break;
                        }
                    }
                }
            }
            title = UiStr(manifest, "ui.home.status.ready", "Ready to launch");
            subtitle = string.IsNullOrEmpty(edLabel) ? "<GAME_DIR>" : edLabel;
        }

        static List<object> SerializeChoices(IList<ChoiceOption> choices)
        {
            var list = new List<object>();
            if (choices == null) return list;
            foreach (var c in choices)
            {
                list.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "value", MiniJson.DeepClone(c.Value) },
                    { "label", c.Label },
                });
            }
            return list;
        }

        public static Dictionary<string, object> BuildUITree(
            RuntimeSession session,
            string theme = "light",
            bool? gameReadyOverride = null,
            string editionSubtitleOverride = null,
            string launchState = "idle",
            bool updateVisible = false,
            string updateMessage = "")
        {
            var manifest = session.Manifest;
            bool detReady;
            string detTitle, detSub;
            DetectGameEditionStatus(session, out detReady, out detTitle, out detSub);
            bool ready = gameReadyOverride.HasValue ? gameReadyOverride.Value : detReady;
            string statusTitle = ready
                ? UiStr(manifest, "ui.home.status.ready", "Ready to launch")
                : UiStr(manifest, "ui.home.status.missing_game", "No game folder selected");
            string statusSub = ready ? (editionSubtitleOverride ?? detSub) : "";

            var navItems = new List<object>
            {
                new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "id", "home" },
                    { "title", UiStr(manifest, "ui.nav.home", "Home") },
                    { "kind", "home" },
                    { "visible", true },
                    { "tabOrder", 0L },
                    { "accessibleLabel", UiStr(manifest, "ui.nav.home", "Home") },
                },
            };
            long navOrder = 1;

            var tabsOut = new List<object>();
            foreach (var tab in manifest.Tabs)
            {
                bool tabVis = session.IsVisible(tab.VisibleWhen);
                navItems.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "id", tab.Id },
                    { "title", tab.Title },
                    { "kind", tab.Kind },
                    { "visible", tabVis },
                    { "tabOrder", tabVis ? navOrder : -1L },
                    { "accessibleLabel", tab.Title },
                });
                if (tabVis) navOrder++;

                long tabOrder = 0;
                var sectionsOut = new List<object>();
                if (tab.Kind == "hosting")
                {
                    foreach (var sec in SynthesizeHostingSections(session))
                    {
                        var ctrlsOut = new List<object>();
                        foreach (var c in sec.Controls)
                        {
                            object val = NormalizeControlValue(c.Type, c.Value, c.BuiltinAction, session.DataDir, session.GameDir, ready);
                            string fmt = FormatControlValue(c.Type, val, c.Choices, c.Unit, c.ButtonLabel, manifest.UiStrings);
                            bool vis = tabVis && sec.Visible && c.Visible;
                            ctrlsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "id", c.Id },
                                { "type", c.Type },
                                { "title", c.Title },
                                { "subtitle", c.Subtitle },
                                { "visible", vis },
                                { "enabled", c.Enabled },
                                { "value", val },
                                { "formattedValue", fmt },
                                { "choices", SerializeChoices(c.Choices) },
                                { "tabOrder", vis ? tabOrder : -1L },
                                { "accessibleLabel", c.Title },
                                { "accessibleDescription", !string.IsNullOrEmpty(c.Subtitle) ? c.Subtitle : fmt },
                            });
                            if (vis) tabOrder++;
                        }
                        sectionsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", sec.Id },
                            { "title", sec.Title },
                            { "subtitle", sec.Subtitle },
                            { "visible", tabVis && sec.Visible },
                            { "controls", ctrlsOut },
                        });
                    }
                }
                else
                {
                    foreach (var sec in tab.Sections)
                    {
                        bool secVis = tabVis && session.IsVisible(sec.VisibleWhen);
                        var ctrlsOut = new List<object>();
                        foreach (var ctrl in sec.Controls)
                        {
                            bool ctrlVis = secVis && session.IsVisible(ctrl.VisibleWhen);
                            bool enabled = session.IsControlEnabled(ctrl);
                            object val = NormalizeControlValue(ctrl.Type, session.GetValue(ctrl.Id), ctrl.BuiltinAction, session.DataDir, session.GameDir, ready);
                            string fmt = FormatControlValue(ctrl.Type, val, ctrl.Choices, ctrl.Unit, ctrl.ButtonLabel, manifest.UiStrings);
                            ctrlsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "id", ctrl.Id },
                                { "type", ctrl.Type },
                                { "title", ctrl.Title },
                                { "subtitle", ctrl.Subtitle },
                                { "visible", ctrlVis },
                                { "enabled", enabled },
                                { "value", val },
                                { "formattedValue", fmt },
                                { "choices", SerializeChoices(ctrl.Choices) },
                                { "tabOrder", ctrlVis ? tabOrder : -1L },
                                { "accessibleLabel", ctrl.Title },
                                { "accessibleDescription", !string.IsNullOrEmpty(ctrl.Subtitle) ? ctrl.Subtitle : fmt },
                            });
                            if (ctrlVis) tabOrder++;
                        }
                        sectionsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", sec.Id },
                            { "title", sec.Title },
                            { "subtitle", sec.Subtitle },
                            { "visible", secVis },
                            { "controls", ctrlsOut },
                        });
                    }
                }

                tabsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "id", tab.Id },
                    { "title", tab.Title },
                    { "kind", tab.Kind },
                    { "visible", tabVis },
                    { "restoreDefaults", tab.RestoreDefaults },
                    { "sections", sectionsOut },
                });
            }

            var homeRowsOut = new List<object>();
            long homeOrder = 2;
            if (manifest.Home != null && manifest.Home.Rows != null)
            {
                foreach (var row in manifest.Home.Rows)
                {
                    bool rVis = session.IsVisible(row.VisibleWhen);
                    bool rEnabled = session.IsVisible(row.EnabledWhen);
                    homeRowsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "id", row.Id },
                        { "title", row.Title },
                        { "subtitle", row.Subtitle },
                        { "badge", row.Badge },
                        { "icon", row.Icon },
                        { "visible", rVis },
                        { "enabled", rEnabled },
                        { "actionKind", row.ActionKind },
                        { "actionTarget", row.ActionTarget },
                        { "tabOrder", rVis ? homeOrder : -1L },
                        { "accessibleLabel", row.Title },
                        { "accessibleDescription", row.Subtitle },
                    });
                    if (rVis) homeOrder++;
                }
            }

            object prodIdObj;
            string prodId = manifest.Product != null && manifest.Product.TryGetValue("id", out prodIdObj) && prodIdObj is string
                ? (string)prodIdObj : "";

            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "schemaVersion", 1L },
                { "platform", manifest.Platform },
                { "environment", manifest.Environment },
                { "theme", theme },
                { "product", new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "id", prodId },
                        { "name", manifest.ProductName },
                        { "eyebrow", manifest.ProductEyebrow },
                        { "subtitle", manifest.ProductSubtitle },
                        { "version", manifest.ProductVersion },
                    }
                },
                { "navigation", navItems },
                { "search", new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "visible", true },
                        { "placeholder", UiStr(manifest, "ui.search.placeholder", "Search settings") },
                        { "accessibleLabel", UiStr(manifest, "ui.search.placeholder", "Search settings") },
                    }
                },
                { "home", new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "hero", new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "title", manifest.ProductName },
                                { "eyebrow", manifest.ProductEyebrow },
                                { "subtitle", manifest.ProductSubtitle },
                                { "version", manifest.ProductVersion },
                                { "menuLabel", UiStr(manifest, "ui.home.menu", "Menu") },
                                { "tabOrder", 0L },
                                { "accessibleLabel", (manifest.ProductName + " v" + manifest.ProductVersion).Trim() },
                            }
                        },
                        { "updateBar", new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "visible", updateVisible },
                                { "message", updateMessage },
                            }
                        },
                        { "launchButton", new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "title", manifest.Home != null ? manifest.Home.LaunchTitle : "" },
                                { "subtitle", manifest.Home != null ? manifest.Home.LaunchSubtitle : "" },
                                { "enabled", launchState == "idle" },
                                { "state", launchState },
                                { "tabOrder", 1L },
                                { "accessibleLabel", manifest.Home != null ? manifest.Home.LaunchTitle : "" },
                                { "accessibleDescription", manifest.Home != null ? manifest.Home.LaunchSubtitle : "" },
                            }
                        },
                        { "rows", homeRowsOut },
                        { "gameCopyFooter", new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "statusTitle", statusTitle },
                                { "statusSubtitle", statusSub },
                                { "buttonLabel", UiStr(manifest, "ui.home.choose_game", "Choose Game") },
                                { "tabOrder", homeOrder },
                                { "accessibleLabel", UiStr(manifest, "ui.home.choose_game", "Choose Game") },
                                { "accessibleDescription", statusSub },
                            }
                        },
                    }
                },
                { "tabs", tabsOut },
            };
        }
    }
}
