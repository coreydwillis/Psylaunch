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
            if (type == "slider" || type == "number")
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
            if (type == "text" || type == "info_row") return raw == null ? "" : Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "";
            if (type == "subtitle_preview" || type == "radial_wheel_preview") return "";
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
            if (type == "controller_diagram")
                return raw == null ? "auto" : (Convert.ToString(raw, CultureInfo.InvariantCulture) ?? "auto");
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
                string onStr = ManifestLoader.UiText(uiStrings, "ui.value.on");
                string offStr = ManifestLoader.UiText(uiStrings, "ui.value.off");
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
            if (type == "slider" || type == "number")
            {
                string numStr = MiniJson.IsNumber(value)
                    ? CanonicalFormat.FormatNumber(Convert.ToDouble(value, CultureInfo.InvariantCulture))
                    : "0";
                if (string.IsNullOrEmpty(unit)) return numStr;
                if (unit == "%") return numStr + "%";
                return numStr + " " + unit;
            }
            if (type == "text" || type == "info_row") return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (type == "subtitle_preview" || type == "radial_wheel_preview") return "";
            if (type == "secret")
            {
                var s = value as string;
                return !string.IsNullOrEmpty(s) ? "********" : "";
            }
            if (type == "color") return value is string ? ((string)value).ToUpperInvariant() : "";
            if (type == "path_picker") return value == null ? "" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (type == "action_row") return buttonLabel ?? "";
            if (type == "controller_diagram") return ManifestLoader.UiText(uiStrings, "ui.controller.diagram_title");
            if (type == "rebind_table")
            {
                string fallback = ManifestLoader.UiText(uiStrings, "ui.rebind.default_summary");
                var d = value as IDictionary<string, object>;
                if (d != null)
                {
                    if (d.Count == 0) return fallback;
                    string key = d.Count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other";
                    return ManifestLoader.UiText(uiStrings, key, new KeyValuePair<string, string>("count", d.Count.ToString(CultureInfo.InvariantCulture)));
                }
                var l = value as IList<object>;
                if (l != null)
                {
                    if (l.Count == 0) return fallback;
                    string key = l.Count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other";
                    return ManifestLoader.UiText(uiStrings, key, new KeyValuePair<string, string>("count", l.Count.ToString(CultureInfo.InvariantCulture)));
                }
                return fallback;
            }
            if (type == "ordered_list")
            {
                var l = value as IList<object>;
                int count = l == null ? 0 : l.Count;
                string key = count == 1 ? "ui.list.count_one" : "ui.list.count_other";
                return ManifestLoader.UiText(uiStrings, key, new KeyValuePair<string, string>("count", count.ToString(CultureInfo.InvariantCulture)));
            }
            return CanonicalScalarString(value);
        }

        public static string HostingRuleControlType(HostingRuleSpec rule)
        {
            if (rule.Type == "number")
            {
                if (rule.Choices != null && rule.Choices.Count > 0) return "choice";
                if (rule.MinValue.HasValue && rule.MaxValue.HasValue) return "slider";
                return "number";
            }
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

            var sf = hosting.SessionFields ?? new HostingSessionFields();
            bool worldVisible = activeMode != null && activeMode.PicksWorld;
            if (worldVisible && activeMode != null && !string.IsNullOrEmpty(activeMode.WorldVisibleWhenRule))
            {
                worldVisible = MiniJson.ValuesEqual(
                    session.GetHostingRule(activeMode.WorldVisibleWhenRule),
                    activeMode.WorldVisibleWhenEquals);
            }

            var modeChoices = new List<ChoiceOption>();
            foreach (var m in hosting.Modes) modeChoices.Add(new ChoiceOption { Value = m.Id, Label = m.Name });
            var worldChoices = new List<ChoiceOption>();
            foreach (var w in hosting.Worlds) worldChoices.Add(new ChoiceOption { Value = w.Id, Label = w.Name });

            var sessionControls = new List<SynthesizedControl>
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
                    Visible = worldVisible,
                    Enabled = true,
                    Value = activeWorldId,
                    Choices = worldChoices,
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                },
            };
            if (sf.ShowRoomName)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_room_name",
                    Type = "text",
                    Title = UiStr(manifest, "ui.hosting.room_name", "Room Name"),
                    Subtitle = "",
                    Visible = true,
                    Enabled = true,
                    Value = session.GetHostingRoomName(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }
            if (sf.ShowVisibility)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_visibility",
                    Type = "choice",
                    Title = UiStr(manifest, "ui.hosting.visibility", "Who Can Join"),
                    Subtitle = "",
                    Visible = true,
                    Enabled = true,
                    Value = session.GetHostingVisibility(),
                    Choices = new List<ChoiceOption>
                    {
                        new ChoiceOption { Value = "anyone", Label = UiStr(manifest, "ui.hosting.visibility.anyone", "Anyone") },
                        new ChoiceOption { Value = "friends", Label = UiStr(manifest, "ui.hosting.visibility.friends", "Friends") },
                        new ChoiceOption { Value = "local", Label = UiStr(manifest, "ui.hosting.visibility.local", "Local Network") },
                    },
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }
            if (sf.ShowRoomCode)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_room_code",
                    Type = "text",
                    Title = UiStr(manifest, "ui.hosting.room_code", "Room Code"),
                    Subtitle = "",
                    Visible = !string.Equals(session.GetHostingVisibility(), "local", StringComparison.Ordinal),
                    Enabled = true,
                    Value = session.GetHostingRoomCode(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }
            if (sf.ShowPassword)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_password",
                    Type = "secret",
                    Title = UiStr(manifest, "ui.hosting.password", "Password"),
                    Subtitle = "",
                    Visible = true,
                    Enabled = true,
                    Value = session.GetHostingPassword(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }
            if (sf.ShowPort)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_port",
                    Type = "number",
                    Title = UiStr(manifest, "ui.hosting.port", "Port"),
                    Subtitle = "",
                    Visible = true,
                    Enabled = true,
                    Value = session.GetHostingPort(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    MinValue = 1,
                    MaxValue = 65535,
                    Step = 1,
                    Placeholder = "",
                });
            }
            if (sf.ShowSaveSlot)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_save_slot",
                    Type = "text",
                    Title = UiStr(manifest, "ui.hosting.save_slot", "Save Slot"),
                    Subtitle = "",
                    Visible = true,
                    Enabled = true,
                    Value = session.GetHostingSaveSlot(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }
            if (sf.ShowLanAddress)
            {
                sessionControls.Add(new SynthesizedControl
                {
                    Id = "hosting_lan_ip",
                    Type = "info_row",
                    Title = ManifestLoader.UiText(manifest.UiStrings, "ui.hosting.lan_address"),
                    Subtitle = ManifestLoader.UiText(manifest.UiStrings, "ui.hosting.lan_address_hint"),
                    Visible = true,
                    Enabled = true,
                    Value = PsyNetClient.DetectLanIp(),
                    Choices = new List<ChoiceOption>(),
                    Unit = "",
                    ButtonLabel = "",
                    Placeholder = "",
                });
            }

            sections.Add(new SynthesizedSection
            {
                Id = "session",
                Title = UiStr(manifest, "ui.hosting.section_session", "Session Setup"),
                Subtitle = "",
                Visible = true,
                Controls = sessionControls,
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
                string secTitle = hasGrp
                    ? (grp.UseModeTitle && activeMode != null ? activeMode.Name : grp.Title)
                    : UiStr(manifest, "ui.hosting.section_session", "Session Setup");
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
                    Title = secTitle,
                    Subtitle = "",
                    Visible = true,
                    Controls = ctrls,
                });
            }
            return sections;
        }

        public static void DetectGameEditionStatus(RuntimeSession session, out bool ready, out string title, out string subtitle)
        {
            var res = GameInstaller.VerifyGameEdition(session.GameDir, session.Manifest, null, null, false);
            ready = res.Ready;
            title = res.Title;
            subtitle = res.Subtitle;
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

            var navItems = new List<object>();
            long navOrder = 0;

            var tabsOut = new List<object>();
            foreach (var tab in manifest.Tabs)
            {
                bool tabVis = session.IsVisible(tab.VisibleWhen) && !session.IsTabHiddenBySimpleMode(tab.Id);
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
                Action appendHostingSections = () =>
                {
                    foreach (var sec in SynthesizeHostingSections(session))
                    {
                        var ctrlsOut = new List<object>();
                        foreach (var c in sec.Controls)
                        {
                            object rawVal;
                            if (string.Equals(c.Id, "hosting_room_code", StringComparison.Ordinal))
                                rawVal = "";
                            else if (string.Equals(c.Id, "hosting_lan_ip", StringComparison.Ordinal))
                                rawVal = "<LAN_IP>";
                            else
                                rawVal = c.Value;
                            object val = NormalizeControlValue(c.Type, rawVal, c.BuiltinAction, session.DataDir, session.GameDir, ready);
                            string fmt = FormatControlValue(c.Type, val, c.Choices, c.Unit, c.ButtonLabel, manifest.UiStrings);
                            bool vis = tabVis && sec.Visible && c.Visible && !session.IsControlHiddenBySimpleMode(c.Id);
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
                            { "collapsible", false },
                            { "defaultCollapsed", false },
                            { "controls", ctrlsOut },
                        });
                    }
                };
                Action appendBrowserSection = () =>
                {
                    object mpObj;
                    var mp = session.Manifest.Capabilities != null && session.Manifest.Capabilities.TryGetValue("multiplayer", out mpObj)
                        ? mpObj as IDictionary<string, object> : null;
                    object enObj;
                    bool mpEnabled = mp != null && mp.TryGetValue("enabled", out enObj) && (enObj is bool) && (bool)enObj;
                    if (tabVis && mpEnabled)
                    {
                        var btnDefs = new[]
                        {
                            new[] { "browser_refresh", UiStr(manifest, "ui.browser.refresh", "Refresh") },
                            new[] { "browser_host", UiStr(manifest, "ui.browser.host", "Host Game") },
                            new[] { "browser_join", UiStr(manifest, "ui.browser.join", "Join") },
                        };
                        var ctrlsOut = new List<object>();
                        foreach (var bd in btnDefs)
                        {
                            ctrlsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "id", bd[0] },
                                { "type", "button" },
                                { "title", bd[1] },
                                { "subtitle", "" },
                                { "visible", true },
                                { "enabled", true },
                                { "value", null },
                                { "formattedValue", bd[1] },
                                { "choices", new List<object>() },
                                { "tabOrder", tabOrder },
                                { "accessibleLabel", bd[1] },
                                { "accessibleDescription", bd[1] },
                            });
                            tabOrder++;
                        }
                        string filterAll = ManifestLoader.UiText(manifest.UiStrings, "ui.browser.filter_all");
                        string browserTitle = ManifestLoader.UiText(manifest.UiStrings, "ui.browser.title");
                        var filterChoices = new List<object>
                        {
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "value", "all" }, { "label", filterAll } },
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "value", "online" }, { "label", ManifestLoader.UiText(manifest.UiStrings, "ui.browser.filter_online") } },
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "value", "local" }, { "label", ManifestLoader.UiText(manifest.UiStrings, "ui.browser.filter_local") } },
                        };
                        ctrlsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", "browser_filter" },
                            { "type", "segmented" },
                            { "title", browserTitle },
                            { "subtitle", "" },
                            { "visible", true },
                            { "enabled", true },
                            { "value", "all" },
                            { "formattedValue", filterAll },
                            { "choices", filterChoices },
                            { "tabOrder", tabOrder },
                            { "accessibleLabel", browserTitle },
                            { "accessibleDescription", filterAll },
                        });
                        tabOrder++;
                        string serverLabel = ManifestLoader.UiText(manifest.UiStrings, "ui.browser.server_label");
                        string serverVal = session.GetPsyNetServerOverride();
                        ctrlsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", "browser_server" },
                            { "type", "text" },
                            { "title", serverLabel },
                            { "subtitle", "" },
                            { "visible", true },
                            { "enabled", true },
                            { "value", serverVal },
                            { "formattedValue", serverVal },
                            { "choices", new List<object>() },
                            { "tabOrder", tabOrder },
                            { "accessibleLabel", serverLabel },
                            { "accessibleDescription", serverLabel },
                        });
                        tabOrder++;
                        sectionsOut.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", "browser" },
                            { "title", browserTitle },
                            { "subtitle", "" },
                            { "visible", true },
                            { "collapsible", false },
                            { "defaultCollapsed", false },
                            { "controls", ctrlsOut },
                        });
                    }
                };
                if (tab.Kind == "hosting")
                {
                    appendHostingSections();
                }
                else if (tab.Kind == "room_browser")
                {
                    appendBrowserSection();
                }
                else if (tab.Kind == "multiplayer")
                {
                    appendBrowserSection();
                    if (session.Manifest.Hosting != null)
                    {
                        appendHostingSections();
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
                            bool ctrlVis = secVis && session.IsVisible(ctrl.VisibleWhen) && !session.IsControlHiddenBySimpleMode(ctrl.Id);
                            bool enabled = session.IsControlEnabled(ctrl);
                            object val = NormalizeControlValue(ctrl.Type, session.GetValue(ctrl.Id), ctrl.BuiltinAction, session.DataDir, session.GameDir, ready);
                            var resolvedChoices = session.ResolveChoices(ctrl);
                            string fmt = FormatControlValue(ctrl.Type, val, resolvedChoices, ctrl.Unit, ctrl.ButtonLabel, manifest.UiStrings);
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
                                { "choices", SerializeChoices(resolvedChoices) },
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
                            { "collapsible", sec.Collapsible },
                            { "defaultCollapsed", sec.DefaultCollapsed },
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
                { "backButton", new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "visible", true },
                        { "label", UiStr(manifest, "ui.nav.back", "Back") },
                        { "accessibleLabel", UiStr(manifest, "ui.nav.back", "Back") },
                    }
                },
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
