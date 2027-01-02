import Foundation
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif
#if canImport(CoreGraphics)
import CoreGraphics
#endif
#if canImport(AppKit)
import AppKit
#endif

public enum AtomicFiles {
    public static func writeText(_ text: String, to url: URL) throws {
        let dir = url.deletingLastPathComponent()
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let data = Data(text.utf8)
        let tmp = dir.appendingPathComponent(".\(url.lastPathComponent).\(UUID().uuidString).tmp")
        try data.write(to: tmp, options: .atomic)
        if FileManager.default.fileExists(atPath: url.path) {
            _ = try FileManager.default.replaceItemAt(url, withItemAt: tmp)
        } else {
            try FileManager.default.moveItem(at: tmp, to: url)
        }
    }
}

public enum CanonicalFormat {
    public static func formatNumber(_ value: Double) -> String {
        let num = value == 0.0 ? 0.0 : value
        if num.isFinite && num.rounded(.towardZero) == num && abs(num) < 1e15 {
            return String(Int64(num))
        }
        return String(format: "%.15g", locale: Locale(identifier: "en_US_POSIX"), num)
    }

    public static func mapKey(_ value: Any) -> String? {
        if let b = JsonValues.asBool(value) { return b ? "true" : "false" }
        if value is NSNull { return "null" }
        if let s = value as? String { return s }
        if let n = JsonValues.asNumber(value) { return formatNumber(n) }
        return nil
    }

    public static func splitIniValueAndComment(_ afterEq: String) -> (value: String, commentSuffix: String) {
        let chars = Array(afterEq)
        var inQuotes = false
        for idx in chars.indices {
            let ch = chars[idx]
            if ch == "\"" && (idx == 0 || chars[idx - 1] != "\\") {
                inQuotes.toggle()
            } else if !inQuotes && idx > 0 && (ch == ";" || ch == "#") && (chars[idx - 1] == " " || chars[idx - 1] == "\t") {
                var ws = idx - 1
                while ws > 0 && (chars[ws - 1] == " " || chars[ws - 1] == "\t") {
                    ws -= 1
                }
                let val = String(chars[..<ws]).trimmingCharacters(in: .whitespaces)
                let suffix = String(chars[ws...])
                return (val, suffix)
            }
        }
        return (afterEq.trimmingCharacters(in: .whitespaces), "")
    }
}

public final class JsonStoreDriver {
    public let url: URL
    public let targetVersion: Int
    public let migrations: [[String: Any]]
    public let recoverCorrupt: Bool
    public private(set) var recoveredFromCorruption: Bool = false
    public private(set) var corruptBackupURL: URL? = nil
    public private(set) var data: [String: Any]
    private var ephemeral: [String: Any] = [:]

    public init(url: URL, targetVersion: Int = 1, migrations: [[String: Any]] = [], recoverCorrupt: Bool = false) throws {
        self.url = url
        self.targetVersion = max(1, targetVersion)
        self.migrations = migrations
        self.recoverCorrupt = recoverCorrupt
        self.data = ["schemaVersion": max(1, targetVersion)]
        try load()
    }

    private func backupAndRecover() throws {
        let fm = FileManager.default
        let fmt = DateFormatter()
        fmt.locale = Locale(identifier: "en_US_POSIX")
        fmt.timeZone = TimeZone(secondsFromGMT: 0)
        fmt.dateFormat = "yyyyMMdd'T'HHmmss'Z'"
        let stamp = fmt.string(from: Date())
        let dir = url.deletingLastPathComponent()
        var backup = dir.appendingPathComponent("\(url.lastPathComponent).corrupt-\(stamp).bak")
        var idx = 1
        while fm.fileExists(atPath: backup.path) {
            backup = dir.appendingPathComponent("\(url.lastPathComponent).corrupt-\(stamp)-\(idx).bak")
            idx += 1
        }
        do {
            try fm.moveItem(at: url, to: backup)
        } catch {
            try fm.copyItem(at: url, to: backup)
        }
        data = ["schemaVersion": targetVersion]
        recoveredFromCorruption = true
        corruptBackupURL = backup
        try save()
    }

    private static func parseSchemaVersion(_ input: [String: Any]) throws -> Int {
        guard let raw = input["schemaVersion"] else { return 1 }
        guard let num = JsonValues.asNumber(raw), num.isFinite, num.rounded(.towardZero) == num, num >= 1 else {
            throw ManifestError("Settings store schemaVersion must be an integer >= 1")
        }
        return Int(num)
    }

    public static func applyMigrations(
        _ input: [String: Any],
        targetVersion: Int,
        migrations: [[String: Any]]
    ) throws -> [String: Any] {
        var out = input
        var cur = try parseSchemaVersion(out)
        if cur > targetVersion {
            throw ManifestError("Settings store schemaVersion \(cur) is newer than supported version \(targetVersion)")
        }
        var bySrc: [Int: [String: Any]] = [:]
        for mig in migrations {
            if let rawFrom = mig["fromVersion"], !JsonValues.isBool(rawFrom), let src = JsonValues.asInt(rawFrom) {
                bySrc[src] = mig
            }
        }
        var seen = Set<Int>()
        while cur < targetVersion, let mig = bySrc[cur], seen.insert(cur).inserted {
            for op in (mig["operations"] as? [[String: Any]]) ?? [] {
                guard let kind = op["op"] as? String else { continue }
                switch kind {
                case "renameKey":
                    if let srcK = op["from"] as? String, let dstK = op["to"] as? String, let val = out.removeValue(forKey: srcK) {
                        out[dstK] = val
                    }
                case "setDefault":
                    if let key = op["key"] as? String, out[key] == nil, let val = op["value"] {
                        out[key] = val
                    }
                case "deleteKey":
                    if let key = op["key"] as? String {
                        out.removeValue(forKey: key)
                    }
                case "mapValues":
                    if let key = op["key"] as? String,
                       let mapping = op["mapping"] as? [String: Any],
                       let curVal = out[key],
                       let lookup = CanonicalFormat.mapKey(curVal),
                       let mapped = mapping[lookup] {
                        out[key] = mapped
                    }
                default:
                    break
                }
            }
            cur = JsonValues.asInt(mig["toVersion"]) ?? targetVersion
        }
        guard cur == targetVersion else {
            throw ManifestError("Incomplete migration from schemaVersion \(cur) to \(targetVersion)")
        }
        out["schemaVersion"] = targetVersion
        return out
    }

    public func load() throws {
        guard FileManager.default.fileExists(atPath: url.path) else {
            data = ["schemaVersion": targetVersion]
            return
        }
        let raw = try Data(contentsOf: url)
        let obj: [String: Any]
        do {
            guard let parsed = try JSONSerialization.jsonObject(with: raw) as? [String: Any] else {
                if recoverCorrupt {
                    try backupAndRecover()
                    return
                }
                throw ManifestError("\(url.path): settings store root must be a JSON object")
            }
            obj = parsed
        } catch {
            if recoverCorrupt && !(error is ManifestError) {
                try backupAndRecover()
                return
            }
            throw error
        }
        let origVersion: Int
        do {
            origVersion = try Self.parseSchemaVersion(obj)
        } catch {
            if recoverCorrupt {
                try backupAndRecover()
                return
            }
            throw error
        }
        data = try Self.applyMigrations(obj, targetVersion: targetVersion, migrations: migrations)
        if origVersion < targetVersion {
            try save()
        }
    }

    public func get(_ key: String, fallback: Any? = nil) -> Any? {
        if let v = ephemeral[key] { return v }
        if let v = data[key] { return v }
        return fallback
    }

    public func set(_ key: String, value: Any?, ephemeral isEphemeral: Bool = false) {
        if isEphemeral {
            if let value { ephemeral[key] = value } else { ephemeral.removeValue(forKey: key) }
            data.removeValue(forKey: key)
        } else {
            ephemeral.removeValue(forKey: key)
            if let value { data[key] = value } else { data.removeValue(forKey: key) }
        }
    }

    public func save() throws {
        var payload: [String: Any] = ["schemaVersion": targetVersion]
        for (k, v) in data where k != "schemaVersion" {
            payload[k] = v
        }
        let opts: JSONSerialization.WritingOptions = [.prettyPrinted, .sortedKeys]
        let encoded = try JSONSerialization.data(withJSONObject: payload, options: opts)
        let text = String(decoding: encoded, as: UTF8.self) + "\n"
        try AtomicFiles.writeText(text, to: url)
    }
}

public final class IniDriver {
    public let url: URL
    private var lines: [String] = []
    private var newline: String = "\n"
    private var trailingNewline: Bool = true
    private var modDate: Date?

    public init(url: URL) throws {
        self.url = url
        try load()
    }

    public func load() throws {
        guard FileManager.default.fileExists(atPath: url.path) else {
            lines = []
            newline = "\n"
            trailingNewline = true
            modDate = nil
            return
        }
        let attrs = try FileManager.default.attributesOfItem(atPath: url.path)
        let data = try Data(contentsOf: url)
        var raw = String(decoding: data, as: UTF8.self)
        if raw.hasPrefix("\u{FEFF}") {
            raw.removeFirst()
        }
        modDate = attrs[.modificationDate] as? Date
        newline = raw.contains("\r\n") ? "\r\n" : "\n"
        var normalized = raw.replacingOccurrences(of: "\r\n", with: "\n")
        trailingNewline = normalized.hasSuffix("\n")
        if trailingNewline { normalized.removeLast() }
        if !normalized.isEmpty || !raw.isEmpty {
            lines = normalized.components(separatedBy: "\n")
        } else {
            lines = []
        }
    }

    public func reloadIfModified() throws -> Bool {
        guard FileManager.default.fileExists(atPath: url.path) else {
            if modDate != nil { try load(); return true }
            return false
        }
        let attrs = try FileManager.default.attributesOfItem(atPath: url.path)
        let current = attrs[.modificationDate] as? Date
        if current != modDate {
            try load()
            return true
        }
        return false
    }

    private func findLine(section: String, key: String) -> (index: Int?, sectionEnd: Int, sectionFound: Bool) {
        var inSection = section.isEmpty
        var sectionFound = inSection
        var sectionEnd = lines.count
        for (idx, line) in lines.enumerated() {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("[") && trimmed.hasSuffix("]") {
                if inSection {
                    sectionEnd = idx
                    return (nil, sectionEnd, true)
                }
                let start = trimmed.index(after: trimmed.startIndex)
                let end = trimmed.index(before: trimmed.endIndex)
                let name = trimmed[start..<end].trimmingCharacters(in: .whitespaces)
                inSection = name.caseInsensitiveCompare(section) == .orderedSame
                if inSection { sectionFound = true }
                continue
            }
            if !inSection || trimmed.isEmpty || trimmed.hasPrefix(";") || trimmed.hasPrefix("#") {
                continue
            }
            guard let eq = line.firstIndex(of: "=") else { continue }
            let k = line[..<eq].trimmingCharacters(in: .whitespaces)
            if k.caseInsensitiveCompare(key) == .orderedSame {
                return (idx, sectionEnd, true)
            }
        }
        return (nil, sectionEnd, sectionFound)
    }

    public func getRaw(section: String, key: String) -> String? {
        guard let idx = findLine(section: section, key: key).index else { return nil }
        let line = lines[idx]
        guard let eq = line.firstIndex(of: "=") else { return nil }
        return CanonicalFormat.splitIniValueAndComment(String(line[line.index(after: eq)...])).value
    }

    public func setRaw(section: String, key: String, value: String) {
        let found = findLine(section: section, key: key)
        let entry = "\(key)=\(value)"
        if let idx = found.index {
            let line = lines[idx]
            let comment: String
            if let eq = line.firstIndex(of: "=") {
                comment = CanonicalFormat.splitIniValueAndComment(String(line[line.index(after: eq)...])).commentSuffix
            } else {
                comment = ""
            }
            lines[idx] = "\(entry)\(comment)"
            return
        }
        if !found.sectionFound && !section.isEmpty {
            if let last = lines.last, !last.trimmingCharacters(in: .whitespaces).isEmpty {
                lines.append("")
            }
            lines.append("[\(section)]")
            lines.append(entry)
            return
        }
        var insertAt = found.sectionEnd
        while insertAt > 0 && lines[insertAt - 1].trimmingCharacters(in: .whitespaces).isEmpty {
            insertAt -= 1
        }
        lines.insert(entry, at: insertAt)
    }

    public static func formatValue(_ value: Any?, format: String, scale: Double = 1.0, invert: Bool = false) -> String {
        switch format {
        case "bool_01":
            var b = JsonValues.asBool(value) == true
            if invert { b.toggle() }
            return b ? "1" : "0"
        case "bool_true_false":
            var b = JsonValues.asBool(value) == true
            if invert { b.toggle() }
            return b ? "true" : "false"
        case "int":
            return String(Int(JsonValues.asNumber(value) ?? 0))
        case "float":
            return CanonicalFormat.formatNumber(JsonValues.asNumber(value) ?? 0)
        case "scaled_int":
            let num = JsonValues.asNumber(value) ?? 0
            return String(Int64((num * scale).rounded(.toNearestOrEven)))
        case "scaled_float":
            let num = JsonValues.asNumber(value) ?? 0
            return CanonicalFormat.formatNumber(num * scale)
        default:
            return value.map { String(describing: $0) } ?? ""
        }
    }

    public func getTyped(section: String, key: String, format: String, scale: Double = 1.0, fallback: Any? = nil, invert: Bool = false) -> Any? {
        guard let raw = getRaw(section: section, key: key) else { return fallback }
        switch format {
        case "bool_01", "bool_true_false":
            switch raw.lowercased() {
            case "1", "true", "yes": return invert ? false : true
            case "0", "false", "no": return invert ? true : false
            default: return fallback
            }
        case "int":
            guard let d = Double(raw) else { return fallback }
            return Int(d)
        case "float":
            return Double(raw) ?? fallback
        case "scaled_int", "scaled_float":
            guard scale != 0, let d = Double(raw) else { return fallback }
            return d / scale
        default:
            return raw
        }
    }

    public func setTyped(section: String, key: String, value: Any?, format: String, scale: Double = 1.0, invert: Bool = false) {
        setRaw(section: section, key: key, value: Self.formatValue(value, format: format, scale: scale, invert: invert))
    }

    public func render() -> String {
        var text = lines.joined(separator: newline)
        if trailingNewline && (!lines.isEmpty || !text.isEmpty) {
            text += newline
        }
        return text
    }

    public func save() throws {
        try AtomicFiles.writeText(render(), to: url)
        let attrs = try? FileManager.default.attributesOfItem(atPath: url.path)
        modDate = attrs?[.modificationDate] as? Date
    }
}

public final class LauncherState {
    public static let maxKnownInstalls = 16
    public let url: URL
    public private(set) var gameDir: String = ""
    public private(set) var appearance: String = "system"
    public private(set) var language: String = "auto"
    public private(set) var updateChannel: String = "stable"
    public private(set) var checkUpdatesOnStart: Bool = true
    public private(set) var lastUpdateCheckUtc: String = ""
    public private(set) var dismissedUpdateTag: String = ""
    public private(set) var updateEtag: String = ""
    public private(set) var updateRateLimitResetUtc: String = ""
    public private(set) var knownInstalls: [[String: String]] = []
    public private(set) var preferredRuntime: String = ""
    public private(set) var legacyConfigImported: Bool = false

    public static func defaultUpdateChannel(productVersion: String?) -> String {
        let low = (productVersion ?? "").lowercased()
        if low.contains("-alpha") || low.contains("-beta") || low.contains("-rc") {
            return "prerelease"
        }
        return "stable"
    }

    public init(dataDir: URL, defaultUpdateChannel: String = "stable") {
        self.url = dataDir.standardizedFileURL.resolvingSymlinksInPath().appendingPathComponent("launcher-state.json")
        self.updateChannel = (defaultUpdateChannel == "prerelease") ? "prerelease" : "stable"
        load()
    }

    public func load() {
        guard let data = try? Data(contentsOf: url),
              let raw = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return
        }
        if let gd = raw["gameDir"] as? String { gameDir = gd }
        if let app = raw["appearance"] as? String, ["system", "light", "dark"].contains(app) { appearance = app }
        if let lang = raw["language"] as? String, !lang.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            language = lang.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if let ch = raw["updateChannel"] as? String, ["stable", "prerelease"].contains(ch) { updateChannel = ch }
        if let cu = JsonValues.asBool(raw["checkUpdatesOnStart"]) { checkUpdatesOnStart = cu }
        if let lu = raw["lastUpdateCheckUtc"] as? String { lastUpdateCheckUtc = lu }
        if let du = raw["dismissedUpdateTag"] as? String { dismissedUpdateTag = du.trimmingCharacters(in: .whitespacesAndNewlines) }
        if let ue = raw["updateEtag"] as? String { updateEtag = ue.trimmingCharacters(in: .whitespacesAndNewlines) }
        if let ur = raw["updateRateLimitResetUtc"] as? String { updateRateLimitResetUtc = ur.trimmingCharacters(in: .whitespacesAndNewlines) }
        if let ki = raw["knownInstalls"] as? [[String: Any]] {
            var parsed: [[String: String]] = []
            var seen = Set<String>()
            for item in ki {
                let ip = ((item["path"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                if ip.isEmpty || !seen.insert(ip).inserted { continue }
                parsed.append([
                    "path": ip,
                    "source": (item["source"] as? String) ?? "native",
                    "label": (item["label"] as? String) ?? "",
                ])
                if parsed.count >= Self.maxKnownInstalls { break }
            }
            knownInstalls = parsed
        }
        if let pr = raw["preferredRuntime"] as? String {
            preferredRuntime = pr.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if let lci = JsonValues.asBool(raw["legacyConfigImported"]) {
            legacyConfigImported = lci
        }
    }

    public func save() throws {
        let payload: [String: Any] = [
            "schemaVersion": 1,
            "gameDir": gameDir,
            "appearance": appearance,
            "language": language,
            "updateChannel": updateChannel,
            "checkUpdatesOnStart": checkUpdatesOnStart,
            "lastUpdateCheckUtc": lastUpdateCheckUtc,
            "dismissedUpdateTag": dismissedUpdateTag,
            "updateEtag": updateEtag,
            "updateRateLimitResetUtc": updateRateLimitResetUtc,
            "knownInstalls": knownInstalls,
            "preferredRuntime": preferredRuntime,
            "legacyConfigImported": legacyConfigImported,
        ]
        let data = try JSONSerialization.data(withJSONObject: payload, options: [.prettyPrinted, .sortedKeys])
        let text = String(decoding: data, as: UTF8.self) + "\n"
        try AtomicFiles.writeText(text, to: url)
    }

    public func addKnownInstall(_ path: String, source: String = "native", label: String = "", save: Bool = true) {
        let cleaned = path.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleaned.isEmpty else { return }
        var srcVal = source.isEmpty ? "native" : source
        var lblVal = label
        if let existing = knownInstalls.first(where: { $0["path"] == cleaned }) {
            let exSrc = existing["source"] ?? ""
            let exLbl = existing["label"] ?? ""
            if (srcVal.isEmpty || srcVal == "native") && !exSrc.isEmpty && exSrc != "native" {
                srcVal = exSrc
            }
            if lblVal.isEmpty && !exLbl.isEmpty {
                lblVal = exLbl
            }
        }
        knownInstalls.removeAll { $0["path"] == cleaned }
        knownInstalls.insert(["path": cleaned, "source": srcVal, "label": lblVal], at: 0)
        if knownInstalls.count > Self.maxKnownInstalls {
            knownInstalls = Array(knownInstalls.prefix(Self.maxKnownInstalls))
        }
        if save { try? self.save() }
    }

    public func removeKnownInstall(_ path: String, save: Bool = true) {
        let cleaned = path.trimmingCharacters(in: .whitespacesAndNewlines)
        let before = knownInstalls.count
        knownInstalls.removeAll { $0["path"] == cleaned }
        if save && knownInstalls.count != before { try? self.save() }
    }

    public func setPreferredRuntime(_ runtimeId: String, save: Bool = true) {
        preferredRuntime = runtimeId.trimmingCharacters(in: .whitespacesAndNewlines)
        if save { try? self.save() }
    }

    public func setLegacyConfigImported(_ imported: Bool, save: Bool = true) {
        legacyConfigImported = imported
        if save { try? self.save() }
    }

    public func setGameDir(_ path: String, save: Bool = true) {
        gameDir = path
        var isDir: ObjCBool = false
        if !path.isEmpty && FileManager.default.fileExists(atPath: path, isDirectory: &isDir) && isDir.boolValue {
            addKnownInstall(path, source: "native", label: "", save: false)
        }
        if save { try? self.save() }
    }

    public func setAppearance(_ value: String, save: Bool = true) throws {
        appearance = ["system", "light", "dark"].contains(value) ? value : "system"
        if save { try self.save() }
    }

    public func setLanguage(_ value: String, save: Bool = true) throws {
        let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
        language = trimmed.isEmpty ? "auto" : trimmed
        if save { try self.save() }
    }

    public func setUpdateChannel(_ value: String, save: Bool = true) throws {
        updateChannel = ["stable", "prerelease"].contains(value) ? value : "stable"
        if save { try self.save() }
    }

    public func setCheckUpdatesOnStart(_ enabled: Bool, save: Bool = true) throws {
        checkUpdatesOnStart = enabled
        if save { try self.save() }
    }

    public func setLastUpdateCheckUtc(_ isoUtc: String? = nil, save: Bool = true) {
        if let isoUtc {
            lastUpdateCheckUtc = isoUtc
        } else {
            let fmt = ISO8601DateFormatter()
            fmt.formatOptions = [.withInternetDateTime]
            lastUpdateCheckUtc = fmt.string(from: Date())
        }
        if save { try? self.save() }
    }

    public func setDismissedUpdateTag(_ tag: String, save: Bool = true) {
        dismissedUpdateTag = String(tag.trimmingCharacters(in: .whitespacesAndNewlines).prefix(64))
        if save { try? self.save() }
    }

    public func setUpdateEtag(_ etag: String, save: Bool = true) {
        updateEtag = String(etag.trimmingCharacters(in: .whitespacesAndNewlines).prefix(256))
        if save { try? self.save() }
    }

    public func setUpdateRateLimitResetUtc(_ isoUtc: String, save: Bool = true) {
        updateRateLimitResetUtc = String(isoUtc.trimmingCharacters(in: .whitespacesAndNewlines).prefix(64))
        if save { try? self.save() }
    }

    public func isUpdateRateLimited(now: Date = Date()) -> Bool {
        if updateRateLimitResetUtc.isEmpty { return false }
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        guard let resetDate = fmt.date(from: updateRateLimitResetUtc) else { return false }
        return resetDate > now
    }

    public func shouldAutoCheckUpdates(now: Date = Date()) -> Bool {
        if !checkUpdatesOnStart { return false }
        if lastUpdateCheckUtc.isEmpty { return true }
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        guard let prev = fmt.date(from: lastUpdateCheckUtc) else { return true }
        return now.timeIntervalSince(prev) >= 86400
    }
}

public struct MonitorInfo: Equatable {
    public let width: Int
    public let height: Int
    public let scaleFactor: Double
    public let isPrimary: Bool
    public let modes: [(Int, Int)]

    public init(width: Int, height: Int, scaleFactor: Double = 1.0, isPrimary: Bool = false, modes: [(Int, Int)] = []) {
        self.width = width
        self.height = height
        self.scaleFactor = scaleFactor
        self.isPrimary = isPrimary
        self.modes = modes
    }

    public static func == (lhs: MonitorInfo, rhs: MonitorInfo) -> Bool {
        lhs.width == rhs.width && lhs.height == rhs.height && lhs.scaleFactor == rhs.scaleFactor && lhs.isPrimary == rhs.isPrimary
    }
}

public enum DisplayModes {
    public static let standardModes: [(Int, Int)] = [
        (1280, 720), (1280, 800), (1366, 768), (1600, 900),
        (1920, 1080), (1920, 1200), (2560, 1080), (2560, 1440),
        (2560, 1600), (3440, 1440), (3840, 2160),
    ]

    public static func detectSystemMonitors() -> [MonitorInfo] {
        var result: [MonitorInfo] = []
        #if canImport(CoreGraphics)
        var count: UInt32 = 0
        guard CGGetActiveDisplayList(0, nil, &count) == .success, count > 0 else { return result }
        var ids = [CGDirectDisplayID](repeating: 0, count: Int(count))
        guard CGGetActiveDisplayList(count, &ids, &count) == .success else { return result }
        for (idx, did) in ids.prefix(Int(count)).enumerated() {
            let isMain = (CGDisplayIsMain(did) != 0) || idx == 0
            var modes: [(Int, Int)] = []
            if let cgModes = CGDisplayCopyAllDisplayModes(did, nil) as? [CGDisplayMode] {
                for m in cgModes {
                    let pw = Int(m.pixelWidth)
                    let ph = Int(m.pixelHeight)
                    if pw >= 640 && ph >= 480 {
                        modes.append((pw, ph))
                    }
                }
            }
            let pw = Int(CGDisplayPixelsWide(did))
            let ph = Int(CGDisplayPixelsHigh(did))
            result.append(MonitorInfo(width: pw, height: ph, scaleFactor: 1.0, isPrimary: isMain, modes: modes))
        }
        #endif
        return result
    }

    public static func buildChoices(
        monitors: [MonitorInfo],
        savedValue: Any? = nil,
        uiStrings: [String: String]? = nil,
        environment: String = "native",
        gamescopeSize: (Int, Int)? = nil,
        isSteamDeck: Bool = false,
        autoLabel: String = "Automatic"
    ) -> [ChoiceOption] {
        let selected = monitors.first(where: { $0.isPrimary }) ?? monitors.first
        var rawModes: [(Int, Int)] = []
        var seenPairs = Set<String>()
        func addMode(_ w: Int, _ h: Int) {
            guard w >= 640 && h >= 480 else { return }
            let k = "\(w)x\(h)"
            if seenPairs.insert(k).inserted {
                rawModes.append((w, h))
            }
        }
        if let sel = selected {
            if !sel.modes.isEmpty {
                for (w, h) in sel.modes { addMode(w, h) }
            } else if sel.width > 0 && sel.height > 0 {
                let pw = Int((Double(sel.width) * sel.scaleFactor).rounded())
                let ph = Int((Double(sel.height) * sel.scaleFactor).rounded())
                addMode(pw, ph)
                for (mw, mh) in standardModes where mw <= pw && mh <= ph {
                    addMode(mw, mh)
                }
            }
        }
        if environment == "steam_deck" || isSteamDeck { addMode(1280, 800) }
        if let gs = gamescopeSize { addMode(gs.0, gs.1) }

        rawModes.sort {
            let a0 = $0.0 * $0.1
            let a1 = $1.0 * $1.1
            if a0 != a1 { return a0 > a1 }
            if $0.0 != $1.0 { return $0.0 > $1.0 }
            return $0.1 > $1.1
        }
        var choices: [ChoiceOption] = [ChoiceOption(value: "auto", label: autoLabel)]
        var seenVals = Set<String>(["auto"])
        for (w, h) in rawModes {
            let val = "\(w)x\(h)"
            if seenVals.insert(val).inserted {
                choices.append(ChoiceOption(value: val, label: "\(w) x \(h)"))
            }
        }
        if let saved = savedValue as? String, !saved.isEmpty, !seenVals.contains(saved), saved != "custom" {
            let pretty = saved.replacingOccurrences(of: "x", with: " x ")
            let label: String
            if let ui = uiStrings, ui["ui.display.unavailable_suffix"] != nil {
                label = ManifestLoader.uiText(ui, "ui.display.unavailable_suffix", ["label": pretty])
            } else {
                label = "\(pretty) (unavailable on this display)"
            }
            choices.append(ChoiceOption(value: saved, label: label))
        }
        return choices
    }
}

public final class RegistryConfigDriver {
    public let url: URL
    public private(set) var values: [String: Any] = [:]

    public init(url: URL) {
        self.url = url
        load()
    }

    public static func canonicalKey(hive: String, view: String, key: String, valueName: String) -> String {
        let h = (hive.isEmpty ? "HKCU" : hive).trimmingCharacters(in: .whitespacesAndNewlines).uppercased()
        let v = (view.isEmpty ? "default" : view).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let k = key.replacingOccurrences(of: "/", with: "\\").trimmingCharacters(in: CharacterSet(charactersIn: "\\"))
        let vn = valueName.trimmingCharacters(in: .whitespacesAndNewlines)
        return "\(h)\\\(v)\\\(k)\\\(vn)"
    }

    public func load() {
        guard FileManager.default.fileExists(atPath: url.path),
              let data = try? Data(contentsOf: url),
              let raw = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            values = [:]
            return
        }
        values = raw
    }

    public func save() throws {
        let data = try JSONSerialization.data(withJSONObject: values, options: [.prettyPrinted, .sortedKeys])
        let text = String(decoding: data, as: UTF8.self) + "\n"
        try AtomicFiles.writeText(text, to: url)
    }

    private func findKey(_ canon: String) -> String? {
        if values[canon] != nil { return canon }
        let low = canon.lowercased()
        return values.keys.first { $0.lowercased() == low }
    }

    public func getTyped(hive: String, view: String, key: String, valueName: String, valueType: String = "string", fallback: Any? = nil) -> Any? {
        let canon = Self.canonicalKey(hive: hive, view: view, key: key, valueName: valueName)
        guard let existing = findKey(canon), let raw = values[existing] else { return fallback }
        switch valueType {
        case "bool_dword":
            if let b = raw as? Bool { return b }
            if let n = JsonValues.asNumber(raw) { return Int(n) != 0 }
            if let s = raw as? String { return ["1", "true", "yes"].contains(s.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()) }
            return fallback
        case "dword":
            if let n = JsonValues.asNumber(raw) { return Int(n) }
            if let s = raw as? String, let i = Int(s) { return i }
            return fallback
        default:
            return String(describing: raw)
        }
    }

    public func setTyped(hive: String, view: String, key: String, valueName: String, value: Any?, valueType: String = "string") throws {
        if (hive.isEmpty ? "HKCU" : hive).trimmingCharacters(in: .whitespacesAndNewlines).uppercased() == "HKLM" {
            throw ManifestError("Writing to HKLM registry keys is not supported without elevation")
        }
        let canon = Self.canonicalKey(hive: hive, view: view, key: key, valueName: valueName)
        if let existing = findKey(canon), existing != canon {
            values.removeValue(forKey: existing)
        }
        switch valueType {
        case "bool_dword":
            values[canon] = (JsonValues.asBool(value) == true) ? 1 : 0
        case "dword":
            values[canon] = Int(JsonValues.asNumber(value) ?? 0)
        default:
            values[canon] = value.map { String(describing: $0) } ?? ""
        }
    }
}

public final class RuntimeSession {
    public let manifest: ResolvedManifest
    public let dataDir: URL
    public private(set) var gameDir: URL
    public let jsonStore: JsonStoreDriver
    public let registryStore: RegistryConfigDriver
    public let adapterRunner: GameAdapterRunner?
    public let launcherState: LauncherState
    public private(set) var useSystemDynamicChoices: Bool
    private let userDirs: [String: URL]
    private var systemMonitors: [MonitorInfo]? = nil
    private var adapterPromptPacks: [ChoiceOption]? = nil
    private var iniDrivers: [URL: IniDriver] = [:]
    private var memory: [String: Any] = [:]
    public private(set) var legacyConfigImportedThisSession: Bool = false
    public private(set) var legacyImportMessage: String = ""

    public init(
        manifest: ResolvedManifest,
        dataDir: URL,
        gameDir: URL,
        adapterRunner: GameAdapterRunner? = nil,
        useSystemDynamicChoices: Bool = false,
        userDirs: [String: URL] = [:],
        registryStoreURL: URL? = nil
    ) throws {
        self.manifest = manifest
        self.dataDir = dataDir.standardizedFileURL.resolvingSymlinksInPath()
        self.gameDir = gameDir.standardizedFileURL.resolvingSymlinksInPath()
        self.adapterRunner = adapterRunner
        self.useSystemDynamicChoices = useSystemDynamicChoices
        var resolvedUserDirs: [String: URL] = [:]
        for (k, v) in userDirs {
            resolvedUserDirs[k] = v.standardizedFileURL.resolvingSymlinksInPath()
        }
        self.userDirs = resolvedUserDirs
        try FileManager.default.createDirectory(at: self.dataDir, withIntermediateDirectories: true)
        self.launcherState = LauncherState(
            dataDir: self.dataDir,
            defaultUpdateChannel: LauncherState.defaultUpdateChannel(productVersion: manifest.productVersion)
        )

        let schema = manifest.settingsSchema
        let storeRel = (schema["storeFile"] as? String) ?? "settings.json"
        let storeURL = try ManifestLoader.resolveSafePath(baseDir: self.dataDir, relPath: storeRel, fieldName: "settingsSchema.storeFile")
        let version = JsonValues.asInt(schema["version"]) ?? 1
        let migrations = (schema["migrations"] as? [[String: Any]]) ?? []
        self.jsonStore = try JsonStoreDriver(url: storeURL, targetVersion: version, migrations: migrations, recoverCorrupt: true)
        let regURL = registryStoreURL?.standardizedFileURL.resolvingSymlinksInPath() ?? self.dataDir.appendingPathComponent("registry-store.json")
        self.registryStore = RegistryConfigDriver(url: regURL)
        _ = reloadAdapterManagedSettings()
        _ = importLegacyConfigIfNeeded()
    }

    public func resolveBaseDir(_ base: String) throws -> URL {
        let key = base.isEmpty ? "game_dir" : base
        if key == "data_dir" { return dataDir }
        if key == "game_dir" { return gameDir }
        if let custom = userDirs[key] { return custom }
        let home = FileManager.default.homeDirectoryForCurrentUser
        switch key {
        case "documents":
            return home.appendingPathComponent("Documents", isDirectory: true)
        case "appdata_roaming", "appdata_local", "user_config", "saved_games":
            return home.appendingPathComponent("Library/Application Support", isDirectory: true)
        default:
            throw ManifestError("Unknown config base directory: \(base)")
        }
    }

    public func listSnapshots() -> [SnapshotInfo] {
        SnapshotManager.listSnapshots(dataDir: dataDir)
    }

    public func createSnapshot(label: String = "") throws -> SnapshotInfo {
        try SnapshotManager.createSnapshot(manifest: manifest, dataDir: dataDir, resolveBase: resolveBaseDir, label: label)
    }

    @discardableResult
    public func restoreSnapshot(_ snapshotId: String) throws -> SnapshotInfo {
        let info = try SnapshotManager.restoreSnapshot(dataDir: dataDir, snapshotId: snapshotId, resolveBase: resolveBaseDir)
        reloadAllStores()
        return info
    }

    @discardableResult
    public func deleteSnapshot(_ snapshotId: String) throws -> Bool {
        try SnapshotManager.deleteSnapshot(dataDir: dataDir, snapshotId: snapshotId)
    }

    @discardableResult
    public func importLegacyConfigIfNeeded() -> Bool {
        guard !launcherState.legacyConfigImported, let runner = adapterRunner else { return false }
        let gameReady = GameInstaller.hasFileMarkers(at: gameDir, manifest: manifest).ok
        guard let res = runner.invokeOptional(
            hook: "import_legacy_config",
            gameDir: gameReady ? gameDir.path : nil,
            dataDir: dataDir.path,
            settings: allSettingsSnapshot(includeSecrets: false),
            payload: ["gameReady": gameReady]
        ), res.ok, let dict = res.result else {
            return false
        }
        if JsonValues.asBool(dict["deferUntilGameDir"]) == true && !gameReady {
            return false
        }
        var touchedJson = false
        var touchedReg = false
        var hadSettingError = false
        var touchedIni = Set<URL>()
        if let imported = dict["settings"] as? [String: Any] {
            for (k, v) in imported {
                if let ctrl = manifest.controlsById[k] {
                    if ctrl.type == "secret" { continue }
                    guard let bind = ctrl.bind else {
                        if ctrl.id == "appearance" { try? launcherState.setAppearance((v as? String) ?? "system", save: false) }
                        else if ctrl.id == "language" { try? launcherState.setLanguage((v as? String) ?? "auto", save: false) }
                        else if ctrl.id == "update_channel" { try? launcherState.setUpdateChannel((v as? String) ?? "stable", save: false) }
                        else if ctrl.id == "check_updates_on_start" { try? launcherState.setCheckUpdatesOnStart(JsonValues.asBool(v) ?? true, save: false) }
                        else { memory[ctrl.id] = v }
                        continue
                    }
                    let drv = (bind["driver"] as? String) ?? ""
                    if drv == "launcher_json", JsonValues.asBool(bind["ephemeral"]) != true, let jk = bind["key"] as? String {
                        jsonStore.set(jk, value: v, ephemeral: false)
                        touchedJson = true
                    } else if drv == "adapter", ((bind["storage"] as? String) ?? "memory") == "launcher_json" {
                        jsonStore.set((bind["settingKey"] as? String) ?? ctrl.id, value: v, ephemeral: false)
                        touchedJson = true
                    } else if drv == "launch_plan", JsonValues.asBool(bind["ephemeral"]) != true {
                        jsonStore.set("launch_plan.\(ctrl.id)", value: v, ephemeral: false)
                        touchedJson = true
                    } else if drv == "ini",
                              let file = bind["file"] as? String,
                              let section = bind["section"] as? String,
                              let ik = bind["key"] as? String {
                        do {
                            let ini = try iniFor(file, base: (bind["base"] as? String) ?? "game_dir")
                            ini.setTyped(
                                section: section,
                                key: ik,
                                value: v,
                                format: (bind["format"] as? String) ?? "string",
                                scale: JsonValues.asNumber(bind["scale"]) ?? 1.0,
                                invert: JsonValues.asBool(bind["invert"]) == true
                            )
                            touchedIni.insert(ini.url)
                        } catch {
                            hadSettingError = true
                        }
                    } else if drv == "registry",
                              let rk = bind["key"] as? String,
                              let rv = bind["value"] as? String {
                        do {
                            try registryStore.setTyped(
                                hive: (bind["hive"] as? String) ?? "HKCU",
                                view: (bind["view"] as? String) ?? "default",
                                key: rk,
                                valueName: rv,
                                value: v,
                                valueType: (bind["valueType"] as? String) ?? "string"
                            )
                            touchedReg = true
                        } catch {
                            hadSettingError = true
                        }
                    } else {
                        memory[ctrl.id] = v
                    }
                } else if k.range(of: "^[a-z][a-zA-Z0-9_.]*$", options: .regularExpression) != nil {
                    jsonStore.set(k, value: v, ephemeral: false)
                    touchedJson = true
                }
            }
        }
        if touchedJson {
            do { try jsonStore.save() } catch { hadSettingError = true }
        }
        if touchedReg {
            do { try registryStore.save() } catch { hadSettingError = true }
        }
        for u in touchedIni {
            if let drv = iniDrivers[u] {
                do { try drv.save() } catch { hadSettingError = true }
            }
        }
        if let rawGd = dict["gameDir"] as? String, !rawGd.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty, launcherState.gameDir.isEmpty {
            let gdURL = URL(fileURLWithPath: rawGd.trimmingCharacters(in: .whitespacesAndNewlines), isDirectory: true)
            var isDir: ObjCBool = false
            if FileManager.default.fileExists(atPath: gdURL.path, isDirectory: &isDir), isDir.boolValue {
                self.gameDir = gdURL.standardizedFileURL.resolvingSymlinksInPath()
                self.iniDrivers.removeAll()
                launcherState.setGameDir(self.gameDir.path, save: false)
            }
        }
        if hadSettingError {
            return false
        }
        launcherState.setLegacyConfigImported(true, save: true)
        legacyConfigImportedThisSession = true
        legacyImportMessage = (dict["message"] as? String) ?? ""
        return true
    }

    public func enableSystemDynamicChoices(monitors: [MonitorInfo]? = nil) {
        self.useSystemDynamicChoices = true
        self.systemMonitors = monitors
    }

    private var detectedControllerConnected = false
    private var detectedControllerStyle = "none"
    private var detectedControllerName = ""

    @discardableResult
    public func setDetectedController(connected: Bool, style: String = "none", deviceName: String = "") -> Bool {
        let normStyle = connected ? (style.isEmpty ? "none" : style.lowercased()) : "none"
        let normName = connected ? deviceName.trimmingCharacters(in: .whitespacesAndNewlines) : ""
        let changed = detectedControllerConnected != connected
            || detectedControllerStyle != normStyle
            || detectedControllerName != normName
        detectedControllerConnected = connected
        detectedControllerStyle = normStyle
        detectedControllerName = normName
        return changed
    }

    public func buildControllerContext() -> [String: Any] {
        return [
            "connected": detectedControllerConnected,
            "family": detectedControllerStyle,
            "deviceName": detectedControllerName,
            "activePromptStyle": activePromptStyle(),
        ]
    }

    public func controllerStatusText() -> String {
        let ui = manifest.uiStrings
        guard detectedControllerConnected else {
            return ManifestLoader.uiText(ui, "ui.controller.detected_none")
        }
        let style = detectedControllerStyle
        let base: String
        if !detectedControllerName.isEmpty {
            base = detectedControllerName
        } else if style == "nintendo" {
            base = ManifestLoader.uiText(ui, "ui.controller.detected_nintendo")
        } else if style == "playstation" {
            base = ManifestLoader.uiText(ui, "ui.controller.detected_playstation")
        } else {
            base = ManifestLoader.uiText(ui, "ui.controller.detected_xbox")
        }
        let supported = manifest.supportedControllerTypes
        if ["xbox", "playstation", "nintendo"].contains(style) && !supported.contains(style) {
            return ManifestLoader.uiText(ui, "ui.controller.detected_unsupported_suffix", ["status": base])
        }
        return base
    }

    public func resolveDiagramSupportedTypes(_ ctrl: ControlSpec) -> [String] {
        if !ctrl.supportedTypes.isEmpty { return ctrl.supportedTypes }
        if !manifest.supportedControllerTypes.isEmpty { return manifest.supportedControllerTypes }
        return ["xbox", "playstation"]
    }

    public func resolveDiagramLayout(_ ctrl: ControlSpec, detectedStyle: String? = nil) -> String {
        let supported = resolveDiagramSupportedTypes(ctrl)
        if let bid = ctrl.bindingControlId, !bid.isEmpty {
            let sv = String(describing: getValue(bid) ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            if supported.contains(sv) { return sv }
        }
        let det = (detectedStyle ?? detectedControllerStyle).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if supported.contains(det) { return det }
        if supported.contains(manifest.controllerDefaultLayout) { return manifest.controllerDefaultLayout }
        return supported.first ?? "xbox"
    }

    public func activePromptStyle(promptControlId: String? = nil) -> String {
        let ctrl = promptControlId.flatMap { manifest.controlsById[$0] } ?? manifest.controlsById["prompt_icons"]
        if let ctrl = ctrl {
            let sv = String(describing: getValue(ctrl.id) ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            if ["xbox", "playstation", "nintendo"].contains(sv) { return sv }
        }
        if ["xbox", "playstation", "nintendo"].contains(detectedControllerStyle) {
            return detectedControllerStyle
        }
        if ["xbox", "playstation", "nintendo"].contains(manifest.controllerDefaultLayout) {
            return manifest.controllerDefaultLayout
        }
        return manifest.supportedControllerTypes.first ?? "xbox"
    }

    private func resolveControlDisplayLabel(_ controlId: String) -> String {
        guard let ctrl = manifest.controlsById[controlId],
              let val = getValue(controlId) else {
            return ""
        }
        for opt in resolveChoices(ctrl) {
            if JsonValues.equals(opt.value, val) {
                return opt.label
            }
        }
        if let b = val as? Bool {
            return b ? "true" : "false"
        }
        return String(describing: val)
    }

    public func resolveDiagramCallouts(_ ctrl: ControlSpec) -> [String: String] {
        var out = ctrl.callouts
        var byBtn: [String: [String]] = [:]
        if let rbid = ctrl.rebindControlId,
           !rbid.isEmpty,
           let rbCtrl = manifest.controlsById[rbid],
           rbCtrl.type == "rebind_table" {
            let bindings = InputNames.normalizeBindingsMap(getValue(rbCtrl.id), actions: rbCtrl.actions)
            for act in rbCtrl.actions {
                if let padInput = bindings[act.id]?["gamepad"], !padInput.isEmpty {
                    byBtn[padInput, default: []].append(act.label)
                }
            }
        }
        func joined(_ btn: String) -> String {
            (byBtn[btn] ?? []).joined(separator: " / ")
        }
        let directSlots: [(String, String)] = [
            ("L2", "GamepadL2"), ("L1", "GamepadL1"), ("View", "GamepadSelect"),
            ("R2", "GamepadR2"), ("R1", "GamepadR1"), ("Menu", "GamepadStart"),
        ]
        let stickSlots: [(String, String)] = [("LeftStick", "GamepadL3"), ("RightStick", "GamepadR3")]
        let faceBtns = ["GamepadNorth", "GamepadWest", "GamepadSouth", "GamepadEast"]
        let dpadBtns = ["GamepadDpadUp", "GamepadDpadDown", "GamepadDpadLeft", "GamepadDpadRight"]

        if !byBtn.isEmpty {
            for (slotKey, btn) in directSlots {
                let val = joined(btn)
                if !val.isEmpty { out[slotKey] = val }
            }
            for (slotKey, btn) in stickSlots {
                let val = joined(btn)
                if !val.isEmpty {
                    let existing = (out[slotKey] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                    if !existing.isEmpty && !existing.contains(val) {
                        out[slotKey] = "\(existing) · \(val)"
                    } else if existing.isEmpty {
                        out[slotKey] = val
                    }
                }
            }
            let faceParts = faceBtns.map(joined).filter { !$0.isEmpty }
            if !faceParts.isEmpty { out["Face"] = faceParts.joined(separator: " · ") }
            let dpadParts = dpadBtns.map(joined).filter { !$0.isEmpty }
            if !dpadParts.isEmpty { out["Dpad"] = dpadParts.joined(separator: " / ") }
        }

        if !ctrl.slotControls.isEmpty {
            var slotByBtn: [String: String] = [:]
            for (btn, refId) in ctrl.slotControls {
                let label = resolveControlDisplayLabel(refId)
                if !label.isEmpty {
                    slotByBtn[btn] = label
                }
            }
            for (slotKey, btn) in directSlots {
                if let val = slotByBtn[btn], !val.isEmpty {
                    out[slotKey] = val
                }
            }
            for (slotKey, btn) in stickSlots {
                if let val = slotByBtn[btn], !val.isEmpty {
                    let existing = (out[slotKey] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                    if !existing.isEmpty && !existing.contains(val) {
                        out[slotKey] = "\(existing) · \(val)"
                    } else if existing.isEmpty {
                        out[slotKey] = val
                    }
                }
            }
            if faceBtns.contains(where: { slotByBtn[$0] != nil }) {
                let faceParts = faceBtns.map { b -> String in
                    if let sv = slotByBtn[b], !sv.isEmpty { return sv }
                    return joined(b)
                }.filter { !$0.isEmpty }
                if !faceParts.isEmpty { out["Face"] = faceParts.joined(separator: " · ") }
            }
            if dpadBtns.contains(where: { slotByBtn[$0] != nil }) {
                let dpadParts = dpadBtns.map { b -> String in
                    if let sv = slotByBtn[b], !sv.isEmpty { return sv }
                    return joined(b)
                }.filter { !$0.isEmpty }
                if !dpadParts.isEmpty { out["Dpad"] = dpadParts.joined(separator: " / ") }
            }
        }
        return out
    }

    public func resolveDiagramExtraHints(_ ctrl: ControlSpec, layout: String) -> [String] {
        let normLayout = layout.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        var hints: [String] = []
        for spec in ctrl.extraHints {
            if !spec.layouts.isEmpty && !spec.layouts.contains(normLayout) {
                continue
            }
            if let vw = spec.visibleWhen, !isVisible(vw) {
                continue
            }
            var text = spec.template
            for (varName, refId) in spec.vars {
                text = text.replacingOccurrences(of: "{\(varName)}", with: resolveControlDisplayLabel(refId))
            }
            if !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                hints.append(text)
            }
        }
        return hints
    }

    public func resolveChoices(_ ctrl: ControlSpec) -> [ChoiceOption] {
        if ctrl.dynamicSource == "display_modes" && useSystemDynamicChoices {
            let mons = systemMonitors ?? DisplayModes.detectSystemMonitors()
            let autoLabel = ((ctrl.choices.first?.value as? String) == "auto" ? ctrl.choices.first?.label : nil) ?? "Automatic"
            let customOpt = ctrl.choices.first(where: { ($0.value as? String) == "custom" })
            let savedVal = getValue(ctrl.id)
            let passSaved: Any? = (customOpt != nil && (savedVal as? String) == "custom") ? nil : savedVal
            var built = DisplayModes.buildChoices(
                monitors: mons,
                savedValue: passSaved,
                uiStrings: manifest.uiStrings,
                environment: manifest.environment,
                autoLabel: autoLabel
            )
            if let customOpt, !built.contains(where: { ($0.value as? String) == "custom" }) {
                built.append(customOpt)
            }
            return built
        }
        if ctrl.dynamicSource == "launcher_languages" {
            var out = ctrl.choices
            var seen = Set(out.compactMap { $0.value as? String })
            for opt in manifest.availableLocales {
                if let val = opt.value as? String, !val.isEmpty, seen.insert(val).inserted {
                    out.append(opt)
                }
            }
            return out
        }
        if ctrl.dynamicSource == "controller_prompts" {
            var out = ctrl.choices
            var seen = Set(out.compactMap { $0.value as? String })
            for opt in manifest.controllerPrompts {
                if let val = opt.value as? String, !val.isEmpty, seen.insert(val).inserted {
                    out.append(opt)
                }
            }
            let ctrlCap = manifest.capabilities["controller"] as? [String: Any]
            let hasCtrlCap = ctrlCap != nil && (JsonValues.asBool(ctrlCap?["enabled"]) == true || ctrlCap?["supportedTypes"] != nil)
            if manifest.controllerPrompts.isEmpty && hasCtrlCap {
                let labelKeys = [
                    "xbox": "ui.controller.layout_xbox",
                    "playstation": "ui.controller.layout_playstation",
                    "nintendo": "ui.controller.layout_nintendo",
                ]
                for ct in manifest.supportedControllerTypes {
                    if let lk = labelKeys[ct], seen.insert(ct).inserted {
                        out.append(ChoiceOption(value: ct, label: ManifestLoader.uiText(manifest.uiStrings, lk)))
                    }
                }
            }
            if let runner = adapterRunner, JsonValues.asBool(manifest.capabilities["controllerPromptsFromAdapter"]) == true {
                if adapterPromptPacks == nil {
                    var packs: [ChoiceOption] = []
                    if let res = try? runner.invoke(
                        hook: "list_prompt_packs",
                        gameDir: gameDir.path,
                        dataDir: dataDir.path,
                        settings: allSettingsSnapshot(includeSecrets: false),
                        payload: ["controller": buildControllerContext()]
                    ), res.ok, let rawPacks = res.result?["packs"] as? [[String: Any]] {
                        for p in rawPacks {
                            if let val = p["value"] as? String, !val.isEmpty {
                                let lbl = (p["label"] as? String) ?? val
                                packs.append(ChoiceOption(value: val, label: lbl))
                            }
                        }
                    }
                    adapterPromptPacks = packs
                }
                for opt in adapterPromptPacks ?? [] {
                    if let ov = opt.value as? String, seen.insert(ov).inserted {
                        out.append(opt)
                    }
                }
            }
            return out
        }
        return ctrl.choices
    }

    @discardableResult
    public func reloadAdapterManagedSettings() -> Bool {
        guard let runner = adapterRunner else { return false }
        var managed: [String: ControlSpec] = [:]
        for ctrl in manifest.controlsById.values {
            guard let bind = ctrl.bind,
                  (bind["driver"] as? String) == "adapter",
                  ((bind["storage"] as? String) ?? "memory") == "adapter_managed",
                  ctrl.type != "secret" else { continue }
            let key = (bind["settingKey"] as? String) ?? ctrl.id
            managed[key] = ctrl
        }
        guard !managed.isEmpty else { return false }
        guard let res = try? runner.invoke(
            hook: "read_settings",
            gameDir: gameDir.path,
            dataDir: dataDir.path,
            settings: [:],
            payload: ["settingKeys": managed.keys.sorted()]
        ), res.ok, let values = res.result?["settings"] as? [String: Any] else {
            return false
        }
        var changed = false
        for (key, ctrl) in managed {
            if let val = values[key] {
                if !memory.keys.contains(ctrl.id) || !JsonValues.equals(memory[ctrl.id], val) {
                    memory[ctrl.id] = val
                    changed = true
                }
            }
        }
        return changed
    }

    public func reloadAllStores() {
        try? jsonStore.load()
        registryStore.load()
        for drv in iniDrivers.values {
            try? drv.load()
        }
        _ = reloadAdapterManagedSettings()
    }

    public func setGameDir(_ url: URL, persist: Bool = true) {
        self.gameDir = url.standardizedFileURL.resolvingSymlinksInPath()
        self.iniDrivers.removeAll()
        if persist {
            launcherState.setGameDir(self.gameDir.path)
        }
        _ = reloadAdapterManagedSettings()
        _ = importLegacyConfigIfNeeded()
    }

    private static func isSafeBundleExecutableName(_ name: String) -> Bool {
        if name.isEmpty || name == "." || name == ".." { return false }
        if name.contains("/") || name.contains("\\") || name.contains("..") { return false }
        return !name.unicodeScalars.contains { $0.value < 0x20 || $0.value == 0x7F }
    }

    public static func resolveMacOSBundleExecutable(_ bundleURL: URL) -> URL? {
        guard bundleURL.pathExtension.lowercased() == "app" else { return nil }
        let fm = FileManager.default
        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: bundleURL.path, isDirectory: &isDir), isDir.boolValue else { return nil }
        let macosDir = bundleURL.appendingPathComponent("Contents/MacOS", isDirectory: true)
        var macosIsDir: ObjCBool = false
        guard fm.fileExists(atPath: macosDir.path, isDirectory: &macosIsDir), macosIsDir.boolValue else { return nil }
        let plistURL = bundleURL.appendingPathComponent("Contents/Info.plist")
        if fm.fileExists(atPath: plistURL.path) {
            guard let data = try? Data(contentsOf: plistURL),
                  let plist = (try? PropertyListSerialization.propertyList(from: data, options: [], format: nil)) as? [String: Any] else {
                return nil
            }
            if let rawName = plist["CFBundleExecutable"] as? String {
                let exeName = rawName.trimmingCharacters(in: .whitespacesAndNewlines)
                if !exeName.isEmpty {
                    guard isSafeBundleExecutableName(exeName) else { return nil }
                    let cand = macosDir.appendingPathComponent(exeName)
                    var candIsDir: ObjCBool = false
                    return (fm.fileExists(atPath: cand.path, isDirectory: &candIsDir) && !candIsDir.boolValue) ? cand : nil
                }
            }
        }
        let stem = bundleURL.deletingPathExtension().lastPathComponent
        if isSafeBundleExecutableName(stem) {
            let stemCand = macosDir.appendingPathComponent(stem)
            var stemIsDir: ObjCBool = false
            if fm.fileExists(atPath: stemCand.path, isDirectory: &stemIsDir), !stemIsDir.boolValue {
                return stemCand
            }
        }
        if let entries = try? fm.contentsOfDirectory(at: macosDir, includingPropertiesForKeys: [.isRegularFileKey]) {
            let files = entries.filter { url in
                var d: ObjCBool = false
                return fm.fileExists(atPath: url.path, isDirectory: &d) && !d.boolValue
            }
            if files.count == 1 { return files[0] }
        }
        return nil
    }

    public static func resolveLaunchExecutable(_ executable: String, cwd: String) -> URL {
        if executable.hasPrefix("/") {
            let url = URL(fileURLWithPath: executable)
            return resolveMacOSBundleExecutable(url) ?? url
        }
        let cwdURL = URL(fileURLWithPath: cwd, isDirectory: true)
        if executable.contains("/") {
            let url = cwdURL.appendingPathComponent(executable).standardizedFileURL
            return resolveMacOSBundleExecutable(url) ?? url
        }
        let local = cwdURL.appendingPathComponent(executable)
        if let bundleExe = resolveMacOSBundleExecutable(local) {
            return bundleExe
        }
        if FileManager.default.isExecutableFile(atPath: local.path) {
            return local
        }
        if let pathEnv = ProcessInfo.processInfo.environment["PATH"] {
            for part in pathEnv.split(separator: ":") {
                let candidate = URL(fileURLWithPath: String(part), isDirectory: true).appendingPathComponent(executable)
                if FileManager.default.isExecutableFile(atPath: candidate.path) {
                    return candidate
                }
            }
        }
        return local
    }

    private func iniFor(_ relFile: String, base: String = "game_dir") throws -> IniDriver {
        let root = try resolveBaseDir(base)
        let url = try ManifestLoader.resolveSafePath(baseDir: root, relPath: relFile, fieldName: "bind.file")
        if let existing = iniDrivers[url] { return existing }
        let created = try IniDriver(url: url)
        iniDrivers[url] = created
        return created
    }

    private func externalReloadDisabledURLs() -> Set<URL> {
        var disabled = Set<URL>()
        for ctrl in manifest.controlsById.values {
            guard let bind = ctrl.bind,
                  (bind["driver"] as? String) == "ini",
                  let file = bind["file"] as? String,
                  JsonValues.asBool(bind["reloadOnExternalEdit"]) == false else {
                continue
            }
            let base = (bind["base"] as? String) ?? "game_dir"
            if let root = try? resolveBaseDir(base),
               let url = try? ManifestLoader.resolveSafePath(baseDir: root, relPath: file, fieldName: "bind.file") {
                disabled.insert(url)
            }
        }
        return disabled
    }

    public func reloadExternalEdits() throws -> Bool {
        let disabled = externalReloadDisabledURLs()
        var changed = false
        for (url, drv) in iniDrivers {
            if disabled.contains(url) { continue }
            if try drv.reloadIfModified() { changed = true }
        }
        return changed
    }

    public func getValue(_ controlId: String) -> Any? {
        guard let ctrl = manifest.controlsById[controlId] else { return nil }
        guard let bind = ctrl.bind else {
            if controlId == "appearance" { return launcherState.appearance }
            if controlId == "language" { return launcherState.language }
            if controlId == "update_channel" { return launcherState.updateChannel }
            if controlId == "check_updates_on_start" { return launcherState.checkUpdatesOnStart }
            if ctrl.type == "info_row" && controlId == "controller_status" { return controllerStatusText() }
            return memory[controlId] ?? ctrl.defaultValue
        }
        let driver = (bind["driver"] as? String) ?? ""
        if driver == "adapter" {
            let storage = (bind["storage"] as? String) ?? "memory"
            let settingKey = (bind["settingKey"] as? String) ?? controlId
            if ctrl.type != "secret" && storage == "launcher_json" {
                return jsonStore.get(settingKey, fallback: ctrl.defaultValue)
            }
            return memory[controlId] ?? ctrl.defaultValue
        }
        if ctrl.type == "secret" {
            return memory[controlId] ?? ctrl.defaultValue
        }
        if driver == "launcher_json", let key = bind["key"] as? String {
            return jsonStore.get(key, fallback: ctrl.defaultValue)
        }
        if driver == "launch_plan" {
            if JsonValues.asBool(bind["ephemeral"]) != true {
                return jsonStore.get("launch_plan.\(controlId)", fallback: ctrl.defaultValue)
            }
            return memory[controlId] ?? ctrl.defaultValue
        }
        if driver == "ini",
           let file = bind["file"] as? String,
           let section = bind["section"] as? String,
           let key = bind["key"] as? String {
            let base = (bind["base"] as? String) ?? "game_dir"
            if let ini = try? iniFor(file, base: base) {
                let fmt = (bind["format"] as? String) ?? "string"
                let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
                let invert = JsonValues.asBool(bind["invert"]) == true
                return ini.getTyped(section: section, key: key, format: fmt, scale: scale, fallback: ctrl.defaultValue, invert: invert)
            }
        }
        if driver == "registry",
           let rk = bind["key"] as? String,
           let rv = bind["value"] as? String {
            return registryStore.getTyped(
                hive: (bind["hive"] as? String) ?? "HKCU",
                view: (bind["view"] as? String) ?? "default",
                key: rk,
                valueName: rv,
                valueType: (bind["valueType"] as? String) ?? "string",
                fallback: ctrl.defaultValue
            )
        }
        return memory[controlId] ?? ctrl.defaultValue
    }

    public func setValue(_ controlId: String, value: Any?, save: Bool = true, adapterRunner overrideRunner: GameAdapterRunner? = nil) throws {
        guard let ctrl = manifest.controlsById[controlId] else {
            throw ManifestError("Unknown control id: \(controlId)")
        }
        guard let bind = ctrl.bind else {
            if controlId == "appearance" {
                try launcherState.setAppearance((value as? String) ?? "system", save: save)
                return
            }
            if controlId == "language" {
                try launcherState.setLanguage((value as? String) ?? "auto", save: save)
                return
            }
            if controlId == "update_channel" {
                try launcherState.setUpdateChannel((value as? String) ?? "stable", save: save)
                return
            }
            if controlId == "check_updates_on_start" {
                try launcherState.setCheckUpdatesOnStart(JsonValues.asBool(value) ?? true, save: save)
                return
            }
            if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
            return
        }
        let driver = (bind["driver"] as? String) ?? ""
        if driver == "adapter" {
            let storage = (bind["storage"] as? String) ?? "memory"
            let settingKey = (bind["settingKey"] as? String) ?? controlId
            let useJson = ctrl.type != "secret" && storage == "launcher_json"
            let prevJsonVal = useJson ? jsonStore.get(settingKey) : nil
            let prevMemVal = useJson ? nil : memory[controlId]
            if useJson {
                jsonStore.set(settingKey, value: value, ephemeral: false)
                if save { try jsonStore.save() }
            } else {
                if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
            }
            if let runner = overrideRunner ?? adapterRunner {
                func rollback() {
                    if useJson {
                        jsonStore.set(settingKey, value: prevJsonVal, ephemeral: false)
                        if save { try? jsonStore.save() }
                    } else {
                        if let prevMemVal { memory[controlId] = prevMemVal } else { memory.removeValue(forKey: controlId) }
                    }
                }
                let payload: [String: Any] = [
                    "settingKey": settingKey,
                    "value": value ?? NSNull(),
                    "controller": buildControllerContext(),
                ]
                let res: AdapterResult
                do {
                    res = try runner.invoke(
                        hook: "on_setting_changed",
                        gameDir: gameDir.path,
                        dataDir: dataDir.path,
                        settings: allSettingsSnapshot(includeSecrets: false),
                        payload: payload,
                        secrets: collectSecretValues()
                    )
                } catch {
                    rollback()
                    throw error
                }
                guard res.ok else {
                    rollback()
                    throw AdapterError(res.errorMessage ?? "on_setting_changed failed")
                }
                if JsonValues.asBool(res.result?["refreshSettings"]) == true {
                    reloadAllStores()
                }
            }
            return
        }
        if ctrl.type == "secret" {
            if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
            return
        }
        if driver == "launcher_json", let key = bind["key"] as? String {
            let eph = JsonValues.asBool(bind["ephemeral"]) == true
            jsonStore.set(key, value: value, ephemeral: eph)
            if save && !eph { try jsonStore.save() }
        } else if driver == "launch_plan" {
            let eph = JsonValues.asBool(bind["ephemeral"]) == true
            if eph {
                if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
            } else {
                jsonStore.set("launch_plan.\(controlId)", value: value, ephemeral: false)
                if save { try jsonStore.save() }
            }
        } else if driver == "ini",
                  let file = bind["file"] as? String,
                  let section = bind["section"] as? String,
                  let key = bind["key"] as? String {
            let base = (bind["base"] as? String) ?? "game_dir"
            let ini = try iniFor(file, base: base)
            let fmt = (bind["format"] as? String) ?? "string"
            let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
            let invert = JsonValues.asBool(bind["invert"]) == true
            ini.setTyped(section: section, key: key, value: value, format: fmt, scale: scale, invert: invert)
            if save { try ini.save() }
        } else if driver == "registry",
                  let rk = bind["key"] as? String,
                  let rv = bind["value"] as? String {
            try registryStore.setTyped(
                hive: (bind["hive"] as? String) ?? "HKCU",
                view: (bind["view"] as? String) ?? "default",
                key: rk,
                valueName: rv,
                value: value,
                valueType: (bind["valueType"] as? String) ?? "string"
            )
            if save { try registryStore.save() }
        } else {
            if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
        }
    }

    public func isVisible(_ pred: [String: Any]?) -> Bool {
        ManifestLoader.evaluatePredicate(pred, getSetting: getValue, getCapability: manifest.capabilityEnabled)
    }

    public func isControlEnabled(_ ctrl: ControlSpec) -> Bool {
        ManifestLoader.evaluatePredicate(ctrl.enabledWhen, getSetting: getValue, getCapability: manifest.capabilityEnabled)
    }

    private var simpleModeCap: [String: Any] {
        (manifest.capabilities["simpleMode"] as? [String: Any]) ?? [:]
    }

    public var simpleModeSupported: Bool {
        (simpleModeCap["enabled"] as? Bool) == true
    }

    public func getSimpleMode() -> Bool {
        guard simpleModeSupported else { return false }
        let def = (simpleModeCap["default"] as? Bool) == true
        if let v = jsonStore.get("ui.simpleMode", fallback: def) as? Bool { return v }
        return def
    }

    public func setSimpleMode(_ enabled: Bool, save: Bool = true) throws {
        jsonStore.set("ui.simpleMode", value: enabled)
        if save { try jsonStore.save() }
    }

    public func isTabHiddenBySimpleMode(_ tabId: String) -> Bool {
        guard getSimpleMode() else { return false }
        let hidden = (simpleModeCap["hiddenTabs"] as? [String]) ?? []
        return hidden.contains(tabId)
    }

    public func isControlHiddenBySimpleMode(_ controlId: String) -> Bool {
        guard getSimpleMode() else { return false }
        let hidden = (simpleModeCap["hiddenControls"] as? [String]) ?? []
        return hidden.contains(controlId)
    }

    public func effectiveHostingRuleDefault(_ rule: HostingRuleSpec, modeId: String) -> Any? {
        if !rule.modeDefaults.isEmpty {
            if let specific = rule.modeDefaults[modeId] { return specific }
            if let wildcard = rule.modeDefaults["*"] { return wildcard }
        }
        return rule.defaultValue
    }

    public func getHostingMode() -> String {
        guard let hosting = manifest.hosting, let first = hosting.modes.first else { return "" }
        if let val = jsonStore.get("hosting.mode", fallback: first.id) as? String,
           hosting.modes.contains(where: { $0.id == val }) {
            return val
        }
        return first.id
    }

    public func setHostingMode(_ modeId: String, save: Bool = true) throws {
        let oldMode = getHostingMode()
        if let hosting = manifest.hosting, oldMode != modeId {
            for rule in hosting.rules where !rule.modeDefaults.isEmpty {
                let oldDef = effectiveHostingRuleDefault(rule, modeId: oldMode)
                let newDef = effectiveHostingRuleDefault(rule, modeId: modeId)
                let rk = "hosting.rule.\(rule.key)"
                if !jsonStore.data.keys.contains(rk) || JsonValues.equals(jsonStore.data[rk], oldDef) {
                    jsonStore.set(rk, value: newDef, ephemeral: false)
                }
            }
        }
        jsonStore.set("hosting.mode", value: modeId, ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingWorld() -> String {
        guard let hosting = manifest.hosting, let first = hosting.worlds.first else { return "" }
        if let val = jsonStore.get("hosting.world", fallback: first.id) as? String,
           hosting.worlds.contains(where: { $0.id == val }) {
            return val
        }
        return first.id
    }

    public func setHostingWorld(_ worldId: String, save: Bool = true) throws {
        jsonStore.set("hosting.world", value: worldId, ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingRule(_ ruleKey: String) -> Any? {
        var def: Any? = nil
        if let hosting = manifest.hosting, let rule = hosting.rules.first(where: { $0.key == ruleKey }) {
            def = effectiveHostingRuleDefault(rule, modeId: getHostingMode())
        }
        return jsonStore.get("hosting.rule.\(ruleKey)", fallback: def)
    }

    public func setHostingRule(_ ruleKey: String, value: Any?, save: Bool = true) throws {
        jsonStore.set("hosting.rule.\(ruleKey)", value: value, ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingRoomName() -> String {
        return jsonStore.get("hosting.room_name") as? String ?? ""
    }

    public func setHostingRoomName(_ value: String, save: Bool = true) throws {
        jsonStore.set("hosting.room_name", value: String(value.prefix(64)), ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingVisibility() -> String {
        let v = jsonStore.get("hosting.visibility") as? String ?? "anyone"
        return (v == "anyone" || v == "friends" || v == "local") ? v : "anyone"
    }

    public func setHostingVisibility(_ value: String, save: Bool = true) throws {
        let v = (value == "anyone" || value == "friends" || value == "local") ? value : "anyone"
        jsonStore.set("hosting.visibility", value: v, ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingPort() -> Int {
        let defPort = manifest.hosting?.sessionFields.defaultPort ?? 27777
        if let p = JsonValues.asInt(jsonStore.get("hosting.port", fallback: defPort)), p >= 1 && p <= 65535 {
            return p
        }
        return defPort
    }

    public func setHostingPort(_ value: Int, save: Bool = true) throws {
        let p = max(1, min(65535, value))
        jsonStore.set("hosting.port", value: p, ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingSaveSlot() -> String {
        return jsonStore.get("hosting.save_slot") as? String ?? ""
    }

    public func setHostingSaveSlot(_ value: String, save: Bool = true) throws {
        jsonStore.set("hosting.save_slot", value: String(value.prefix(32)), ephemeral: false)
        if save { try jsonStore.save() }
    }

    public func getHostingRoomCode() -> String {
        return memory["hosting_room_code"] as? String ?? ""
    }

    public func setHostingRoomCode(_ value: String) {
        memory["hosting_room_code"] = String(value.prefix(32))
    }

    public func getHostingPassword() -> String {
        return memory["hosting_password"] as? String ?? ""
    }

    public func setHostingPassword(_ value: String) {
        memory["hosting_password"] = String(value.prefix(64))
    }

    @discardableResult
    public func restoreHostingDefaults(save: Bool = true) throws -> Bool {
        guard let hosting = manifest.hosting else { return false }
        let defMode = hosting.modes.first?.id ?? ""
        if let first = hosting.modes.first {
            jsonStore.set("hosting.mode", value: first.id, ephemeral: false)
        }
        if let first = hosting.worlds.first {
            jsonStore.set("hosting.world", value: first.id, ephemeral: false)
        }
        jsonStore.set("hosting.room_name", value: "", ephemeral: false)
        jsonStore.set("hosting.visibility", value: "anyone", ephemeral: false)
        jsonStore.set("hosting.port", value: hosting.sessionFields.defaultPort, ephemeral: false)
        jsonStore.set("hosting.save_slot", value: "", ephemeral: false)
        memory.removeValue(forKey: "hosting_room_code")
        memory.removeValue(forKey: "hosting_password")
        for rule in hosting.rules {
            jsonStore.set("hosting.rule.\(rule.key)", value: effectiveHostingRuleDefault(rule, modeId: defMode), ephemeral: false)
        }
        if save { try jsonStore.save() }
        return true
    }

    @discardableResult
    public func restoreTabDefaults(_ tabId: String, save: Bool = true) throws -> Bool {
        guard let tab = manifest.tab(id: tabId), tab.restoreDefaults else { return false }
        if tab.kind == "hosting" || tab.kind == "multiplayer" {
            return try restoreHostingDefaults(save: save)
        }
        var touchedJson = false
        var touchedReg = false
        var touchedIni = Set<URL>()
        for sec in tab.sections {
            for ctrl in sec.controls {
                if !ctrl.hasDefault && ctrl.type != "text" && ctrl.type != "secret" && ctrl.type != "ordered_list" && ctrl.type != "rebind_table" && ctrl.type != "controller_diagram" { continue }
                if ctrl.type == "action_row" || ctrl.type == "info_row" || ctrl.type == "subtitle_preview" || ctrl.type == "radial_wheel_preview" { continue }
                let defVal: Any? = (ctrl.type == "rebind_table" && !ctrl.actions.isEmpty) ? InputNames.defaultBindingsMap(ctrl.actions) : ctrl.defaultValue
                guard let bind = ctrl.bind else {
                    if ctrl.id == "appearance" {
                        try launcherState.setAppearance((defVal as? String) ?? "system", save: save)
                    } else if ctrl.id == "language" {
                        try launcherState.setLanguage((defVal as? String) ?? "auto", save: save)
                    } else if ctrl.id == "update_channel" {
                        let fallbackChannel = LauncherState.defaultUpdateChannel(productVersion: manifest.productVersion)
                        var targetChannel = (defVal as? String) ?? fallbackChannel
                        if targetChannel == "stable" && fallbackChannel == "prerelease" {
                            targetChannel = fallbackChannel
                        }
                        try launcherState.setUpdateChannel(targetChannel, save: save)
                    } else if ctrl.id == "check_updates_on_start" {
                        try launcherState.setCheckUpdatesOnStart(JsonValues.asBool(defVal) ?? true, save: save)
                    } else if let def = defVal {
                        memory[ctrl.id] = def
                    } else {
                        memory.removeValue(forKey: ctrl.id)
                    }
                    continue
                }
                if ctrl.type == "secret" {
                    if let def = defVal { memory[ctrl.id] = def } else { memory.removeValue(forKey: ctrl.id) }
                    continue
                }
                let driver = (bind["driver"] as? String) ?? ""
                if driver == "adapter" {
                    let storage = (bind["storage"] as? String) ?? "memory"
                    let settingKey = (bind["settingKey"] as? String) ?? ctrl.id
                    let prev = getValue(ctrl.id)
                    if storage == "launcher_json" {
                        jsonStore.set(settingKey, value: defVal, ephemeral: false)
                        touchedJson = true
                    } else if let def = defVal {
                        memory[ctrl.id] = def
                    } else {
                        memory.removeValue(forKey: ctrl.id)
                    }
                    if let runner = adapterRunner {
                        let res = try runner.invoke(
                            hook: "on_setting_changed",
                            gameDir: gameDir.path,
                            dataDir: dataDir.path,
                            settings: allSettingsSnapshot(includeSecrets: false),
                            payload: [
                                "settingKey": settingKey,
                                "value": defVal ?? NSNull(),
                                "controller": buildControllerContext(),
                            ],
                            secrets: collectSecretValues()
                        )
                        if !res.ok {
                            if storage == "launcher_json" {
                                jsonStore.set(settingKey, value: prev, ephemeral: false)
                            } else if let prev {
                                memory[ctrl.id] = prev
                            } else {
                                memory.removeValue(forKey: ctrl.id)
                            }
                            throw AdapterError(res.errorMessage ?? "on_setting_changed failed for \(ctrl.id)")
                        }
                    }
                } else if driver == "launcher_json", let key = bind["key"] as? String {
                    let eph = JsonValues.asBool(bind["ephemeral"]) == true
                    jsonStore.set(key, value: defVal, ephemeral: eph)
                    if !eph { touchedJson = true }
                } else if driver == "launch_plan" {
                    if JsonValues.asBool(bind["ephemeral"]) == true {
                        if let def = defVal { memory[ctrl.id] = def } else { memory.removeValue(forKey: ctrl.id) }
                    } else {
                        jsonStore.set("launch_plan.\(ctrl.id)", value: defVal, ephemeral: false)
                        touchedJson = true
                    }
                } else if driver == "ini",
                          let file = bind["file"] as? String,
                          let section = bind["section"] as? String,
                          let key = bind["key"] as? String {
                    let base = (bind["base"] as? String) ?? "game_dir"
                    let ini = try iniFor(file, base: base)
                    let fmt = (bind["format"] as? String) ?? "string"
                    let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
                    let invert = JsonValues.asBool(bind["invert"]) == true
                    ini.setTyped(section: section, key: key, value: defVal, format: fmt, scale: scale, invert: invert)
                    touchedIni.insert(ini.url)
                } else if driver == "registry",
                          let rk = bind["key"] as? String,
                          let rv = bind["value"] as? String {
                    try registryStore.setTyped(
                        hive: (bind["hive"] as? String) ?? "HKCU",
                        view: (bind["view"] as? String) ?? "default",
                        key: rk,
                        valueName: rv,
                        value: defVal,
                        valueType: (bind["valueType"] as? String) ?? "string"
                    )
                    touchedReg = true
                } else {
                    if let def = defVal { memory[ctrl.id] = def } else { memory.removeValue(forKey: ctrl.id) }
                }
            }
        }
        if save {
            if touchedJson { try jsonStore.save() }
            if touchedReg { try registryStore.save() }
            for url in touchedIni { try iniDrivers[url]?.save() }
        }
        return true
    }

    public func allSettingsSnapshot(includeSecrets: Bool = false) -> [String: Any] {
        var snap: [String: Any] = [:]
        for (cid, ctrl) in manifest.controlsById {
            if ctrl.type == "secret" && !includeSecrets { continue }
            if ctrl.type == "action_row" || ctrl.type == "info_row" || ctrl.type == "subtitle_preview" || ctrl.type == "radial_wheel_preview" { continue }
            if let v = getValue(cid) { snap[cid] = v }
        }
        return snap
    }

    public func collectSecretMap() -> [String: String] {
        var secrets: [String: String] = [:]
        for (cid, ctrl) in manifest.controlsById where ctrl.type == "secret" {
            if let s = getValue(cid) as? String, !s.isEmpty { secrets[cid] = s }
        }
        for hk in ["hosting_room_code", "hosting_password"] {
            if let s = memory[hk] as? String, !s.isEmpty { secrets[hk] = s }
        }
        return secrets
    }

    public func collectSecretValues() -> [String] {
        Array(collectSecretMap().values)
    }

    public func buildHostingContext() -> [String: Any]? {
        guard let hosting = manifest.hosting else { return nil }
        let mode = getHostingMode()
        let world = getHostingWorld()
        var rules: [String: Any] = [:]
        for rule in hosting.rules {
            if !rule.modes.isEmpty && !rule.modes.contains(mode) { continue }
            rules[rule.key] = getHostingRule(rule.key) ?? NSNull()
        }
        return [
            "mode": mode,
            "world": world,
            "roomName": getHostingRoomName(),
            "visibility": getHostingVisibility(),
            "port": getHostingPort(),
            "saveSlot": getHostingSaveSlot(),
            "rules": rules
        ]
    }

    public func getPsyNetServerOverride() -> String {
        guard let val = jsonStore.get("psynet.listingServer", fallback: "") as? String else { return "" }
        return val.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    @discardableResult
    public func setPsyNetServerOverride(_ raw: String, save: Bool = true) throws -> Bool {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty {
            jsonStore.set("psynet.listingServer", value: "")
            if save { try jsonStore.save() }
            return true
        }
        guard let parsed = PsyNetClient.parseHostPort(text) else {
            return false
        }
        let formatted = parsed.0.contains(":") ? "[\(parsed.0)]:\(parsed.1)" : "\(parsed.0):\(parsed.1)"
        jsonStore.set("psynet.listingServer", value: formatted)
        if save { try jsonStore.save() }
        return true
    }

    public func buildLaunchSessionPayload(
        launchMode: String = "default",
        invite: [String: Any]? = nil,
        endpoint: PsyNetEndpoint? = nil,
        now: Date = Date()
    ) -> [String: Any]? {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              (mp["enabled"] as? Bool) == true else { return nil }
        let role: String
        if launchMode == "multiplayer_host" {
            role = "host"
        } else if launchMode == "multiplayer_join" || invite != nil {
            role = "join"
        } else if launchMode == "multiplayer_menu" {
            role = "menu"
        } else {
            return nil
        }
        guard let gameId = (mp["psynetGameId"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !gameId.isEmpty else { return nil }
        let pv = max(1, (mp["protocolVersion"] as? Int) ?? 1)
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        var payload: [String: Any] = [
            "schemaVersion": 1,
            "gameId": gameId,
            "protocolVersion": pv,
            "role": role,
            "createdAtUtc": fmt.string(from: now),
            "createdAtUnix": Int(now.timeIntervalSince1970),
            "ttlSeconds": Int(PsyNetFiles.sessionTtlSeconds)
        ]
        if role != "menu" {
            let ep = endpoint ?? PsyNetClient.discoverServer(
                capabilities: manifest.capabilities,
                dataDir: dataDir,
                serverOverride: getPsyNetServerOverride()
            )
            var host = ""
            var port = 0
            if role == "join", let inv = invite,
               let h = (inv["host"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
               !h.isEmpty,
               let p = JsonValues.asInt(inv["port"]), p >= 1, p <= 65535 {
                host = h
                port = p
            }
            if host.isEmpty || port <= 0 {
                if let ep = ep {
                    host = ep.host
                    port = ep.port
                } else if role == "host" {
                    let hp = getHostingPort()
                    host = "127.0.0.1"
                    port = (hp >= 1 && hp <= 65535) ? hp : PsyNetClient.defaultPort
                }
            }
            guard !host.isEmpty, port >= 1, port <= 65535 else { return nil }
            var room: [String: Any] = [:]
            let code: String
            if role == "join", let inv = invite, let c = inv["code"] as? String {
                code = c.trimmingCharacters(in: .whitespacesAndNewlines)
            } else {
                code = getHostingRoomCode().trimmingCharacters(in: .whitespacesAndNewlines)
            }
            if !code.isEmpty && code.count <= 32 {
                room["code"] = code
            }
            if role == "host" {
                let rname = getHostingRoomName().trimmingCharacters(in: .whitespacesAndNewlines)
                if !rname.isEmpty { room["name"] = String(rname.prefix(64)) }
                room["public"] = getHostingVisibility() == "anyone"
                room["hasPassword"] = !getHostingPassword().isEmpty
            } else {
                if !getHostingPassword().isEmpty {
                    room["hasPassword"] = true
                }
                if let inv = invite,
                   let fp = (inv["fingerprint"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
                   !fp.isEmpty {
                    room["fingerprint"] = fp
                }
            }
            payload["server"] = ["host": host, "port": port]
            payload["room"] = room
        }
        if role == "host", let hctx = buildHostingContext() {
            let mode = (hctx["mode"] as? String) ?? ""
            if !mode.isEmpty {
                var safeRules: [String: Any] = [:]
                if let rules = hctx["rules"] as? [String: Any] {
                    for (k, v) in rules {
                        if !PsyNetFiles.hasSensitiveKey([k: v]) {
                            safeRules[k] = v
                        }
                    }
                }
                var hdoc: [String: Any] = [
                    "mode": mode,
                    "world": (hctx["world"] as? String) ?? "",
                    "rules": safeRules
                ]
                let vis = (hctx["visibility"] as? String) ?? ""
                if vis == "anyone" || vis == "friends" || vis == "local" {
                    hdoc["visibility"] = vis
                }
                let hport = getHostingPort()
                if hport >= 1 && hport <= 65535 {
                    hdoc["port"] = hport
                }
                let slot = getHostingSaveSlot().trimmingCharacters(in: .whitespacesAndNewlines)
                if !slot.isEmpty {
                    hdoc["saveSlot"] = String(slot.prefix(64))
                }
                payload["hosting"] = hdoc
            }
        }
        return payload
    }

    public func assembleLaunchPlan(
        adapterRunner: GameAdapterRunner?,
        launchMode: String = "default",
        invite: [String: Any]? = nil
    ) throws -> LaunchPlan {
        var executable = ""
        var args: [String] = []
        var cwd = gameDir.path
        var env: [String: String] = [:]
        var secretEnv: [String: String] = [:]
        var unsetEnv: [String] = []
        var gamescope: [String: Any]? = nil
        var warnings: [String] = []

        if let adapterRunner {
            let secretMap = collectSecretMap()
            var payload: [String: Any] = [
                "launchMode": launchMode.isEmpty ? "default" : launchMode,
                "controller": buildControllerContext(),
            ]
            if !launcherState.preferredRuntime.isEmpty { payload["runtime"] = launcherState.preferredRuntime }
            if let hostingCtx = buildHostingContext() { payload["hosting"] = hostingCtx }
            if let invite { payload["invite"] = invite }
            if !secretMap.isEmpty { payload["secrets"] = secretMap }
            let res = try adapterRunner.invoke(
                hook: "build_launch_plan",
                gameDir: gameDir.path,
                dataDir: dataDir.path,
                settings: allSettingsSnapshot(includeSecrets: false),
                payload: payload,
                secrets: Array(secretMap.values)
            )
            guard res.ok, let body = res.result else {
                throw AdapterError(res.errorMessage ?? "build_launch_plan failed")
            }
            executable = (body["executable"] as? String) ?? ""
            let rawArgs = (body["args"] as? [String]) ?? []
            if let bodyCwd = body["cwd"] as? String, !bodyCwd.isEmpty { cwd = bodyCwd }
            var rawEnv: [String: String] = [:]
            if let bodyEnv = body["env"] as? [String: Any] {
                for (k, v) in bodyEnv { rawEnv[k] = String(describing: v) }
            }
            if let bodySecretEnv = body["secretEnv"] as? [String: Any] {
                for (k, v) in bodySecretEnv { secretEnv[k] = String(describing: v) }
            }
            if let bodyUnset = body["unsetEnv"] as? [Any] {
                for u in bodyUnset {
                    let name = String(describing: u).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !name.isEmpty && !unsetEnv.contains(name) { unsetEnv.append(name) }
                }
            }
            if let bodyGs = body["gamescope"] as? [String: Any] {
                gamescope = bodyGs
            }
            func secretLeaked(_ secVal: String, in cand: String) -> Bool {
                if secVal.count >= 4 {
                    return cand.contains(secVal)
                }
                return cand == secVal || cand.hasSuffix("=" + secVal)
            }
            let gsExtra = (gamescope?["extraArgs"] as? [Any])?.map { String(describing: $0) } ?? []
            let gsInner = (gamescope?["innerEnv"] as? [String: Any])?.values.map { String(describing: $0) } ?? []
            for secVal in secretMap.values where !secVal.isEmpty {
                if rawArgs.contains(where: { secretLeaked(secVal, in: $0) }) ||
                    rawEnv.values.contains(where: { secretLeaked(secVal, in: $0) }) ||
                    unsetEnv.contains(where: { secretLeaked(secVal, in: $0) }) ||
                    gsExtra.contains(where: { secretLeaked(secVal, in: $0) }) ||
                    gsInner.contains(where: { secretLeaked(secVal, in: $0) }) {
                    throw AdapterError("Adapter launch plan leaked a secret value into args or env")
                }
            }
            args = rawArgs
            for (k, v) in rawEnv { env[k] = v }
            warnings = (body["preflightWarnings"] as? [String]) ?? []
        }

        func splitArgTemplate(_ text: String) -> [String] {
            var tokens: [String] = []
            var cur = ""
            var quote: Character? = nil
            var hasTok = false
            let chars = Array(text)
            var i = 0
            while i < chars.count {
                let ch = chars[i]
                if let q = quote {
                    if ch == q {
                        quote = nil
                    } else if ch == "\\" && q == "\"" && i + 1 < chars.count {
                        i += 1
                        cur.append(chars[i])
                    } else {
                        cur.append(ch)
                    }
                } else if ch == "\"" || ch == "'" {
                    quote = ch
                    hasTok = true
                } else if ch.isWhitespace {
                    if hasTok || !cur.isEmpty {
                        tokens.append(cur)
                        cur = ""
                        hasTok = false
                    }
                } else if ch == "\\" && i + 1 < chars.count {
                    i += 1
                    cur.append(chars[i])
                    hasTok = true
                } else {
                    cur.append(ch)
                    hasTok = true
                }
                i += 1
            }
            if quote != nil {
                return text.split(whereSeparator: { $0.isWhitespace }).map(String.init)
            }
            if hasTok || !cur.isEmpty {
                tokens.append(cur)
            }
            return tokens.filter { !$0.isEmpty }
        }

        for tab in manifest.tabs {
            for sec in tab.sections {
                for ctrl in sec.controls {
                    guard let bind = ctrl.bind, ctrl.type != "secret", (bind["driver"] as? String) == "launch_plan" else { continue }
                    let val = getValue(ctrl.id)
                    if let envVar = bind["envVar"] as? String, !envVar.isEmpty {
                        if let b = val.flatMap(JsonValues.asBool) {
                            env[envVar] = b ? "1" : "0"
                        } else if let v = val {
                            env[envVar] = String(describing: v)
                        }
                    }
                    if let arg = bind["arg"] as? String, !arg.isEmpty {
                        if let b = val.flatMap(JsonValues.asBool) {
                            if b && !args.contains(arg) { args.append(arg) }
                        } else if let v = val, !String(describing: v).isEmpty && !args.contains(arg) {
                            args.append(arg)
                        }
                    }
                    if let tpl = bind["argTemplate"] as? String, !tpl.isEmpty, let v = val {
                        let vs = String(describing: v)
                        if !vs.isEmpty {
                            let rendered = tpl.replacingOccurrences(of: "{value}", with: vs)
                            for tok in splitArgTemplate(rendered) {
                                args.append(tok)
                            }
                        }
                    }
                }
            }
        }
        if let ctrlCap = manifest.capabilities["controller"] as? [String: Any],
           JsonValues.asBool(ctrlCap["injectSdlGamecontrollerConfig"]) == true {
            let swapSetting = ((ctrlCap["sdlSwapAbxySetting"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let swapAbxy = !swapSetting.isEmpty && (getValue(swapSetting).flatMap(JsonValues.asBool) == true)
            let existingSdl = env["SDL_GAMECONTROLLERCONFIG"] ?? ProcessInfo.processInfo.environment["SDL_GAMECONTROLLERCONFIG"]
            env["SDL_GAMECONTROLLERCONFIG"] = ControllerNavProcessor.mergeSdlGamecontrollerConfig(
                existing: existingSdl,
                extra: ControllerNavProcessor.buildSdlGamecontrollerConfig(swapAbxy: swapAbxy)
            )
        }
        return LaunchPlan(
            executable: executable,
            args: args,
            cwd: cwd,
            env: env,
            preflightWarnings: warnings,
            secretEnv: secretEnv,
            unsetEnv: unsetEnv,
            gamescope: gamescope
        )
    }
}

public enum PsyNetFiles {
    public static let sessionFilename = "psynet-session.json"
    public static let statusFilename = "psynet-status.json"
    public static let maxBytes = 65536
    public static let sessionTtlSeconds: TimeInterval = 300
    public static let statusTtlSeconds: TimeInterval = 60
    public static let validRoles: Set<String> = ["host", "join", "menu"]
    public static let validStates: Set<String> = ["idle", "connecting", "in_room", "hosting", "connected", "error", "failed", "disconnected"]
    public static let validVisibilities: Set<String> = ["anyone", "friends", "local"]
    private static let statusKeyAliases: [String: String] = [
        "game_id": "gameId",
        "room_code": "roomCode",
        "max_players": "maxPlayers",
        "error_code": "errorCode",
        "updated_at_unix": "updatedAtUnix"
    ]

    static func hasSensitiveKey(_ obj: Any) -> Bool {
        if let dict = obj as? [String: Any] {
            for (k, v) in dict {
                let kl = k.lowercased()
                if kl != "haspassword" && (kl.contains("password") || kl.contains("passcode") || kl.contains("secret") || kl.contains("token")) {
                    return true
                }
                if hasSensitiveKey(v) { return true }
            }
        } else if let arr = obj as? [Any] {
            for item in arr {
                if hasSensitiveKey(item) { return true }
            }
        }
        return false
    }

    private static func parseUtc(_ raw: Any?) -> Date? {
        guard let s = raw as? String else { return nil }
        let trimmed = s.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return nil }
        let fmtFrac = ISO8601DateFormatter()
        fmtFrac.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = fmtFrac.date(from: trimmed) { return d }
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        return fmt.date(from: trimmed)
    }

    private static let allowedSessionKeys: Set<String> = [
        "schemaVersion", "gameId", "protocolVersion", "role", "server", "room", "hosting", "createdAtUtc", "createdAtUnix", "ttlSeconds"
    ]
    private static let allowedHostingKeys: Set<String> = ["mode", "world", "rules", "visibility", "port", "saveSlot"]
    private static let allowedStatusRawKeys: Set<String> = [
        "schemaVersion", "gameId", "game_id", "state", "roomCode", "room_code", "players", "maxPlayers", "max_players", "errorCode", "error_code", "updatedAtUtc", "updatedAtUnix", "updated_at_unix"
    ]

    private static func isValidGameId(_ gameId: String, maxLen: Int = 16) -> Bool {
        guard !gameId.isEmpty && gameId.count <= maxLen else { return false }
        return gameId.unicodeScalars.allSatisfy { sc in
            (sc.value >= 97 && sc.value <= 122) || (sc.value >= 48 && sc.value <= 57) || sc == "_" || sc == "-"
        }
    }

    public static func validateSession(
        _ doc: Any?,
        maxAgeSeconds: TimeInterval = sessionTtlSeconds,
        now: Date = Date(),
        requireCreatedUtc: Bool = false
    ) -> [String: Any]? {
        guard let dict = doc as? [String: Any], !hasSensitiveKey(dict) else { return nil }
        guard Set(dict.keys).isSubset(of: allowedSessionKeys) else { return nil }
        guard JsonValues.asInt(dict["schemaVersion"]) == 1 else { return nil }
        guard let gameId = dict["gameId"] as? String, isValidGameId(gameId, maxLen: 16) else { return nil }
        guard let pv = JsonValues.asInt(dict["protocolVersion"]), pv >= 1 else { return nil }
        guard let role = dict["role"] as? String, validRoles.contains(role) else { return nil }
        let needServerRoom = (role == "host" || role == "join")
        if needServerRoom || dict["server"] != nil {
            guard let server = dict["server"] as? [String: Any] else { return nil }
            guard let host = server["host"] as? String, !host.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return nil }
            guard let port = JsonValues.asInt(server["port"]), port >= 1 && port <= 65535 else { return nil }
        }
        if needServerRoom || dict["room"] != nil {
            guard let room = dict["room"] as? [String: Any] else { return nil }
            let allowedRoomKeys: Set<String> = ["code", "name", "public", "hasPassword", "fingerprint"]
            guard Set(room.keys).isSubset(of: allowedRoomKeys) else { return nil }
            if let code = room["code"] {
                guard let s = code as? String, !s.isEmpty, s.count <= 32 else { return nil }
            }
            if let name = room["name"] {
                guard let s = name as? String, !s.isEmpty, s.count <= 64 else { return nil }
            }
            if let pub = room["public"] {
                guard pub is Bool else { return nil }
            }
            if let hasPw = room["hasPassword"] {
                guard hasPw is Bool else { return nil }
            }
            if let fpObj = room["fingerprint"] {
                guard let fp = fpObj as? String, !fp.isEmpty, fp.count <= 128 else { return nil }
                let ok = fp.unicodeScalars.allSatisfy { s in
                    (s.value >= 65 && s.value <= 90) || (s.value >= 97 && s.value <= 122) ||
                    (s.value >= 48 && s.value <= 57) || s.value == 58 || s.value == 95 || s.value == 45
                }
                if !ok { return nil }
            }
        }
        if let hObj = dict["hosting"] {
            guard let hosting = hObj as? [String: Any], Set(hosting.keys).isSubset(of: allowedHostingKeys) else { return nil }
            guard let mode = hosting["mode"] as? String, !mode.isEmpty else { return nil }
            guard hosting["world"] is String else { return nil }
            guard hosting["rules"] is [String: Any] else { return nil }
            if let visObj = hosting["visibility"] {
                guard let vis = visObj as? String, validVisibilities.contains(vis) else { return nil }
            }
            if let portObj = hosting["port"] {
                guard let hp = JsonValues.asInt(portObj), hp >= 1 && hp <= 65535 else { return nil }
            }
            if let slotObj = hosting["saveSlot"] {
                guard let slot = slotObj as? String, slot.count <= 64 else { return nil }
            }
        }
        var createdUnix: Int? = nil
        if let cuObj = dict["createdAtUnix"] {
            guard let cu = JsonValues.asInt(cuObj), cu >= 0 else { return nil }
            createdUnix = cu
        }
        var ttlOverride: TimeInterval? = nil
        if let tvObj = dict["ttlSeconds"] {
            guard let tv = JsonValues.asInt(tvObj), tv >= 1 && tv <= 86400 else { return nil }
            ttlOverride = TimeInterval(tv)
        }
        var created = parseUtc(dict["createdAtUtc"])
        if requireCreatedUtc && created == nil { return nil }
        if created == nil, let cu = createdUnix {
            created = Date(timeIntervalSince1970: TimeInterval(cu))
        }
        guard let createdDate = created else { return nil }
        if maxAgeSeconds > 0 {
            let effectiveTtl = ttlOverride.map { min(maxAgeSeconds, $0) } ?? maxAgeSeconds
            if now.timeIntervalSince(createdDate) > effectiveTtl {
                return nil
            }
        }
        return dict
    }

    public static func validateStatus(_ doc: Any?, maxAgeSeconds: TimeInterval = statusTtlSeconds, now: Date = Date()) -> [String: Any]? {
        guard let dict = doc as? [String: Any], !hasSensitiveKey(dict) else { return nil }
        guard Set(dict.keys).isSubset(of: allowedStatusRawKeys) else { return nil }
        var norm: [String: Any] = [:]
        for (k, v) in dict {
            let canon = statusKeyAliases[k] ?? k
            if norm[canon] == nil || k == canon {
                norm[canon] = v
            }
        }
        guard JsonValues.asInt(norm["schemaVersion"]) == 1 else { return nil }
        if let gidObj = norm["gameId"] {
            guard let gid = gidObj as? String, isValidGameId(gid, maxLen: 32) else { return nil }
        }
        guard let state = norm["state"] as? String, validStates.contains(state) else { return nil }
        guard let players = JsonValues.asInt(norm["players"]), players >= 0 else { return nil }
        guard let maxPlayers = JsonValues.asInt(norm["maxPlayers"]), maxPlayers >= 0 else { return nil }
        var updatedUnix: Int? = nil
        if let uuObj = norm["updatedAtUnix"] {
            guard let uu = JsonValues.asInt(uuObj), uu >= 0 else { return nil }
            updatedUnix = uu
        }
        var updated = parseUtc(norm["updatedAtUtc"])
        if updated == nil, let uu = updatedUnix {
            updated = Date(timeIntervalSince1970: TimeInterval(uu))
        }
        guard let updatedDate = updated else { return nil }
        if maxAgeSeconds > 0 && now.timeIntervalSince(updatedDate) > maxAgeSeconds {
            return nil
        }
        return norm
    }

    public static func formatStatus(_ status: [String: Any]?, uiStrings: [String: String]) -> String {
        guard let status else { return "" }
        let state = (status["state"] as? String) ?? ""
        let players = JsonValues.asInt(status["players"]).map(String.init) ?? "0"
        let maxPlayers = JsonValues.asInt(status["maxPlayers"]).map(String.init) ?? "0"
        let room = (status["roomCode"] as? String) ?? ""
        switch state {
        case "connecting":
            return ManifestLoader.uiText(uiStrings, "ui.psynet.status.connecting")
        case "hosting":
            return ManifestLoader.uiText(uiStrings, "ui.psynet.status.hosting", ["room": room, "players": players, "max": maxPlayers])
        case "in_room":
            return ManifestLoader.uiText(uiStrings, "ui.psynet.status.in_room", ["room": room, "players": players, "max": maxPlayers])
        case "connected":
            return ManifestLoader.uiText(uiStrings, "ui.psynet.status.connected", ["players": players, "max": maxPlayers])
        case "error", "failed":
            let codeRaw = (status["errorCode"] as? String) ?? ""
            let code = codeRaw.isEmpty ? state : codeRaw
            return ManifestLoader.uiText(uiStrings, "ui.psynet.status.error", ["code": code])
        default:
            return ""
        }
    }

    @discardableResult
    public static func writeSession(dataDir: URL, session: [String: Any]) throws -> URL {
        guard validateSession(session, maxAgeSeconds: 0, requireCreatedUtc: true) != nil else {
            throw NSError(domain: "PsyNetFiles", code: 1, userInfo: [NSLocalizedDescriptionKey: "Invalid psynet-session.json payload"])
        }
        let data = try JSONSerialization.data(withJSONObject: session, options: [.prettyPrinted, .sortedKeys])
        guard var text = String(data: data, encoding: .utf8) else {
            throw NSError(domain: "PsyNetFiles", code: 2, userInfo: [NSLocalizedDescriptionKey: "UTF-8 encoding failed"])
        }
        text += "\n"
        guard text.utf8.count <= maxBytes else {
            throw NSError(domain: "PsyNetFiles", code: 3, userInfo: [NSLocalizedDescriptionKey: "psynet-session.json exceeds 65536 byte limit"])
        }
        let target = dataDir.appendingPathComponent(sessionFilename)
        try AtomicFiles.writeText(text, to: target)
        do {
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: target.path)
        } catch {
            try? FileManager.default.removeItem(at: target)
            throw error
        }
        return target
    }

    private static func readBoundedJson(_ url: URL) -> Any? {
        let fm = FileManager.default
        guard let attrs = try? fm.attributesOfItem(atPath: url.path) else { return nil }
        if (attrs[.type] as? FileAttributeType) == .typeSymbolicLink { return nil }
        if let size = attrs[.size] as? NSNumber, size.intValue > maxBytes { return nil }
        guard let data = try? Data(contentsOf: url), data.count <= maxBytes else { return nil }
        return try? JSONSerialization.jsonObject(with: data, options: [])
    }

    public static func readSession(dataDir: URL, maxAgeSeconds: TimeInterval = sessionTtlSeconds, now: Date = Date()) -> [String: Any]? {
        let raw = readBoundedJson(dataDir.appendingPathComponent(sessionFilename))
        return validateSession(raw, maxAgeSeconds: maxAgeSeconds, now: now)
    }

    @discardableResult
    public static func deleteSession(dataDir: URL) -> Bool {
        let target = dataDir.appendingPathComponent(sessionFilename)
        guard FileManager.default.fileExists(atPath: target.path) else { return false }
        do {
            try FileManager.default.removeItem(at: target)
            return true
        } catch {
            return false
        }
    }

    public static func readStatus(dataDir: URL, maxAgeSeconds: TimeInterval = statusTtlSeconds, now: Date = Date()) -> [String: Any]? {
        let raw = readBoundedJson(dataDir.appendingPathComponent(statusFilename))
        return validateStatus(raw, maxAgeSeconds: maxAgeSeconds, now: now)
    }
}

public enum RunningGameTracker {
    public static let recordFilename = "running-game.json"
    public static let playLockFilename = "play-instance.lock"
    private static let cacheLock = NSLock()
    private static var scanCache: [String: (Date, Bool)] = [:]

    public static func recordGameStarted(dataDir: URL, pid: Int32, exePath: String, bundleId: String = "") {
        guard pid > 0 else { return }
        var doc: [String: Any] = [
            "pid": Int(pid),
            "exe": exePath,
            "startedAtUnix": Int64(Date().timeIntervalSince1970),
        ]
        if !bundleId.isEmpty { doc["bundleId"] = bundleId }
        if let data = try? JSONSerialization.data(withJSONObject: doc, options: [.sortedKeys]) {
            try? FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try? data.write(to: dataDir.appendingPathComponent(recordFilename), options: .atomic)
        }
    }

    public static func clearGameRecord(dataDir: URL, pid: Int32 = 0) {
        let url = dataDir.appendingPathComponent(recordFilename)
        guard FileManager.default.fileExists(atPath: url.path) else { return }
        if pid > 0,
           let data = try? Data(contentsOf: url),
           let doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
           let savedPid = JsonValues.asInt(doc["pid"]),
           Int32(savedPid) != pid {
            return
        }
        try? FileManager.default.removeItem(at: url)
    }

    public static func tryAcquirePlayInstanceLock(dataDir: URL) -> Int32 {
        #if canImport(Darwin) || canImport(Glibc)
        let fm = FileManager.default
        try? fm.createDirectory(at: dataDir, withIntermediateDirectories: true)
        let path = dataDir.appendingPathComponent(playLockFilename).path
        let fd = open(path, O_CREAT | O_RDWR, S_IRUSR | S_IWUSR)
        guard fd >= 0 else { return -1 }
        if flock(fd, LOCK_EX | LOCK_NB) != 0 {
            close(fd)
            return -1
        }
        return fd
        #else
        return 0
        #endif
    }

    public static func releasePlayInstanceLock(_ fd: Int32) {
        #if canImport(Darwin) || canImport(Glibc)
        if fd >= 0 {
            _ = flock(fd, LOCK_UN)
            close(fd)
        }
        #endif
    }

    public static func readRecordedBundleId(dataDir: URL) -> String {
        let url = dataDir.appendingPathComponent(recordFilename)
        guard let data = try? Data(contentsOf: url),
              let doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
            return ""
        }
        return (doc["bundleId"] as? String) ?? ""
    }

    private static func isRecordProcessAlive(dataDir: URL) -> Bool {
        let url = dataDir.appendingPathComponent(recordFilename)
        guard let data = try? Data(contentsOf: url),
              let doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let pidInt = JsonValues.asInt(doc["pid"]),
              pidInt > 0 else {
            return false
        }
        let pid = Int32(pidInt)
        let recordedExe = ((doc["exe"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let recordedBundleId = ((doc["bundleId"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if recordedExe.isEmpty && recordedBundleId.isEmpty {
            return false
        }
        #if canImport(Darwin) || canImport(Glibc)
        guard kill(pid, 0) == 0 else { return false }
        #if canImport(AppKit)
        if !recordedBundleId.isEmpty,
           let app = NSRunningApplication(processIdentifier: pid) {
            if app.isTerminated { return false }
            if let bid = app.bundleIdentifier, !bid.isEmpty {
                return bid.caseInsensitiveCompare(recordedBundleId) == .orderedSame
            }
        }
        #endif
        if !recordedExe.isEmpty {
            var liveExe: String? = nil
            #if canImport(Darwin)
            var pathBuf = [CChar](repeating: 0, count: 4096)
            if proc_pidpath(pid, &pathBuf, UInt32(pathBuf.count)) > 0 {
                liveExe = String(cString: pathBuf)
            }
            #if canImport(AppKit)
            if liveExe == nil {
                liveExe = NSRunningApplication(processIdentifier: pid)?.executableURL?.path
            }
            #endif
            #elseif canImport(Glibc)
            liveExe = try? FileManager.default.destinationOfSymbolicLink(atPath: "/proc/\(pid)/exe")
            #endif
            if let liveExe, !liveExe.isEmpty {
                let normLive = URL(fileURLWithPath: liveExe).resolvingSymlinksInPath().standardizedFileURL.path
                let normRec = URL(fileURLWithPath: recordedExe).resolvingSymlinksInPath().standardizedFileURL.path
                if normLive.caseInsensitiveCompare(normRec) == .orderedSame {
                    return true
                }
            }
        }
        return false
        #else
        return false
        #endif
    }

    public static func isGameRunningExternally(
        dataDir: URL,
        gameDir: URL?,
        manifest: ResolvedManifest? = nil,
        adapterRunner: GameAdapterRunner? = nil,
        isDemo: Bool = false,
        bundleRunningCheck: ((String) -> Bool)? = nil,
        minScanIntervalSeconds: TimeInterval = 2.5
    ) -> Bool {
        if isDemo {
            return false
        }
        if isRecordProcessAlive(dataDir: dataDir) {
            return true
        }
        let cacheKey = "\(dataDir.path)|\(gameDir?.path ?? "")|\(isDemo ? 1 : 0)"
        let now = Date()
        cacheLock.lock()
        if let cached = scanCache[cacheKey], now.timeIntervalSince(cached.0) < minScanIntervalSeconds {
            cacheLock.unlock()
            return cached.1
        }
        cacheLock.unlock()

        var found = false
        if !isDemo, let bundleRunningCheck {
            var candidateIds: [String] = []
            if let recomp = manifest?.capabilities["recomp"] as? [String: Any],
               let bid = (recomp["bundleId"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines),
               !bid.isEmpty {
                candidateIds.append(bid)
            }
            let recBid = readRecordedBundleId(dataDir: dataDir)
            if !recBid.isEmpty && !candidateIds.contains(recBid) {
                candidateIds.append(recBid)
            }
            for bid in candidateIds where bundleRunningCheck(bid) {
                found = true
                break
            }
        }
        if !found, let adapterRunner {
            if let res = adapterRunner.invokeOptional(
                hook: "check_game_running",
                gameDir: gameDir?.path,
                dataDir: dataDir.path,
                timeoutMs: 3000
            ),
            res.ok,
            JsonValues.asBool(res.result?["running"]) == true {
                found = true
            }
        }
        cacheLock.lock()
        scanCache[cacheKey] = (now, found)
        cacheLock.unlock()
        return found
    }
}
