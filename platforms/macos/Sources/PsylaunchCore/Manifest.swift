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
}

public struct SectionSpec {
    public let id: String
    public let title: String
    public let subtitle: String
    public let visibleWhen: [String: Any]?
    public let controls: [ControlSpec]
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

    public func capabilityEnabled(_ name: String) -> Bool {
        guard let entry = capabilities[name] as? [String: Any] else { return false }
        return JsonValues.asBool(entry["enabled"]) == true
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

    public static func load(
        manifestDir: URL,
        platform: String = "macos",
        environment: String = "native",
        stdCatalogURL: URL
    ) throws -> ResolvedManifest {
        let root = manifestDir.standardizedFileURL.resolvingSymlinksInPath()
        let launcher = try loadJsonObject(url: root.appendingPathComponent("launcher.json"))
        let stringsRel = (launcher["stringsFile"] as? String) ?? "strings.json"
        let stringsDoc = try loadJsonObject(url: try resolveSafePath(baseDir: root, relPath: stringsRel, fieldName: "stringsFile"))
        let strings = (stringsDoc["strings"] as? [String: Any]) ?? [:]

        let stdDoc = try loadJsonObject(url: stdCatalogURL)
        let stdControls = (stdDoc["controls"] as? [String: Any]) ?? [:]
        let stdStrings = (stdDoc["defaultStrings"] as? [String: Any]) ?? [:]

        let product = (launcher["product"] as? [String: Any]) ?? [:]
        if let icon = product["icon"] as? String, !icon.isEmpty {
            _ = try resolveSafePath(baseDir: root, relPath: icon, fieldName: "product.icon")
        }
        let capabilities = (launcher["capabilities"] as? [String: Any]) ?? [:]
        let settingsSchema = (launcher["settingsSchema"] as? [String: Any]) ?? ["version": 1, "storeFile": "settings.json"]
        let adapter = launcher["adapter"] as? [String: Any]
        var hostingOptions: [String: Any]? = nil
        if let hostingRel = launcher["hostingOptionsFile"] as? String, !hostingRel.isEmpty {
            hostingOptions = try loadJsonObject(url: try resolveSafePath(baseDir: root, relPath: hostingRel, fieldName: "hostingOptionsFile"))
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

                    var kws = titleKws + subKws + ((merged["keywords"] as? [String])?.filter { !$0.isEmpty } ?? [])
                    var choices: [ChoiceOption] = []
                    for opt in (merged["choices"] as? [[String: Any]]) ?? [] {
                        guard matchesContext(opt, platform: platform, environment: environment) else { continue }
                        let (label, optKws) = stringEntry((opt["labelKey"] as? String) ?? "", strings: strings, stdStrings: stdStrings, allowStdFallback: allowStd)
                        choices.append(ChoiceOption(value: opt["value"] ?? NSNull(), label: label))
                        kws.append(contentsOf: optKws)
                    }

                    let hasDefault = merged.keys.contains("default")
                    let spec = ControlSpec(
                        id: (merged["id"] as? String) ?? "",
                        type: (merged["type"] as? String) ?? "",
                        title: title,
                        subtitle: subtitle,
                        keywords: kws,
                        hasDefault: hasDefault,
                        defaultValue: hasDefault ? merged["default"] : nil,
                        minValue: JsonValues.asNumber(merged["min"]),
                        maxValue: JsonValues.asNumber(merged["max"]),
                        step: JsonValues.asNumber(merged["step"]),
                        choices: choices,
                        dynamicSource: merged["dynamicSource"] as? String,
                        bind: merged["bind"] as? [String: Any],
                        visibleWhen: merged["visibleWhen"] as? [String: Any],
                        enabledWhen: merged["enabledWhen"] as? [String: Any],
                        builtinAction: merged["builtinAction"] as? String,
                        actionId: merged["actionId"] as? String,
                        unit: unit
                    )
                    controls.append(spec)
                    controlsById[spec.id] = spec
                }

                sections.append(SectionSpec(
                    id: (rawSec["id"] as? String) ?? "",
                    title: secTitle,
                    subtitle: secSub,
                    visibleWhen: rawSec["visibleWhen"] as? [String: Any],
                    controls: controls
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
            controlsById: controlsById
        )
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
