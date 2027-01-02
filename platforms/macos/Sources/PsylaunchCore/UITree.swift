import Foundation
#if canImport(AppKit)
import AppKit
#endif

public struct SynthesizedControl {
    public let id: String
    public let ruleKey: String?
    public let type: String
    public let title: String
    public let subtitle: String
    public let visible: Bool
    public let enabled: Bool
    public let value: Any?
    public let choices: [ChoiceOption]
    public let unit: String
    public let buttonLabel: String
    public let builtinAction: String?
    public let minValue: Double?
    public let maxValue: Double?
    public let step: Double?
    public let placeholder: String
}

public struct SynthesizedSection {
    public let id: String
    public let title: String
    public let subtitle: String
    public let visible: Bool
    public let controls: [SynthesizedControl]
}

public enum UITreeBuilder {
    public static func normalizeTreePath(_ raw: Any?, dataDir: URL, gameDir: URL) -> String {
        guard let str = raw as? String, !str.isEmpty else { return "" }
        let cleaned = str.hasSuffix("/") || str.hasSuffix("\\") ? String(str.dropLast()) : str
        let gameNorm = gameDir.standardizedFileURL.resolvingSymlinksInPath().path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let dataNorm = dataDir.standardizedFileURL.resolvingSymlinksInPath().path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let cleanNoSlash = cleaned.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        if str == "<GAME_DIR>" || cleanNoSlash == gameNorm { return "<GAME_DIR>" }
        if str == "<DATA_DIR>" || cleanNoSlash == dataNorm { return "<DATA_DIR>" }
        return str
    }

    private static func canonicalScalarString(_ value: Any?) -> String {
        guard let value else { return "" }
        if value is NSNull { return "" }
        if let b = JsonValues.asBool(value) { return b ? "true" : "false" }
        if let n = JsonValues.asNumber(value) { return CanonicalFormat.formatNumber(n) }
        return String(describing: value)
    }

    public static func normalizeControlValue(
        type: String,
        raw: Any?,
        builtinAction: String?,
        dataDir: URL,
        gameDir: URL,
        gameReady: Bool
    ) -> Any {
        switch type {
        case "secret":
            if let s = raw as? String, !s.isEmpty { return "********" }
            return ""
        case "color":
            if let s = raw as? String, !s.isEmpty { return s.uppercased() }
            return ""
        case "path_picker":
            let s = raw as? String ?? ""
            if s.isEmpty && builtinAction == "choose_game_folder" {
                return gameReady ? "<GAME_DIR>" : ""
            }
            return normalizeTreePath(raw, dataDir: dataDir, gameDir: gameDir)
        case "action_row":
            return ""
        case "toggle":
            return JsonValues.asBool(raw) == true
        case "slider", "number":
            if let n = JsonValues.asNumber(raw) {
                if n.isFinite && n.rounded(.towardZero) == n && abs(n) < 1e15 {
                    return Int(n)
                }
                return n
            }
            return 0
        case "text", "info_row":
            return raw.flatMap { $0 is NSNull ? nil : String(describing: $0) } ?? ""
        case "subtitle_preview", "radial_wheel_preview":
            return ""
        case "rebind_table":
            if let d = raw as? [String: Any] { return d }
            if let a = raw as? [Any] { return a }
            return [String: Any]()
        case "ordered_list":
            if let a = raw as? [Any] { return a }
            return [Any]()
        case "controller_diagram":
            return raw.flatMap { $0 is NSNull ? nil : String(describing: $0) } ?? "auto"
        default:
            if let n = JsonValues.asNumber(raw), n.isFinite && n.rounded(.towardZero) == n && abs(n) < 1e15 {
                return Int(n)
            }
            return raw ?? NSNull()
        }
    }

    public static func formatControlValue(
        type: String,
        value: Any,
        choices: [ChoiceOption],
        unit: String,
        buttonLabel: String,
        uiStrings: [String: String]
    ) -> String {
        switch type {
        case "toggle":
            return JsonValues.asBool(value) == true
                ? (ManifestLoader.uiText(uiStrings, "ui.value.on"))
                : (ManifestLoader.uiText(uiStrings, "ui.value.off"))
        case "choice", "segmented":
            for opt in choices where JsonValues.equals(value, opt.value) {
                return opt.label
            }
            return canonicalScalarString(value)
        case "slider", "number":
            let numStr = JsonValues.asNumber(value).map(CanonicalFormat.formatNumber) ?? "0"
            if unit.isEmpty { return numStr }
            if unit == "%" { return "\(numStr)%" }
            return "\(numStr) \(unit)"
        case "text", "info_row":
            return value is NSNull ? "" : String(describing: value)
        case "subtitle_preview", "radial_wheel_preview":
            return ""
        case "secret":
            if let s = value as? String, !s.isEmpty { return "********" }
            return ""
        case "color":
            return (value as? String)?.uppercased() ?? ""
        case "path_picker":
            return (value as? String) ?? ""
        case "action_row":
            return buttonLabel
        case "controller_diagram":
            return ManifestLoader.uiText(uiStrings, "ui.controller.diagram_title")
        case "rebind_table":
            let fallback = ManifestLoader.uiText(uiStrings, "ui.rebind.default_summary")
            if let d = value as? [String: Any] {
                if d.isEmpty { return fallback }
                let key = d.count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other"
                return ManifestLoader.uiText(uiStrings, key, ["count": "\(d.count)"])
            }
            if let a = value as? [Any] {
                if a.isEmpty { return fallback }
                let key = a.count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other"
                return ManifestLoader.uiText(uiStrings, key, ["count": "\(a.count)"])
            }
            return fallback
        case "ordered_list":
            let count = (value as? [Any])?.count ?? 0
            let key = count == 1 ? "ui.list.count_one" : "ui.list.count_other"
            return ManifestLoader.uiText(uiStrings, key, ["count": "\(count)"])
        default:
            return canonicalScalarString(value)
        }
    }

    public static func hostingRuleControlType(_ rule: HostingRuleSpec) -> String {
        switch rule.type {
        case "number":
            if !rule.choices.isEmpty { return "choice" }
            if rule.minValue != nil && rule.maxValue != nil { return "slider" }
            return "number"
        case "toggle", "choice", "text":
            return rule.type
        default:
            return "text"
        }
    }

    public static func synthesizeHostingSections(session: RuntimeSession) -> [SynthesizedSection] {
        let manifest = session.manifest
        guard let hosting = manifest.hosting else { return [] }
        let ui = manifest.uiStrings
        let activeModeId = session.getHostingMode()
        let activeMode = hosting.modes.first(where: { $0.id == activeModeId }) ?? hosting.modes.first
        let activeWorldId = session.getHostingWorld()

        let sf = hosting.sessionFields
        var worldVisible = activeMode?.picksWorld ?? false
        if worldVisible, let mode = activeMode, !mode.worldVisibleWhenRule.isEmpty {
            worldVisible = JsonValues.equals(
                session.getHostingRule(mode.worldVisibleWhenRule),
                mode.worldVisibleWhenEquals
            )
        }

        var sessionControls: [SynthesizedControl] = [
            SynthesizedControl(
                id: "hosting_mode",
                ruleKey: nil,
                type: "choice",
                title: ManifestLoader.uiText(ui, "ui.hosting.mode"),
                subtitle: activeMode?.help ?? "",
                visible: true,
                enabled: true,
                value: activeModeId,
                choices: hosting.modes.map { ChoiceOption(value: $0.id, label: $0.name) },
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ),
            SynthesizedControl(
                id: "hosting_world",
                ruleKey: nil,
                type: "choice",
                title: ManifestLoader.uiText(ui, "ui.hosting.world"),
                subtitle: "",
                visible: worldVisible,
                enabled: true,
                value: activeWorldId,
                choices: hosting.worlds.map { ChoiceOption(value: $0.id, label: $0.name) },
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ),
        ]
        if sf.showRoomName {
            sessionControls.append(SynthesizedControl(
                id: "hosting_room_name",
                ruleKey: nil,
                type: "text",
                title: ManifestLoader.uiText(ui, "ui.hosting.room_name"),
                subtitle: "",
                visible: true,
                enabled: true,
                value: session.getHostingRoomName(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }
        if sf.showVisibility {
            sessionControls.append(SynthesizedControl(
                id: "hosting_visibility",
                ruleKey: nil,
                type: "choice",
                title: ManifestLoader.uiText(ui, "ui.hosting.visibility"),
                subtitle: "",
                visible: true,
                enabled: true,
                value: session.getHostingVisibility(),
                choices: [
                    ChoiceOption(value: "anyone", label: ManifestLoader.uiText(ui, "ui.hosting.visibility.anyone")),
                    ChoiceOption(value: "friends", label: ManifestLoader.uiText(ui, "ui.hosting.visibility.friends")),
                    ChoiceOption(value: "local", label: ManifestLoader.uiText(ui, "ui.hosting.visibility.local"))
                ],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }
        if sf.showRoomCode {
            sessionControls.append(SynthesizedControl(
                id: "hosting_room_code",
                ruleKey: nil,
                type: "text",
                title: ManifestLoader.uiText(ui, "ui.hosting.room_code"),
                subtitle: "",
                visible: session.getHostingVisibility() != "local",
                enabled: true,
                value: session.getHostingRoomCode(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }
        if sf.showPassword {
            sessionControls.append(SynthesizedControl(
                id: "hosting_password",
                ruleKey: nil,
                type: "secret",
                title: ManifestLoader.uiText(ui, "ui.hosting.password"),
                subtitle: "",
                visible: true,
                enabled: true,
                value: session.getHostingPassword(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }
        if sf.showPort {
            sessionControls.append(SynthesizedControl(
                id: "hosting_port",
                ruleKey: nil,
                type: "number",
                title: ManifestLoader.uiText(ui, "ui.hosting.port"),
                subtitle: "",
                visible: true,
                enabled: true,
                value: session.getHostingPort(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: 1,
                maxValue: 65535,
                step: 1,
                placeholder: ""
            ))
        }
        if sf.showSaveSlot {
            sessionControls.append(SynthesizedControl(
                id: "hosting_save_slot",
                ruleKey: nil,
                type: "text",
                title: ManifestLoader.uiText(ui, "ui.hosting.save_slot"),
                subtitle: "",
                visible: true,
                enabled: true,
                value: session.getHostingSaveSlot(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }
        if sf.showLanAddress {
            sessionControls.append(SynthesizedControl(
                id: "hosting_lan_ip",
                ruleKey: nil,
                type: "info_row",
                title: ManifestLoader.uiText(ui, "ui.hosting.lan_address"),
                subtitle: ManifestLoader.uiText(ui, "ui.hosting.lan_address_hint"),
                visible: true,
                enabled: true,
                value: PsyNetClient.detectLanIp(),
                choices: [],
                unit: "",
                buttonLabel: "",
                builtinAction: nil,
                minValue: nil,
                maxValue: nil,
                step: nil,
                placeholder: ""
            ))
        }

        var sections: [SynthesizedSection] = [
            SynthesizedSection(
                id: "session",
                title: ManifestLoader.uiText(ui, "ui.hosting.section_session"),
                subtitle: "",
                visible: true,
                controls: sessionControls
            ),
        ]

        var groupsByKey: [String: HostingGroupSpec] = [:]
        var groupedRules: [String: [HostingRuleSpec]] = [:]
        var groupOrder: [String] = []
        for g in hosting.groups {
            groupsByKey[g.titleKey] = g
            groupedRules[g.titleKey] = []
            groupOrder.append(g.titleKey)
        }
        for rule in hosting.rules {
            let gk = groupsByKey[rule.groupKey] != nil ? rule.groupKey : "general"
            if groupedRules[gk] == nil {
                groupedRules[gk] = []
                groupOrder.append(gk)
            }
            groupedRules[gk]?.append(rule)
        }

        for gk in groupOrder {
            guard let rules = groupedRules[gk], !rules.isEmpty else { continue }
            let secId: String
            let secTitle: String
            if let grp = groupsByKey[gk] {
                secId = grp.id
                secTitle = (grp.useModeTitle && activeMode != nil) ? activeMode!.name : grp.title
            } else {
                secId = "general"
                secTitle = ManifestLoader.uiText(ui, "ui.hosting.section_session")
            }
            let ctrls = rules.map { rule -> SynthesizedControl in
                let vis = rule.modes.isEmpty || rule.modes.contains(activeModeId)
                return SynthesizedControl(
                    id: "hosting_rule_\(rule.key)",
                    ruleKey: rule.key,
                    type: hostingRuleControlType(rule),
                    title: rule.label,
                    subtitle: rule.help,
                    visible: vis,
                    enabled: true,
                    value: session.getHostingRule(rule.key),
                    choices: rule.choices,
                    unit: "",
                    buttonLabel: "",
                    builtinAction: nil,
                    minValue: rule.minValue,
                    maxValue: rule.maxValue,
                    step: rule.step,
                    placeholder: ""
                )
            }
            sections.append(SynthesizedSection(id: secId, title: secTitle, subtitle: "", visible: true, controls: ctrls))
        }
        return sections
    }

    public static func detectGameEditionStatus(session: RuntimeSession) -> (ready: Bool, title: String, subtitle: String) {
        let res = GameInstaller.verifyGameEdition(gameDir: session.gameDir, manifest: session.manifest, invokeAdapter: false)
        return (res.ready, res.title, res.subtitle)
    }

    public static func buildUITree(
        session: RuntimeSession,
        theme: String = "light",
        gameReady: Bool? = nil,
        editionSubtitle: String? = nil,
        launchState: String = "idle",
        updateVisible: Bool = false,
        updateMessage: String = ""
    ) -> [String: Any] {
        let manifest = session.manifest
        let ui = manifest.uiStrings
        let detected = detectGameEditionStatus(session: session)
        let ready = gameReady ?? detected.ready
        let statusTitle = ready
            ? (ManifestLoader.uiText(ui, "ui.home.status.ready"))
            : (ManifestLoader.uiText(ui, "ui.home.status.missing_game"))
        let statusSub = ready ? (editionSubtitle ?? detected.subtitle) : ""

        var navItems: [[String: Any]] = []
        var navOrder = 0

        var tabsOut: [[String: Any]] = []
        for tab in manifest.tabs {
            let tabVis = session.isVisible(tab.visibleWhen) && !session.isTabHiddenBySimpleMode(tab.id)
            navItems.append([
                "id": tab.id,
                "title": tab.title,
                "kind": tab.kind,
                "visible": tabVis,
                "tabOrder": tabVis ? navOrder : -1,
                "accessibleLabel": tab.title,
            ])
            if tabVis { navOrder += 1 }

            var tabOrder = 0
            var sectionsOut: [[String: Any]] = []
            func appendHostingSections() {
                for sec in synthesizeHostingSections(session: session) {
                    var ctrlsOut: [[String: Any]] = []
                    for c in sec.controls {
                        let rawVal: Any?
                        if c.id == "hosting_room_code" {
                            rawVal = ""
                        } else if c.id == "hosting_lan_ip" {
                            rawVal = "<LAN_IP>"
                        } else {
                            rawVal = c.value
                        }
                        let val = normalizeControlValue(
                            type: c.type, raw: rawVal, builtinAction: c.builtinAction,
                            dataDir: session.dataDir, gameDir: session.gameDir, gameReady: ready
                        )
                        let fmt = formatControlValue(
                            type: c.type, value: val, choices: c.choices,
                            unit: c.unit, buttonLabel: c.buttonLabel, uiStrings: ui
                        )
                        let vis = tabVis && sec.visible && c.visible && !session.isControlHiddenBySimpleMode(c.id)
                        ctrlsOut.append([
                            "id": c.id,
                            "type": c.type,
                            "title": c.title,
                            "subtitle": c.subtitle,
                            "visible": vis,
                            "enabled": c.enabled,
                            "value": val,
                            "formattedValue": fmt,
                            "choices": c.choices.map { ["value": $0.value, "label": $0.label] },
                            "tabOrder": vis ? tabOrder : -1,
                            "accessibleLabel": c.title,
                            "accessibleDescription": c.subtitle.isEmpty ? fmt : c.subtitle,
                        ])
                        if vis { tabOrder += 1 }
                    }
                    sectionsOut.append([
                        "id": sec.id,
                        "title": sec.title,
                        "subtitle": sec.subtitle,
                        "visible": tabVis && sec.visible,
                        "collapsible": false,
                        "defaultCollapsed": false,
                        "controls": ctrlsOut,
                    ])
                }
            }
            func appendBrowserSection() {
                let mp = session.manifest.capabilities["multiplayer"] as? [String: Any]
                let mpEnabled = JsonValues.asBool(mp?["enabled"]) == true
                if tabVis && mpEnabled {
                    let btnDefs: [(String, String)] = [
                        ("browser_refresh", ManifestLoader.uiText(ui, "ui.browser.refresh")),
                        ("browser_host", ManifestLoader.uiText(ui, "ui.browser.host")),
                        ("browser_join", ManifestLoader.uiText(ui, "ui.browser.join"))
                    ]
                    var ctrlsOut: [[String: Any]] = []
                    for (bid, btitle) in btnDefs {
                        ctrlsOut.append([
                            "id": bid,
                            "type": "button",
                            "title": btitle,
                            "subtitle": "",
                            "visible": true,
                            "enabled": true,
                            "value": NSNull(),
                            "formattedValue": btitle,
                            "choices": [],
                            "tabOrder": tabOrder,
                            "accessibleLabel": btitle,
                            "accessibleDescription": btitle,
                        ])
                        tabOrder += 1
                    }
                    let browserTitle = ManifestLoader.uiText(ui, "ui.browser.title")
                    let filterAll = ManifestLoader.uiText(ui, "ui.browser.filter_all")
                    let filterChoices: [[String: Any]] = [
                        ["value": "all", "label": filterAll],
                        ["value": "online", "label": ManifestLoader.uiText(ui, "ui.browser.filter_online")],
                        ["value": "local", "label": ManifestLoader.uiText(ui, "ui.browser.filter_local")],
                    ]
                    ctrlsOut.append([
                        "id": "browser_filter",
                        "type": "segmented",
                        "title": browserTitle,
                        "subtitle": "",
                        "visible": true,
                        "enabled": true,
                        "value": "all",
                        "formattedValue": filterAll,
                        "choices": filterChoices,
                        "tabOrder": tabOrder,
                        "accessibleLabel": browserTitle,
                        "accessibleDescription": filterAll,
                    ])
                    tabOrder += 1
                    let serverLabel = ManifestLoader.uiText(ui, "ui.browser.server_label")
                    let serverVal = session.getPsyNetServerOverride()
                    ctrlsOut.append([
                        "id": "browser_server",
                        "type": "text",
                        "title": serverLabel,
                        "subtitle": "",
                        "visible": true,
                        "enabled": true,
                        "value": serverVal,
                        "formattedValue": serverVal,
                        "choices": [],
                        "tabOrder": tabOrder,
                        "accessibleLabel": serverLabel,
                        "accessibleDescription": serverLabel,
                    ])
                    tabOrder += 1
                    sectionsOut.append([
                        "id": "browser",
                        "title": browserTitle,
                        "subtitle": "",
                        "visible": true,
                        "collapsible": false,
                        "defaultCollapsed": false,
                        "controls": ctrlsOut,
                    ])
                }
            }
            if tab.kind == "hosting" {
                appendHostingSections()
            } else if tab.kind == "room_browser" {
                appendBrowserSection()
            } else if tab.kind == "multiplayer" {
                appendBrowserSection()
                if session.manifest.hosting != nil {
                    appendHostingSections()
                }
            } else {
                for sec in tab.sections {
                    let secVis = tabVis && session.isVisible(sec.visibleWhen)
                    var ctrlsOut: [[String: Any]] = []
                    for ctrl in sec.controls {
                        let ctrlVis = secVis && session.isVisible(ctrl.visibleWhen) && !session.isControlHiddenBySimpleMode(ctrl.id)
                        let enabled = session.isControlEnabled(ctrl)
                        let val = normalizeControlValue(
                            type: ctrl.type, raw: session.getValue(ctrl.id), builtinAction: ctrl.builtinAction,
                            dataDir: session.dataDir, gameDir: session.gameDir, gameReady: ready
                        )
                        let resolvedChoices = session.resolveChoices(ctrl)
                        let fmt = formatControlValue(
                            type: ctrl.type, value: val, choices: resolvedChoices,
                            unit: ctrl.unit, buttonLabel: ctrl.buttonLabel, uiStrings: ui
                        )
                        ctrlsOut.append([
                            "id": ctrl.id,
                            "type": ctrl.type,
                            "title": ctrl.title,
                            "subtitle": ctrl.subtitle,
                            "visible": ctrlVis,
                            "enabled": enabled,
                            "value": val,
                            "formattedValue": fmt,
                            "choices": resolvedChoices.map { ["value": $0.value, "label": $0.label] },
                            "tabOrder": ctrlVis ? tabOrder : -1,
                            "accessibleLabel": ctrl.title,
                            "accessibleDescription": ctrl.subtitle.isEmpty ? fmt : ctrl.subtitle,
                        ])
                        if ctrlVis { tabOrder += 1 }
                    }
                    sectionsOut.append([
                        "id": sec.id,
                        "title": sec.title,
                        "subtitle": sec.subtitle,
                        "visible": secVis,
                        "collapsible": sec.collapsible,
                        "defaultCollapsed": sec.defaultCollapsed,
                        "controls": ctrlsOut,
                    ])
                }
            }

            tabsOut.append([
                "id": tab.id,
                "title": tab.title,
                "kind": tab.kind,
                "visible": tabVis,
                "restoreDefaults": tab.restoreDefaults,
                "sections": sectionsOut,
            ])
        }

        var homeRowsOut: [[String: Any]] = []
        var homeOrder = 2
        for row in manifest.home.rows {
            let rVis = session.isVisible(row.visibleWhen)
            let rEnabled = session.isVisible(row.enabledWhen)
            homeRowsOut.append([
                "id": row.id,
                "title": row.title,
                "subtitle": row.subtitle,
                "badge": row.badge,
                "icon": row.icon,
                "visible": rVis,
                "enabled": rEnabled,
                "actionKind": row.actionKind,
                "actionTarget": row.actionTarget,
                "tabOrder": rVis ? homeOrder : -1,
                "accessibleLabel": row.title,
                "accessibleDescription": row.subtitle,
            ])
            if rVis { homeOrder += 1 }
        }

        return [
            "schemaVersion": 1,
            "platform": manifest.platform,
            "environment": manifest.environment,
            "theme": theme,
            "product": [
                "id": (manifest.product["id"] as? String) ?? "",
                "name": manifest.productName,
                "eyebrow": manifest.productEyebrow,
                "subtitle": manifest.productSubtitle,
                "version": manifest.productVersion,
            ],
            "navigation": navItems,
            "backButton": [
                "visible": true,
                "label": ManifestLoader.uiText(ui, "ui.nav.back"),
                "accessibleLabel": ManifestLoader.uiText(ui, "ui.nav.back"),
            ],
            "search": [
                "visible": true,
                "placeholder": ManifestLoader.uiText(ui, "ui.search.placeholder"),
                "accessibleLabel": ManifestLoader.uiText(ui, "ui.search.placeholder"),
            ],
            "home": [
                "hero": [
                    "title": manifest.productName,
                    "eyebrow": manifest.productEyebrow,
                    "subtitle": manifest.productSubtitle,
                    "version": manifest.productVersion,
                    "menuLabel": ManifestLoader.uiText(ui, "ui.home.menu"),
                    "tabOrder": 0,
                    "accessibleLabel": "\(manifest.productName) v\(manifest.productVersion)".trimmingCharacters(in: .whitespaces),
                ],
                "updateBar": [
                    "visible": updateVisible,
                    "message": updateMessage,
                ],
                "launchButton": [
                    "title": manifest.home.launchTitle,
                    "subtitle": manifest.home.launchSubtitle,
                    "enabled": launchState == "idle",
                    "state": launchState,
                    "tabOrder": 1,
                    "accessibleLabel": manifest.home.launchTitle,
                    "accessibleDescription": manifest.home.launchSubtitle,
                ],
                "rows": homeRowsOut,
                "gameCopyFooter": [
                    "statusTitle": statusTitle,
                    "statusSubtitle": statusSub,
                    "buttonLabel": ManifestLoader.uiText(ui, "ui.home.choose_game"),
                    "tabOrder": homeOrder,
                    "accessibleLabel": ManifestLoader.uiText(ui, "ui.home.choose_game"),
                    "accessibleDescription": statusSub,
                ],
            ],
            "tabs": tabsOut,
        ]
    }

    #if canImport(AppKit)
    @MainActor
    public static func findAppKitLayoutProblems(in root: NSView, pageId: String) -> [String] {
        var problems: [String] = []
        if root.bounds.width <= 0 || root.bounds.height <= 0 {
            problems.append("\(pageId): root view has zero bounds \(root.bounds.size)")
            return problems
        }

        var leafControls: [(view: NSControl, rect: NSRect)] = []
        var stack: [NSView] = [root]

        func visibleRectInRoot(_ view: NSView) -> NSRect {
            let baseRect: NSRect
            if let sup = view.superview {
                baseRect = sup.convert(view.alignmentRect(forFrame: view.frame), to: root)
            } else {
                baseRect = view.alignmentRect(forFrame: view.bounds)
            }
            var r = baseRect.intersection(root.bounds)
            var cur = view.superview
            while let sup = cur, sup !== root {
                if sup is NSClipView || sup.clipsToBounds {
                    r = r.intersection(sup.convert(sup.bounds, to: root))
                }
                if r.isNull || r.isEmpty { return .zero }
                cur = sup.superview
            }
            return r.isNull ? .zero : r
        }

        func isLeafControl(_ view: NSView) -> NSControl? {
            if let btn = view as? NSButton { return btn }
            if let pop = view as? NSPopUpButton { return pop }
            if let seg = view as? NSSegmentedControl { return seg }
            if let sld = view as? NSSlider { return sld }
            if let sw = view as? NSSwitch { return sw }
            if let col = view as? NSColorWell { return col }
            if let tf = view as? NSTextField {
                if tf.isEditable || !tf.stringValue.isEmpty { return tf }
            }
            return nil
        }

        while let cur = stack.popLast() {
            if cur.isHidden || cur.alphaValue <= 0.01 { continue }
            if let tf = cur as? NSTextField,
               !tf.isEditable,
               !(tf is NSSearchField),
               let cell = tf.cell,
               !tf.stringValue.isEmpty,
               !cell.wraps,
               (cell.lineBreakMode == .byTruncatingHead || cell.lineBreakMode == .byTruncatingTail || cell.lineBreakMode == .byTruncatingMiddle),
               tf.bounds.width > 0 {
                let needed = cell.cellSize(forBounds: NSRect(x: 0, y: 0, width: 10000, height: max(20, tf.bounds.height))).width
                if needed > tf.bounds.width + 16 {
                    problems.append("\(pageId): possible truncated label '\(tf.stringValue)' (\(Int(needed)) > \(Int(tf.bounds.width)))")
                }
            }
            if let leaf = isLeafControl(cur) {
                let vr = visibleRectInRoot(leaf)
                if vr.width > 4 && vr.height > 4 {
                    leafControls.append((view: leaf, rect: vr))
                }
                continue
            }
            for sub in cur.subviews { stack.append(sub) }
        }

        for i in 0..<leafControls.count {
            let a = leafControls[i]
            let ra = a.rect.insetBy(dx: 2, dy: 2)
            if ra.width <= 0 || ra.height <= 0 { continue }
            for j in (i + 1)..<leafControls.count {
                let b = leafControls[j]
                if a.view.isDescendant(of: b.view) || b.view.isDescendant(of: a.view) { continue }
                let rb = b.rect.insetBy(dx: 2, dy: 2)
                if rb.width <= 0 || rb.height <= 0 { continue }
                if ra.intersects(rb) {
                    problems.append("\(pageId): overlapping controls \(type(of: a.view)) and \(type(of: b.view))")
                }
            }
        }
        return problems
    }
    #endif
}
