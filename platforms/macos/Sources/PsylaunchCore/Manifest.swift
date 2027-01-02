import Foundation
#if canImport(CoreFoundation)
import CoreFoundation
#endif

public struct ManifestError: Error, LocalizedError, Equatable {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

/// Helper routines so JSON booleans (NSNumber backed by CFBoolean) are never confused with numbers.
public enum JsonValues {
    public static func isBool(_ value: Any) -> Bool {
        #if canImport(CoreFoundation)
        if let num = value as? NSNumber {
            return CFGetTypeID(num as CFTypeRef) == CFBooleanGetTypeID()
        }
        #endif
        return value is Bool
    }

    public static func asBool(_ value: Any?) -> Bool? {
        guard let value else { return nil }
        if isBool(value), let b = value as? Bool { return b }
        return nil
    }

    public static func asNumber(_ value: Any?) -> Double? {
        guard let value, !isBool(value) else { return nil }
        if let n = value as? NSNumber { return n.doubleValue }
        if let i = value as? Int { return Double(i) }
        if let d = value as? Double { return d }
        return nil
    }

    public static func asInt(_ value: Any?) -> Int? {
        guard let n = asNumber(value) else { return nil }
        return Int(exactly: n.rounded(.towardZero))
    }

    public static func equals(_ lhs: Any?, _ rhs: Any?) -> Bool {
        if lhs == nil && rhs == nil { return true }
        guard let l = lhs, let r = rhs else { return false }
        if l is NSNull && r is NSNull { return true }
        if let lb = asBool(l), let rb = asBool(r) { return lb == rb }
        if isBool(l) || isBool(r) { return false }
        if let ln = asNumber(l), let rn = asNumber(r) { return abs(ln - rn) < 1e-9 }
        if let ls = l as? String, let rs = r as? String { return ls == rs }
        if let ld = l as? [String: Any], let rd = r as? [String: Any] {
            guard ld.count == rd.count else { return false }
            for (k, lv) in ld {
                guard let rv = rd[k], equals(lv, rv) else { return false }
            }
            return true
        }
        if let la = l as? [Any], let ra = r as? [Any] {
            guard la.count == ra.count else { return false }
            for i in 0..<la.count {
                if !equals(la[i], ra[i]) { return false }
            }
            return true
        }
        return false
    }
}

public struct ChoiceOption {
    public let value: Any
    public let label: String
}

public struct ControlSpec {
    public let id: String
    public let type: String
    public let title: String
    public let subtitle: String
    public let keywords: [String]
    public let hasDefault: Bool
    public let defaultValue: Any?
    public let minValue: Double?
    public let maxValue: Double?
    public let step: Double?
    public let choices: [ChoiceOption]
    public let dynamicSource: String?
    public let bind: [String: Any]?
    public let visibleWhen: [String: Any]?
    public let enabledWhen: [String: Any]?
    public let builtinAction: String?
    public let actionId: String?
    public let unit: String
    public let placeholder: String
    public let buttonLabel: String
    public let pickerMode: String
    public let actions: [RebindActionSpec]
    public let presets: [RebindPresetSpec]
    public let bindingControlId: String?
    public let rebindControlId: String?
    public let supportedTypes: [String]
    public let callouts: [String: String]
    public let slotControls: [String: String]
    public let extraHints: [DiagramHintSpec]
    public let linkKey: String?
    public let subtitlePreview: SubtitlePreviewSpec?
    public let detailsPane: Bool
    public let showConflicts: Bool
    public let allowZipDrop: Bool
}

public struct DiagramHintSpec {
    public let template: String
    public let layouts: [String]
    public let visibleWhen: [String: Any]?
    public let vars: [String: String]

    public init(
        template: String,
        layouts: [String] = [],
        visibleWhen: [String: Any]? = nil,
        vars: [String: String] = [:]
    ) {
        self.template = template
        self.layouts = layouts
        self.visibleWhen = visibleWhen
        self.vars = vars
    }
}

public struct SubtitlePreviewSpec {
    public let speaker: String
    public let sample: String
    public let enabledControlId: String
    public let colorControlId: String
    public let colorPresetControlId: String
    public let sizeControlId: String
    public let backgroundControlId: String

    public init(
        speaker: String,
        sample: String,
        enabledControlId: String = "",
        colorControlId: String = "",
        colorPresetControlId: String = "",
        sizeControlId: String = "",
        backgroundControlId: String = ""
    ) {
        self.speaker = speaker
        self.sample = sample
        self.enabledControlId = enabledControlId
        self.colorControlId = colorControlId
        self.colorPresetControlId = colorPresetControlId
        self.sizeControlId = sizeControlId
        self.backgroundControlId = backgroundControlId
    }
}

public struct RebindActionSpec {
    public let id: String
    public let label: String
    public let group: String
    public let allowedDevices: [String]
    public let defaultBindings: [String: String]
    public let allowEmpty: Bool

    public init(
        id: String,
        label: String,
        group: String = "default",
        allowedDevices: [String] = ["keyboard", "mouse", "wheel"],
        defaultBindings: [String: String] = [:],
        allowEmpty: Bool = true
    ) {
        self.id = id
        self.label = label
        self.group = group
        self.allowedDevices = allowedDevices
        self.defaultBindings = defaultBindings
        self.allowEmpty = allowEmpty
    }
}

public struct RebindPresetSpec {
    public let id: String
    public let label: String
    public let bindings: [String: [String: String]]

    public init(id: String, label: String, bindings: [String: [String: String]] = [:]) {
        self.id = id
        self.label = label
        self.bindings = bindings
    }
}

public struct SectionSpec {
    public let id: String
    public let title: String
    public let subtitle: String
    public let visibleWhen: [String: Any]?
    public let controls: [ControlSpec]
    public let collapsible: Bool
    public let defaultCollapsed: Bool

    public init(
        id: String,
        title: String,
        subtitle: String,
        visibleWhen: [String: Any]?,
        controls: [ControlSpec],
        collapsible: Bool = false,
        defaultCollapsed: Bool = false
    ) {
        self.id = id
        self.title = title
        self.subtitle = subtitle
        self.visibleWhen = visibleWhen
        self.controls = controls
        self.collapsible = collapsible
        self.defaultCollapsed = defaultCollapsed
    }
}

public struct TabSpec {
    public let id: String
    public let title: String
    public let kind: String
    public let icon: String
    public let restoreDefaults: Bool
    public let visibleWhen: [String: Any]?
    public let sections: [SectionSpec]
}

public struct HomeRowSpec {
    public let id: String
    public let title: String
    public let subtitle: String
    public let badge: String
    public let icon: String
    public let dynamicBadge: String?
    public let actionKind: String
    public let actionTarget: String
    public let visibleWhen: [String: Any]?
    public let enabledWhen: [String: Any]?
}

public struct HomeSpec {
    public let launchTitle: String
    public let launchSubtitle: String
    public let rows: [HomeRowSpec]
}

public struct HostingSessionFields {
    public let showRoomName: Bool
    public let showVisibility: Bool
    public let showRoomCode: Bool
    public let showPassword: Bool
    public let showPort: Bool
    public let showSaveSlot: Bool
    public let showLanAddress: Bool
    public let defaultPort: Int

    public init(
        showRoomName: Bool = true,
        showVisibility: Bool = true,
        showRoomCode: Bool = true,
        showPassword: Bool = true,
        showPort: Bool = true,
        showSaveSlot: Bool = true,
        showLanAddress: Bool = false,
        defaultPort: Int = 27777
    ) {
        self.showRoomName = showRoomName
        self.showVisibility = showVisibility
        self.showRoomCode = showRoomCode
        self.showPassword = showPassword
        self.showPort = showPort
        self.showSaveSlot = showSaveSlot
        self.showLanAddress = showLanAddress
        self.defaultPort = defaultPort
    }
}

public struct HostingGroupSpec {
    public let id: String
    public let titleKey: String
    public let title: String
    public let useModeTitle: Bool
}

public struct HostingModeSpec {
    public let id: String
    public let name: String
    public let help: String
    public let picksWorld: Bool
    public let worldVisibleWhenRule: String
    public let worldVisibleWhenEquals: Any?
}

public struct HostingWorldSpec {
    public let id: String
    public let name: String
    public let groupKey: String
}

public struct HostingRuleSpec {
    public let key: String
    public let label: String
    public let help: String
    public let groupKey: String
    public let type: String
    public let defaultValue: Any?
    public let minValue: Double?
    public let maxValue: Double?
    public let step: Double?
    public let whole: Bool
    public let choices: [ChoiceOption]
    public let modes: [String]
    public let modeDefaults: [String: Any]
}

public struct HostingSpec {
    public let groups: [HostingGroupSpec]
    public let modes: [HostingModeSpec]
    public let worlds: [HostingWorldSpec]
    public let rules: [HostingRuleSpec]
    public let sessionFields: HostingSessionFields
}

public struct RadialWheelTheme {
    public let sectorBackground: String
    public let sectorAlpha: Double
    public let selectedBackground: String
    public let selectedAlpha: Double
    public let border: String
    public let selectedBorder: String
    public let selectedBorderWidth: Double
    public let icon: String
    public let selectedIcon: String
    public let diameterViewportRatio: Double
    public let minDiameter: Double
    public let maxDiameter: Double
    public let innerRadiusRatio: Double
    public let slotCount: Int
    public let deadzone: Double

    public init(
        sectorBackground: String = "#14161A",
        sectorAlpha: Double = 0.88,
        selectedBackground: String = "#2A2E36",
        selectedAlpha: Double = 0.94,
        border: String = "#3C4048",
        selectedBorder: String = "#FFFFFF",
        selectedBorderWidth: Double = 2.0,
        icon: String = "#F2F2F5",
        selectedIcon: String = "#FFFFFF",
        diameterViewportRatio: Double = 0.58,
        minDiameter: Double = 280.0,
        maxDiameter: Double = 720.0,
        innerRadiusRatio: Double = 0.34,
        slotCount: Int = 8,
        deadzone: Double = 0.5
    ) {
        self.sectorBackground = sectorBackground
        self.sectorAlpha = sectorAlpha
        self.selectedBackground = selectedBackground
        self.selectedAlpha = selectedAlpha
        self.border = border
        self.selectedBorder = selectedBorder
        self.selectedBorderWidth = selectedBorderWidth
        self.icon = icon
        self.selectedIcon = selectedIcon
        self.diameterViewportRatio = diameterViewportRatio
        self.minDiameter = minDiameter
        self.maxDiameter = maxDiameter
        self.innerRadiusRatio = innerRadiusRatio
        self.slotCount = slotCount
        self.deadzone = deadzone
    }

    static func validHex(_ raw: Any?, fallback: String) -> String {
        guard let str = raw as? String else { return fallback }
        let s = str.trimmingCharacters(in: .whitespacesAndNewlines)
        guard s.count == 7, s.first == "#" else { return fallback }
        let hexChars = CharacterSet(charactersIn: "0123456789abcdefABCDEF")
        guard s.dropFirst().unicodeScalars.allSatisfy({ hexChars.contains($0) }) else { return fallback }
        return s.uppercased()
    }

    static func clampedNum(_ raw: Any?, fallback: Double, min lo: Double, max hi: Double) -> Double {
        guard let num = JsonValues.asNumber(raw) else { return fallback }
        return max(lo, min(hi, num))
    }

    public static func load(manifestDir: URL, stdCatalogURL: URL) -> RadialWheelTheme {
        let candidates = [
            manifestDir.appendingPathComponent("theme_tokens.json"),
            manifestDir.appendingPathComponent("core/theme_tokens.json"),
            stdCatalogURL.deletingLastPathComponent().appendingPathComponent("theme_tokens.json"),
        ]
        var rawBlock: [String: Any]? = nil
        for url in candidates where FileManager.default.fileExists(atPath: url.path) {
            if let data = try? Data(contentsOf: url),
               let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
               let rw = obj["radialWheel"] as? [String: Any] {
                rawBlock = rw
                break
            }
        }
        guard let block = rawBlock else { return RadialWheelTheme() }
        let d = RadialWheelTheme()
        let minD = clampedNum(block["minDiameter"], fallback: d.minDiameter, min: 120.0, max: 1200.0)
        let maxD = clampedNum(block["maxDiameter"], fallback: d.maxDiameter, min: minD, max: 2000.0)
        return RadialWheelTheme(
            sectorBackground: validHex(block["sectorBackground"], fallback: d.sectorBackground),
            sectorAlpha: clampedNum(block["sectorAlpha"], fallback: d.sectorAlpha, min: 0.0, max: 1.0),
            selectedBackground: validHex(block["selectedBackground"], fallback: d.selectedBackground),
            selectedAlpha: clampedNum(block["selectedAlpha"], fallback: d.selectedAlpha, min: 0.0, max: 1.0),
            border: validHex(block["border"], fallback: d.border),
            selectedBorder: validHex(block["selectedBorder"], fallback: d.selectedBorder),
            selectedBorderWidth: clampedNum(block["selectedBorderWidth"], fallback: d.selectedBorderWidth, min: 1.0, max: 8.0),
            icon: validHex(block["icon"], fallback: d.icon),
            selectedIcon: validHex(block["selectedIcon"], fallback: d.selectedIcon),
            diameterViewportRatio: clampedNum(block["diameterViewportRatio"], fallback: d.diameterViewportRatio, min: 0.2, max: 0.95),
            minDiameter: minD,
            maxDiameter: maxD,
            innerRadiusRatio: clampedNum(block["innerRadiusRatio"], fallback: d.innerRadiusRatio, min: 0.1, max: 0.75),
            slotCount: Int(clampedNum(block["slotCount"], fallback: Double(d.slotCount), min: 2.0, max: 16.0).rounded()),
            deadzone: clampedNum(block["deadzone"], fallback: d.deadzone, min: 0.1, max: 0.95)
        )
    }
}

public struct ResolvedManifest {
    public let manifestDir: URL
    public let platform: String
    public let environment: String
    public let product: [String: Any]
    public let capabilities: [String: Any]
    public let settingsSchema: [String: Any]
    public let adapter: [String: Any]?
    public let hostingOptions: [String: Any]?
    public let tabs: [TabSpec]
    public let controlsById: [String: ControlSpec]
    public let uiStrings: [String: String]
    public let productName: String
    public let productEyebrow: String
    public let productSubtitle: String
    public let productVersion: String
    public let productIconURL: URL?
    public let editions: [String: String]
    public let home: HomeSpec
    public let hosting: HostingSpec?
    public let controllerPrompts: [ChoiceOption]
    public let productTheme: [String: String]
    public let locale: String
    public let availableLocales: [ChoiceOption]
    public let supportedControllerTypes: [String]
    public let controllerDefaultLayout: String
    public let nintendoConfirmEast: Bool
    public var radialWheelTheme: RadialWheelTheme = RadialWheelTheme()
    public var installerRuntimes: [ChoiceOption] = []

    public func capabilityEnabled(_ name: String) -> Bool {
        if name == "controller_xbox" {
            return capabilityEnabled("controller") && supportedControllerTypes.contains("xbox")
        }
        if name == "controller_playstation" {
            return capabilityEnabled("controller") && supportedControllerTypes.contains("playstation")
        }
        if name == "controller_nintendo" {
            return capabilityEnabled("controller") && supportedControllerTypes.contains("nintendo")
        }
        guard let entry = capabilities[name] as? [String: Any] else { return false }
        return JsonValues.asBool(entry["enabled"]) == true
    }

    private func preparationFlag(_ fieldName: String, actionId: String? = nil) -> Bool {
        let inst = capabilities["installer"] as? [String: Any]
        let recomp = capabilities["recomp"] as? [String: Any]
        let aid = (actionId ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if aid == "prepare_recomp" {
            if let v = JsonValues.asBool(recomp?[fieldName]) { return v }
            return true
        }
        if aid == "prepare_install" {
            if let v = JsonValues.asBool(inst?[fieldName]) { return v }
            if JsonValues.asBool(inst?["enabled"]) != true, let rv = JsonValues.asBool(recomp?[fieldName]) {
                return rv
            }
            return true
        }
        if let v = JsonValues.asBool(inst?[fieldName]) { return v }
        if let rv = JsonValues.asBool(recomp?[fieldName]) { return rv }
        return true
    }

    public func preparationSupportsCancel(actionId: String? = nil) -> Bool {
        preparationFlag("supportsCancel", actionId: actionId)
    }

    public func preparationSupportsHide(actionId: String? = nil) -> Bool {
        preparationFlag("supportsHide", actionId: actionId)
    }

    public func tab(id: String) -> TabSpec? {
        tabs.first { $0.id == id }
    }
}

public enum ManifestLoader {
    private static let relativePathRegex = try! NSRegularExpression(
        pattern: "^(?!/)(?![A-Za-z]:)(?!.*\\\\)(?!.*(?:^|/)\\.\\.(?:/|$))[A-Za-z0-9._/-]+$"
    )

    public static func resolveSafePath(baseDir: URL, relPath: String, fieldName: String) throws -> URL {
        let range = NSRange(location: 0, length: relPath.utf16.count)
        guard !relPath.isEmpty, relativePathRegex.firstMatch(in: relPath, range: range) != nil else {
            throw ManifestError("\(fieldName): path '\(relPath)' must be a safe relative path")
        }
        let root = baseDir.standardizedFileURL.resolvingSymlinksInPath()
        let candidate = root.appendingPathComponent(relPath).standardizedFileURL.resolvingSymlinksInPath()
        let rootPrefix = root.path.hasSuffix("/") ? root.path : root.path + "/"
        guard candidate.path.hasPrefix(rootPrefix) else {
            throw ManifestError("\(fieldName): path '\(relPath)' escapes \(root.path)")
        }
        return candidate
    }

    static func loadJsonObject(url: URL) throws -> [String: Any] {
        do {
            let data = try Data(contentsOf: url)
            guard let obj = try JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                throw ManifestError("\(url.path): root must be an object")
            }
            return obj
        } catch let e as ManifestError {
            throw e
        } catch {
            throw ManifestError("\(url.path): failed to load JSON (\(error.localizedDescription))")
        }
    }

    private static func matchesContext(_ item: [String: Any], platform: String, environment: String) -> Bool {
        if let plats = item["platforms"] as? [String], !plats.contains(platform) {
            return false
        }
        if let envs = item["environments"] as? [String], !envs.contains(environment) {
            return false
        }
        return true
    }

    private static func stringEntry(
        _ key: String,
        strings: [String: Any],
        stdStrings: [String: Any],
        allowStdFallback: Bool
    ) -> (String, [String]) {
        let raw = strings[key] ?? (allowStdFallback ? stdStrings[key] : nil)
        if let s = raw as? String { return (s, []) }
        if let d = raw as? [String: Any] {
            let text = (d["text"] as? String) ?? key
            let kws = (d["keywords"] as? [String])?.filter { !$0.isEmpty } ?? []
            return (text, kws)
        }
        return (key, [])
    }

    public static let localeAutonyms: [String: String] = [
        "en": "English",
        "en-US": "English (US)",
        "en-GB": "English (UK)",
        "de": "Deutsch",
        "de-AT": "Deutsch (Österreich)",
        "de-DE": "Deutsch (Deutschland)",
        "es": "Español",
        "fr": "Français",
        "ja": "日本語",
        "cs": "Čeština",
        "it": "Italiano",
        "pt": "Português",
        "pt-BR": "Português (Brasil)",
        "zh": "中文",
        "ko": "한국어",
        "ru": "Русский",
        "pl": "Polski",
    ]

    public static func detectOSLocale() -> String? {
        if let raw = Locale.preferredLanguages.first, !raw.isEmpty {
            return raw.replacingOccurrences(of: "_", with: "-")
        }
        let id = Locale.current.identifier.replacingOccurrences(of: "_", with: "-")
        return id.isEmpty ? nil : id
    }

    public static func buildLocaleCandidates(requested: String?, osLocale: String?, defaultLocale: String) -> [String] {
        let reqTrim = (requested ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let eff = (!reqTrim.isEmpty && reqTrim.lowercased() != "auto") ? reqTrim : (osLocale ?? defaultLocale)
        let normalized = eff.replacingOccurrences(of: "_", with: "-")
        let parts = normalized.split(separator: "-").map(String.init).filter { !$0.isEmpty }
        var out: [String] = []
        for i in stride(from: parts.count, through: 1, by: -1) {
            let cand = parts.prefix(i).joined(separator: "-")
            if !out.contains(cand) { out.append(cand) }
        }
        if !defaultLocale.isEmpty && !out.contains(defaultLocale) {
            out.append(defaultLocale)
        }
        return out
    }

    private static func mergeStringCatalog(target: inout [String: Any], overlay: [String: Any], base: [String: Any]) {
        for (k, v) in overlay {
            let baseDict = base[k] as? [String: Any]
            let baseKws = (baseDict?["keywords"] as? [Any])?.compactMap { $0 as? String }.filter { !$0.isEmpty } ?? []
            if let s = v as? String, !s.isEmpty {
                if !baseKws.isEmpty {
                    target[k] = ["text": s, "keywords": baseKws]
                } else {
                    target[k] = s
                }
            } else if var d = v as? [String: Any], let txt = d["text"] as? String, !txt.isEmpty {
                var kws = (d["keywords"] as? [Any])?.compactMap { $0 as? String }.filter { !$0.isEmpty } ?? []
                for bkw in baseKws where !kws.contains(bkw) {
                    kws.append(bkw)
                }
                if !kws.isEmpty { d["keywords"] = kws }
                target[k] = d
            }
        }
    }

    public static func load(
        manifestDir: URL,
        platform: String = "macos",
        environment: String = "native",
        stdCatalogURL: URL,
        locale: String? = nil
    ) throws -> ResolvedManifest {
        let root = manifestDir.standardizedFileURL.resolvingSymlinksInPath()
        let launcher = try loadJsonObject(url: root.appendingPathComponent("launcher.json"))
        let stringsRel = (launcher["stringsFile"] as? String) ?? "strings.json"
        let stringsDoc = try loadJsonObject(url: try resolveSafePath(baseDir: root, relPath: stringsRel, fieldName: "stringsFile"))
        let baseStrings = (stringsDoc["strings"] as? [String: Any]) ?? [:]
        var strings = baseStrings

        let defaultLocale = (launcher["defaultLocale"] as? String) ?? (stringsDoc["locale"] as? String) ?? "en"
        var stringsLocales: [String: String] = [:]
        if let rawLoc = launcher["stringsLocales"] as? [String: Any] {
            for (k, v) in rawLoc {
                if let s = v as? String, !s.isEmpty { stringsLocales[k] = s }
            }
        }

        let stdDoc = try loadJsonObject(url: stdCatalogURL)
        let stdControls = (stdDoc["controls"] as? [String: Any]) ?? [:]
        let baseStdStrings = (stdDoc["defaultStrings"] as? [String: Any]) ?? [:]
        var stdStrings = baseStdStrings
        let stdUiStrings = (stdDoc["uiStrings"] as? [String: Any]) ?? [:]
        let stdDynamicChoices = (stdDoc["dynamicChoices"] as? [String: Any]) ?? [:]

        let osLoc = detectOSLocale()
        let candidates = buildLocaleCandidates(requested: locale, osLocale: osLoc, defaultLocale: defaultLocale)
        let coreLocalesDir = stdCatalogURL.deletingLastPathComponent().appendingPathComponent("locales")

        var uiStrings: [String: String] = [:]
        for (k, v) in stdUiStrings {
            if let s = v as? String { uiStrings[k] = s }
        }

        var resolvedLocale = defaultLocale
        for cand in candidates.reversed() {
            if cand.lowercased() == defaultLocale.lowercased() { continue }
            let coreLocURL = coreLocalesDir.appendingPathComponent("\(cand).json")
            if FileManager.default.fileExists(atPath: coreLocURL.path) {
                let coreLocDoc = try loadJsonObject(url: coreLocURL)
                let coreLocStrings = (coreLocDoc["strings"] as? [String: Any]) ?? [:]
                mergeStringCatalog(target: &stdStrings, overlay: coreLocStrings, base: baseStdStrings)
                for (k, v) in coreLocStrings where k.hasPrefix("ui.") {
                    if let txt = v as? String, !txt.isEmpty {
                        uiStrings[k] = txt
                    } else if let d = v as? [String: Any], let txt = d["text"] as? String, !txt.isEmpty {
                        uiStrings[k] = txt
                    }
                }
                resolvedLocale = cand
            }
            if let locRel = stringsLocales.first(where: { $0.key.lowercased() == cand.lowercased() })?.value {
                let locDoc = try loadJsonObject(url: try resolveSafePath(baseDir: root, relPath: locRel, fieldName: "stringsLocales.\(cand)"))
                mergeStringCatalog(target: &strings, overlay: (locDoc["strings"] as? [String: Any]) ?? [:], base: baseStrings)
                resolvedLocale = cand
            }
        }

        for k in strings.keys where k.hasPrefix("ui.") {
            let (txt, _) = stringEntry(k, strings: strings, stdStrings: [:], allowStdFallback: false)
            if !txt.isEmpty { uiStrings[k] = txt }
        }

        var availTags: [String] = [defaultLocale]
        for lk in stringsLocales.keys.sorted() where !availTags.contains(lk) {
            availTags.append(lk)
        }
        if stringsLocales.isEmpty, let files = try? FileManager.default.contentsOfDirectory(at: coreLocalesDir, includingPropertiesForKeys: nil) {
            for f in files.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) where f.pathExtension == "json" {
                let stem = f.deletingPathExtension().lastPathComponent
                if !availTags.contains(stem) { availTags.append(stem) }
            }
        }
        let availableLocales = availTags.map { ChoiceOption(value: $0, label: localeAutonyms[$0] ?? $0) }

        let product = (launcher["product"] as? [String: Any]) ?? [:]
        var productIconURL: URL? = nil
        if let icon = product["icon"] as? String, !icon.isEmpty {
            productIconURL = try resolveSafePath(baseDir: root, relPath: icon, fieldName: "product.icon")
        }
        let productName = (product["nameKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
        let productEyebrow = (product["eyebrowKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
        let productSubtitle = (product["subtitleKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
        let productVersion = (product["version"] as? String) ?? ""

        let capabilities = (launcher["capabilities"] as? [String: Any]) ?? [:]
        var editions: [String: String] = [:]
        if let installerCap = capabilities["installer"] as? [String: Any],
           let rawEds = installerCap["editions"] as? [[String: Any]] {
            for rawEd in rawEds {
                if let id = rawEd["id"] as? String, let lk = rawEd["labelKey"] as? String {
                    editions[id] = stringEntry(lk, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                }
            }
        }

        let settingsSchema = (launcher["settingsSchema"] as? [String: Any]) ?? ["version": 1, "storeFile": "settings.json"]
        let adapter = launcher["adapter"] as? [String: Any]

        let rawHome = (launcher["home"] as? [String: Any]) ?? [:]
        let rawLaunch = (rawHome["launchButton"] as? [String: Any]) ?? [:]
        let launchTitle = (rawLaunch["titleKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
        let launchSubtitle = (rawLaunch["subtitleKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
        var homeRows: [HomeRowSpec] = []
        for rawRow in (rawHome["rows"] as? [[String: Any]]) ?? [] {
            guard matchesContext(rawRow, platform: platform, environment: environment) else { continue }
            let rTitle = stringEntry((rawRow["titleKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
            let rSub = (rawRow["subtitleKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
            let rBadge = (rawRow["badgeKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
            let action = (rawRow["action"] as? [String: Any]) ?? [:]
            homeRows.append(HomeRowSpec(
                id: (rawRow["id"] as? String) ?? "",
                title: rTitle,
                subtitle: rSub,
                badge: rBadge,
                icon: (rawRow["icon"] as? String) ?? "",
                dynamicBadge: rawRow["dynamicBadge"] as? String,
                actionKind: (action["kind"] as? String) ?? "",
                actionTarget: (action["target"] as? String) ?? "",
                visibleWhen: rawRow["visibleWhen"] as? [String: Any],
                enabledWhen: rawRow["enabledWhen"] as? [String: Any]
            ))
        }
        let homeSpec = HomeSpec(launchTitle: launchTitle, launchSubtitle: launchSubtitle, rows: homeRows)

        var hostingOptions: [String: Any]? = nil
        var hostingSpec: HostingSpec? = nil
        if let hostingRel = launcher["hostingOptionsFile"] as? String, !hostingRel.isEmpty {
            let loaded = try loadJsonObject(url: try resolveSafePath(baseDir: root, relPath: hostingRel, fieldName: "hostingOptionsFile"))
            hostingOptions = loaded
            let rawSf = (loaded["sessionFields"] as? [String: Any]) ?? [:]
            let rawPort = JsonValues.asInt(rawSf["defaultPort"])
            let defPort = (rawPort != nil && rawPort! >= 1 && rawPort! <= 65535) ? rawPort! : 27777
            let sf = HostingSessionFields(
                showRoomName: JsonValues.asBool(rawSf["showRoomName"]) ?? true,
                showVisibility: JsonValues.asBool(rawSf["showVisibility"]) ?? true,
                showRoomCode: JsonValues.asBool(rawSf["showRoomCode"]) ?? true,
                showPassword: JsonValues.asBool(rawSf["showPassword"]) ?? true,
                showPort: JsonValues.asBool(rawSf["showPort"]) ?? true,
                showSaveSlot: JsonValues.asBool(rawSf["showSaveSlot"]) ?? true,
                showLanAddress: JsonValues.asBool(rawSf["showLanAddress"]) ?? false,
                defaultPort: defPort
            )
            var hGroups: [HostingGroupSpec] = []
            for g in (loaded["groups"] as? [[String: Any]]) ?? [] {
                let tk = (g["titleKey"] as? String) ?? ""
                let gt = stringEntry(tk, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                hGroups.append(HostingGroupSpec(
                    id: (g["id"] as? String) ?? "",
                    titleKey: tk,
                    title: gt,
                    useModeTitle: JsonValues.asBool(g["useModeTitle"]) == true
                ))
            }
            var hModes: [HostingModeSpec] = []
            for m in (loaded["modes"] as? [[String: Any]]) ?? [] {
                let mn = stringEntry((m["nameKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                let mh = (m["helpKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
                let wvw = (m["worldVisibleWhen"] as? [String: Any]) ?? [:]
                hModes.append(HostingModeSpec(
                    id: (m["id"] as? String) ?? "",
                    name: mn,
                    help: mh,
                    picksWorld: JsonValues.asBool(m["picksWorld"]) == true,
                    worldVisibleWhenRule: (wvw["rule"] as? String) ?? "",
                    worldVisibleWhenEquals: wvw["equals"]
                ))
            }
            var hWorlds: [HostingWorldSpec] = []
            for w in (loaded["worlds"] as? [[String: Any]]) ?? [] {
                let wn = stringEntry((w["nameKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                hWorlds.append(HostingWorldSpec(
                    id: (w["id"] as? String) ?? "",
                    name: wn,
                    groupKey: (w["groupKey"] as? String) ?? ""
                ))
            }
            var hRules: [HostingRuleSpec] = []
            for r in (loaded["rules"] as? [[String: Any]]) ?? [] {
                guard matchesContext(r, platform: platform, environment: environment) else { continue }
                let rl = stringEntry((r["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                let rh = (r["helpKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""
                var rChoices: [ChoiceOption] = []
                for opt in (r["choices"] as? [[String: Any]]) ?? [] {
                    guard matchesContext(opt, platform: platform, environment: environment) else { continue }
                    let ol = stringEntry((opt["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                    rChoices.append(ChoiceOption(value: opt["value"] ?? NSNull(), label: ol))
                }
                let rawMd = (r["modeDefaults"] as? [String: Any]) ?? [:]
                hRules.append(HostingRuleSpec(
                    key: (r["key"] as? String) ?? "",
                    label: rl,
                    help: rh,
                    groupKey: (r["groupKey"] as? String) ?? "",
                    type: (r["type"] as? String) ?? "",
                    defaultValue: r["default"],
                    minValue: JsonValues.asNumber(r["min"]),
                    maxValue: JsonValues.asNumber(r["max"]),
                    step: JsonValues.asNumber(r["step"]),
                    whole: JsonValues.asBool(r["whole"]) == true,
                    choices: rChoices,
                    modes: (r["modes"] as? [String]) ?? [],
                    modeDefaults: rawMd
                ))
            }
            hostingSpec = HostingSpec(groups: hGroups, modes: hModes, worlds: hWorlds, rules: hRules, sessionFields: sf)
        }

        var tabs: [TabSpec] = []
        var controlsById: [String: ControlSpec] = [:]
        for rawTab in (launcher["tabs"] as? [[String: Any]]) ?? [] {
            guard matchesContext(rawTab, platform: platform, environment: environment) else { continue }
            let (tabTitle, _) = stringEntry((rawTab["titleKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false)
            let restoreDefaults = JsonValues.asBool(rawTab["restoreDefaults"]) ?? true

            var sections: [SectionSpec] = []
            for rawSec in (rawTab["sections"] as? [[String: Any]]) ?? [] {
                guard matchesContext(rawSec, platform: platform, environment: environment) else { continue }
                let (secTitle, _) = stringEntry((rawSec["titleKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false)
                let secSubKey = rawSec["subtitleKey"] as? String
                let secSub = secSubKey.map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0 } ?? ""

                var controls: [ControlSpec] = []
                for rawCtrl in (rawSec["controls"] as? [[String: Any]]) ?? [] {
                    let useId = rawCtrl["use"] as? String
                    let allowStd = useId != nil
                    var merged: [String: Any] = [:]
                    if let useId {
                        guard let preset = stdControls[useId] as? [String: Any] else {
                            throw ManifestError("Unknown std.* control: \(useId)")
                        }
                        for (k, v) in preset { merged[k] = v }
                        for (k, v) in rawCtrl { merged[k] = v }
                        merged["type"] = preset["type"]
                    } else {
                        merged = rawCtrl
                    }
                    guard matchesContext(merged, platform: platform, environment: environment) else { continue }

                    let (title, titleKws) = stringEntry((merged["titleKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd)
                    let subKey = merged["subtitleKey"] as? String
                    let (subtitle, subKws) = subKey.map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd) } ?? ("", [])
                    let unitKey = merged["unitKey"] as? String
                    let unit = unitKey.map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd).0 } ?? ""
                    let placeholder = (merged["placeholderKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd).0 } ?? ""
                    let buttonLabel = (merged["buttonLabelKey"] as? String).map { stringEntry($0, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd).0 } ?? ""
                    let ctrlType = (merged["type"] as? String) ?? ""
                    let pickerMode = (merged["pickerMode"] as? String) ?? (ctrlType == "path_picker" ? "directory" : "")

                    var kws = titleKws + subKws + ((merged["keywords"] as? [String])?.filter { !$0.isEmpty } ?? [])
                    var choices: [ChoiceOption] = []
                    let dynSrc = merged["dynamicSource"] as? String
                    var rawChoices = (merged["choices"] as? [[String: Any]]) ?? []
                    let allowChoiceStd: Bool
                    if rawChoices.isEmpty, let dynSrc, let fallbackChoices = stdDynamicChoices[dynSrc] as? [[String: Any]] {
                        rawChoices = fallbackChoices
                        allowChoiceStd = true
                    } else {
                        allowChoiceStd = allowStd
                    }
                    for opt in rawChoices {
                        guard matchesContext(opt, platform: platform, environment: environment) else { continue }
                        let (label, optKws) = stringEntry((opt["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: allowChoiceStd)
                        choices.append(ChoiceOption(value: opt["value"] ?? NSNull(), label: label))
                        kws.append(contentsOf: optKws)
                    }

                    var rebindActions: [RebindActionSpec] = []
                    for rawAct in (merged["actions"] as? [[String: Any]]) ?? [] {
                        guard let aid = rawAct["id"] as? String, !aid.isEmpty else { continue }
                        let (actLabel, actKws) = stringEntry((rawAct["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd)
                        kws.append(contentsOf: actKws)
                        let devs = (rawAct["allowedDevices"] as? [String]) ?? ["keyboard", "mouse", "wheel"]
                        var defMap: [String: String] = [:]
                        if let rawDefB = rawAct["defaultBindings"] as? [String: Any] {
                            for (dk, dv) in rawDefB {
                                if let s = dv as? String, !s.isEmpty {
                                    defMap[dk == "gamepad" ? "gamepad" : "keyboard"] = s
                                }
                            }
                        }
                        rebindActions.append(RebindActionSpec(
                            id: aid,
                            label: actLabel,
                            group: (rawAct["group"] as? String) ?? "default",
                            allowedDevices: devs,
                            defaultBindings: defMap,
                            allowEmpty: JsonValues.asBool(rawAct["allowEmpty"]) ?? true
                        ))
                    }
                    var rebindPresets: [RebindPresetSpec] = []
                    for rawPre in (merged["presets"] as? [[String: Any]]) ?? [] {
                        guard let pid = rawPre["id"] as? String, !pid.isEmpty else { continue }
                        let preLabel = stringEntry((rawPre["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd).0
                        var preBindings: [String: [String: String]] = [:]
                        if let rawPb = rawPre["bindings"] as? [String: Any] {
                            for (aid, bval) in rawPb {
                                if let s = bval as? String, !s.isEmpty {
                                    preBindings[aid] = [s.hasPrefix("Gamepad") ? "gamepad" : "keyboard": s]
                                } else if let d = bval as? [String: Any] {
                                    var slots: [String: String] = [:]
                                    for (sk, sv) in d {
                                        if let s = sv as? String, !s.isEmpty {
                                            slots[sk == "gamepad" ? "gamepad" : "keyboard"] = s
                                        }
                                    }
                                    if !slots.isEmpty { preBindings[aid] = slots }
                                }
                            }
                        }
                        rebindPresets.append(RebindPresetSpec(id: pid, label: preLabel, bindings: preBindings))
                    }

                    var callouts: [String: String] = [:]
                    if let rawCallouts = merged["callouts"] as? [String: String] {
                        for (ck, cv) in rawCallouts {
                            let (cval, ckws) = stringEntry(cv, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd)
                            kws.append(contentsOf: ckws)
                            callouts[ck] = cval
                        }
                    }

                    var slotControls: [String: String] = [:]
                    if let rawSlotControls = merged["slotControls"] as? [String: Any] {
                        for (sk, sv) in rawSlotControls {
                            if let refId = sv as? String, !refId.isEmpty {
                                slotControls[sk] = refId
                            }
                        }
                    }

                    var extraHints: [DiagramHintSpec] = []
                    if let rawExtraHints = merged["extraHints"] as? [Any] {
                        for item in rawExtraHints {
                            guard let rawHint = item as? [String: Any] else { continue }
                            let tmplKey = (rawHint["templateKey"] as? String) ?? ""
                            let (tmplTxt, _) = stringEntry(tmplKey, strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd)
                            let layouts = ((rawHint["layouts"] as? [Any]) ?? []).compactMap {
                                let s = String(describing: $0).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                                return ["xbox", "playstation", "nintendo"].contains(s) ? s : nil
                            }
                            var hVars: [String: String] = [:]
                            if let rawVars = rawHint["vars"] as? [String: Any] {
                                for (vk, vv) in rawVars {
                                    if let vref = vv as? String, !vref.isEmpty {
                                        hVars[vk] = vref
                                    }
                                }
                            }
                            extraHints.append(DiagramHintSpec(
                                template: tmplTxt,
                                layouts: layouts,
                                visibleWhen: rawHint["visibleWhen"] as? [String: Any],
                                vars: hVars
                            ))
                        }
                    }

                    var resolvedBind: [String: Any]? = nil
                    if let bbp = merged["bindByPlatform"] as? [String: Any],
                       let platBind = bbp[platform] as? [String: Any] {
                        resolvedBind = platBind
                    } else if let rawBind = merged["bind"] as? [String: Any] {
                        resolvedBind = rawBind
                    }

                    var subPreview: SubtitlePreviewSpec? = nil
                    if let rawSp = merged["subtitlePreview"] as? [String: Any] {
                        let speakerTxt = stringEntry((rawSp["speakerKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                        let sampleTxt = stringEntry((rawSp["sampleKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                        subPreview = SubtitlePreviewSpec(
                            speaker: speakerTxt,
                            sample: sampleTxt,
                            enabledControlId: (rawSp["enabledControlId"] as? String) ?? "",
                            colorControlId: (rawSp["colorControlId"] as? String) ?? "",
                            colorPresetControlId: (rawSp["colorPresetControlId"] as? String) ?? "",
                            sizeControlId: (rawSp["sizeControlId"] as? String) ?? "",
                            backgroundControlId: (rawSp["backgroundControlId"] as? String) ?? ""
                        )
                    }

                    let rawLinkKey = merged["linkKey"] as? String
                    let linkKey = (rawLinkKey != nil && !rawLinkKey!.isEmpty) ? rawLinkKey : nil

                    let hasDefault = merged.keys.contains("default")
                    let spec = ControlSpec(
                        id: (merged["id"] as? String) ?? "",
                        type: ctrlType,
                        title: title,
                        subtitle: subtitle,
                        keywords: kws,
                        hasDefault: hasDefault,
                        defaultValue: hasDefault ? merged["default"] : nil,
                        minValue: JsonValues.asNumber(merged["min"]),
                        maxValue: JsonValues.asNumber(merged["max"]),
                        step: JsonValues.asNumber(merged["step"]),
                        choices: choices,
                        dynamicSource: dynSrc,
                        bind: resolvedBind,
                        visibleWhen: merged["visibleWhen"] as? [String: Any],
                        enabledWhen: merged["enabledWhen"] as? [String: Any],
                        builtinAction: merged["builtinAction"] as? String,
                        actionId: merged["actionId"] as? String,
                        unit: unit,
                        placeholder: placeholder,
                        buttonLabel: buttonLabel,
                        pickerMode: pickerMode,
                        actions: rebindActions,
                        presets: rebindPresets,
                        bindingControlId: merged["bindingControlId"] as? String,
                        rebindControlId: merged["rebindControlId"] as? String,
                        supportedTypes: ((merged["supportedTypes"] as? [Any]) ?? []).compactMap {
                            let s = String(describing: $0).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                            return ["xbox", "playstation", "nintendo"].contains(s) ? s : nil
                        },
                        callouts: callouts,
                        slotControls: slotControls,
                        extraHints: extraHints,
                        linkKey: linkKey,
                        subtitlePreview: subPreview,
                        detailsPane: (merged["detailsPane"] as? Bool) == true,
                        showConflicts: (merged["showConflicts"] as? Bool) == true,
                        allowZipDrop: (merged["allowZipDrop"] as? Bool) == true
                    )
                    controls.append(spec)
                    controlsById[spec.id] = spec
                }

                let isCollapsible = (rawSec["collapsible"] as? Bool) == true
                let isDefaultCollapsed = isCollapsible && ((rawSec["defaultCollapsed"] as? Bool) == true)
                sections.append(SectionSpec(
                    id: (rawSec["id"] as? String) ?? "",
                    title: secTitle,
                    subtitle: secSub,
                    visibleWhen: rawSec["visibleWhen"] as? [String: Any],
                    controls: controls,
                    collapsible: isCollapsible,
                    defaultCollapsed: isDefaultCollapsed
                ))
            }

            tabs.append(TabSpec(
                id: (rawTab["id"] as? String) ?? "",
                title: tabTitle,
                kind: (rawTab["kind"] as? String) ?? "settings",
                icon: (rawTab["icon"] as? String) ?? "",
                restoreDefaults: restoreDefaults,
                visibleWhen: rawTab["visibleWhen"] as? [String: Any],
                sections: sections
            ))
        }

        var controllerPrompts: [ChoiceOption] = []
        if let rawPrompts = capabilities["controllerPrompts"] as? [[String: Any]] {
            for opt in rawPrompts {
                guard matchesContext(opt, platform: platform, environment: environment) else { continue }
                let lbl: String
                if let lk = opt["labelKey"] as? String, !lk.isEmpty {
                    lbl = stringEntry(lk, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                } else {
                    lbl = (opt["label"] as? String) ?? String(describing: opt["value"] ?? "")
                }
                controllerPrompts.append(ChoiceOption(value: opt["value"] ?? NSNull(), label: lbl))
            }
        }

        let controllerCap = (capabilities["controller"] as? [String: Any]) ?? [:]
        var supportedControllerTypes: [String] = []
        if let rawSupported = controllerCap["supportedTypes"] as? [Any], !rawSupported.isEmpty {
            for item in rawSupported {
                let s = String(describing: item).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                if ["xbox", "playstation", "nintendo"].contains(s) && !supportedControllerTypes.contains(s) {
                    supportedControllerTypes.append(s)
                }
            }
        } else {
            for opt in controllerPrompts {
                let s = String(describing: opt.value).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                if ["xbox", "playstation", "nintendo"].contains(s) && !supportedControllerTypes.contains(s) {
                    supportedControllerTypes.append(s)
                }
            }
        }
        if supportedControllerTypes.isEmpty {
            supportedControllerTypes = ["xbox", "playstation"]
        }
        let rawDefLayout = ((controllerCap["defaultLayout"] as? String) ?? "auto").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let controllerDefaultLayout = ["auto", "xbox", "playstation", "nintendo"].contains(rawDefLayout) ? rawDefLayout : "auto"
        let nintendoConfirmEast = ((controllerCap["nintendoConfirmStyle"] as? String) ?? "east").trimmingCharacters(in: .whitespacesAndNewlines).lowercased() != "south"

        let installerCap = (capabilities["installer"] as? [String: Any]) ?? [:]
        var installerRuntimes: [ChoiceOption] = []
        if let rawRuntimes = installerCap["runtimes"] as? [[String: Any]] {
            for rt in rawRuntimes {
                guard matchesContext(rt, platform: platform, environment: environment) else { continue }
                let rtId = ((rt["id"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                guard !rtId.isEmpty else { continue }
                let lbl: String
                if let lk = rt["labelKey"] as? String, !lk.isEmpty {
                    lbl = stringEntry(lk, strings: strings, stdStrings: stdStrings, allowStdFallback: false).0
                } else {
                    lbl = rtId
                }
                installerRuntimes.append(ChoiceOption(value: rtId, label: lbl))
            }
        }

        var productTheme: [String: String] = [:]
        if let rawTheme = product["theme"] as? [String: String] {
            productTheme = rawTheme
        }

        return ResolvedManifest(
            manifestDir: root,
            platform: platform,
            environment: environment,
            product: product,
            capabilities: capabilities,
            settingsSchema: settingsSchema,
            adapter: adapter,
            hostingOptions: hostingOptions,
            tabs: tabs,
            controlsById: controlsById,
            uiStrings: uiStrings,
            productName: productName,
            productEyebrow: productEyebrow,
            productSubtitle: productSubtitle,
            productVersion: productVersion,
            productIconURL: productIconURL,
            editions: editions,
            home: homeSpec,
            hosting: hostingSpec,
            controllerPrompts: controllerPrompts,
            productTheme: productTheme,
            locale: resolvedLocale,
            availableLocales: availableLocales,
            supportedControllerTypes: supportedControllerTypes,
            controllerDefaultLayout: controllerDefaultLayout,
            nintendoConfirmEast: nintendoConfirmEast,
            radialWheelTheme: RadialWheelTheme.load(manifestDir: root, stdCatalogURL: stdCatalogURL),
            installerRuntimes: installerRuntimes
        )
    }

    public static func uiText(_ uiStrings: [String: String], _ key: String, _ params: [String: String] = [:]) -> String {
        guard var text = uiStrings[key] else {
            preconditionFailure("Missing uiString: \(key)")
        }
        for (k, v) in params {
            text = text.replacingOccurrences(of: "{\(k)}", with: v)
        }
        return text
    }

    public static func evaluatePredicate(
        _ pred: [String: Any]?,
        getSetting: (String) -> Any?,
        getCapability: (String) -> Bool
    ) -> Bool {
        guard let pred else { return true }
        if let settingKey = pred["setting"] as? String {
            let actual = getSetting(settingKey)
            if let eq = pred["equals"], !JsonValues.equals(actual, eq) { return false }
            if let neq = pred["notEquals"], JsonValues.equals(actual, neq) { return false }
            if let list = pred["in"] as? [Any], !list.contains(where: { JsonValues.equals(actual, $0) }) { return false }
            return true
        }
        if let capKey = pred["capability"] as? String {
            let want = JsonValues.asBool(pred["equals"]) ?? false
            return getCapability(capKey) == want
        }
        if let allList = pred["all"] as? [[String: Any]] {
            return allList.allSatisfy { evaluatePredicate($0, getSetting: getSetting, getCapability: getCapability) }
        }
        if let anyList = pred["any"] as? [[String: Any]] {
            return anyList.contains { evaluatePredicate($0, getSetting: getSetting, getCapability: getCapability) }
        }
        return true
    }
}
