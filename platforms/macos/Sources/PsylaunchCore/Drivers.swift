import Foundation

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

public final class JsonStoreDriver {
    public let url: URL
    public let targetVersion: Int
    public let migrations: [[String: Any]]
    public private(set) var data: [String: Any]
    private var ephemeral: [String: Any] = [:]

    public init(url: URL, targetVersion: Int = 1, migrations: [[String: Any]] = []) {
        self.url = url
        self.targetVersion = max(1, targetVersion)
        self.migrations = migrations
        self.data = ["schemaVersion": max(1, targetVersion)]
        try? load()
    }

    public static func applyMigrations(
        _ input: [String: Any],
        targetVersion: Int,
        migrations: [[String: Any]]
    ) -> [String: Any] {
        var out = input
        var cur = JsonValues.asInt(out["schemaVersion"]) ?? 1
        var bySrc: [Int: [String: Any]] = [:]
        for mig in migrations {
            if let src = JsonValues.asInt(mig["fromVersion"]) {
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
                    if let key = op["key"] as? String, let mapping = op["mapping"] as? [String: Any], let curVal = out[key] {
                        let lookup = String(describing: curVal)
                        if let mapped = mapping[lookup] {
                            out[key] = mapped
                        }
                    }
                default:
                    break
                }
            }
            cur = JsonValues.asInt(mig["toVersion"]) ?? targetVersion
        }
        out["schemaVersion"] = cur >= targetVersion ? targetVersion : cur
        return out
    }

    public func load() throws {
        guard FileManager.default.fileExists(atPath: url.path) else {
            data = ["schemaVersion": targetVersion]
            return
        }
        let raw = try Data(contentsOf: url)
        guard let obj = try JSONSerialization.jsonObject(with: raw) as? [String: Any] else {
            data = ["schemaVersion": targetVersion]
            return
        }
        data = Self.applyMigrations(obj, targetVersion: targetVersion, migrations: migrations)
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

    public init(url: URL) {
        self.url = url
        load()
    }

    public func load() {
        lines = []
        guard FileManager.default.fileExists(atPath: url.path) else {
            newline = "\n"
            trailingNewline = true
            modDate = nil
            return
        }
        let attrs = try? FileManager.default.attributesOfItem(atPath: url.path)
        modDate = attrs?[.modificationDate] as? Date
        guard let data = try? Data(contentsOf: url), let raw = String(data: data, encoding: .utf8) else { return }
        newline = raw.contains("\r\n") ? "\r\n" : "\n"
        var normalized = raw.replacingOccurrences(of: "\r\n", with: "\n")
        trailingNewline = normalized.hasSuffix("\n")
        if trailingNewline { normalized.removeLast() }
        if !normalized.isEmpty || !raw.isEmpty {
            lines = normalized.components(separatedBy: "\n")
        }
    }

    public func reloadIfModified() -> Bool {
        guard FileManager.default.fileExists(atPath: url.path) else {
            if modDate != nil { load(); return true }
            return false
        }
        let attrs = try? FileManager.default.attributesOfItem(atPath: url.path)
        let current = attrs?[.modificationDate] as? Date
        if current != modDate {
            load()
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
                if inSection && !section.isEmpty {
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
        return line[line.index(after: eq)...].trimmingCharacters(in: .whitespaces)
    }

    public func setRaw(section: String, key: String, value: String) {
        let found = findLine(section: section, key: key)
        let entry = "\(key)=\(value)"
        if let idx = found.index {
            lines[idx] = entry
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

    public static func formatValue(_ value: Any?, format: String, scale: Double = 1.0) -> String {
        switch format {
        case "bool_01":
            return JsonValues.asBool(value) == true ? "1" : "0"
        case "bool_true_false":
            return JsonValues.asBool(value) == true ? "true" : "false"
        case "int":
            return String(Int(JsonValues.asNumber(value) ?? 0))
        case "float":
            let num = JsonValues.asNumber(value) ?? 0
            if num.rounded() == num { return String(Int(num)) }
            return String(format: "%g", num)
        case "scaled_int":
            let num = JsonValues.asNumber(value) ?? 0
            return String(Int((num * scale).rounded()))
        default:
            return value.map { String(describing: $0) } ?? ""
        }
    }

    public func getTyped(section: String, key: String, format: String, scale: Double = 1.0, fallback: Any? = nil) -> Any? {
        guard let raw = getRaw(section: section, key: key) else { return fallback }
        switch format {
        case "bool_01", "bool_true_false":
            switch raw.lowercased() {
            case "1", "true", "yes": return true
            case "0", "false", "no": return false
            default: return fallback
            }
        case "int":
            guard let d = Double(raw) else { return fallback }
            return Int(d)
        case "float":
            return Double(raw) ?? fallback
        case "scaled_int":
            guard scale != 0, let d = Double(raw) else { return fallback }
            return d / scale
        default:
            return raw
        }
    }

    public func setTyped(section: String, key: String, value: Any?, format: String, scale: Double = 1.0) {
        setRaw(section: section, key: key, value: Self.formatValue(value, format: format, scale: scale))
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

public final class RuntimeSession {
    public let manifest: ResolvedManifest
    public let dataDir: URL
    public let gameDir: URL
    public let jsonStore: JsonStoreDriver
    private var iniDrivers: [URL: IniDriver] = [:]
    private var memory: [String: Any] = [:]

    public init(manifest: ResolvedManifest, dataDir: URL, gameDir: URL) throws {
        self.manifest = manifest
        self.dataDir = dataDir.standardizedFileURL.resolvingSymlinksInPath()
        self.gameDir = gameDir.standardizedFileURL.resolvingSymlinksInPath()
        try FileManager.default.createDirectory(at: self.dataDir, withIntermediateDirectories: true)
        try FileManager.default.createDirectory(at: self.gameDir, withIntermediateDirectories: true)

        let schema = manifest.settingsSchema
        let storeRel = (schema["storeFile"] as? String) ?? "settings.json"
        let storeURL = try ManifestLoader.resolveSafePath(baseDir: self.dataDir, relPath: storeRel, fieldName: "settingsSchema.storeFile")
        let version = JsonValues.asInt(schema["version"]) ?? 1
        let migrations = (schema["migrations"] as? [[String: Any]]) ?? []
        self.jsonStore = JsonStoreDriver(url: storeURL, targetVersion: version, migrations: migrations)
    }

    private func iniFor(_ relFile: String) throws -> IniDriver {
        let url = try ManifestLoader.resolveSafePath(baseDir: gameDir, relPath: relFile, fieldName: "bind.file")
        if let existing = iniDrivers[url] { return existing }
        let created = IniDriver(url: url)
        iniDrivers[url] = created
        return created
    }

    public func reloadExternalEdits() -> Bool {
        var changed = false
        for drv in iniDrivers.values where drv.reloadIfModified() {
            changed = true
        }
        return changed
    }

    public func getValue(_ controlId: String) -> Any? {
        guard let ctrl = manifest.controlsById[controlId] else { return nil }
        guard let bind = ctrl.bind, ctrl.type != "secret" else {
            return memory[controlId] ?? ctrl.defaultValue
        }
        let driver = (bind["driver"] as? String) ?? ""
        if driver == "launcher_json", let key = bind["key"] as? String {
            return jsonStore.get(key, fallback: ctrl.defaultValue)
        }
        if driver == "ini",
           let file = bind["file"] as? String,
           let section = bind["section"] as? String,
           let key = bind["key"] as? String,
           let ini = try? iniFor(file) {
            let fmt = (bind["format"] as? String) ?? "string"
            let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
            return ini.getTyped(section: section, key: key, format: fmt, scale: scale, fallback: ctrl.defaultValue)
        }
        return memory[controlId] ?? ctrl.defaultValue
    }

    public func setValue(_ controlId: String, value: Any?, save: Bool = true) throws {
        guard let ctrl = manifest.controlsById[controlId] else {
            throw ManifestError("Unknown control id: \(controlId)")
        }
        guard let bind = ctrl.bind, ctrl.type != "secret" else {
            if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
            return
        }
        let driver = (bind["driver"] as? String) ?? ""
        if driver == "launcher_json", let key = bind["key"] as? String {
            let eph = JsonValues.asBool(bind["ephemeral"]) == true
            jsonStore.set(key, value: value, ephemeral: eph)
            if save && !eph { try jsonStore.save() }
        } else if driver == "ini",
                  let file = bind["file"] as? String,
                  let section = bind["section"] as? String,
                  let key = bind["key"] as? String {
            let ini = try iniFor(file)
            let fmt = (bind["format"] as? String) ?? "string"
            let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
            ini.setTyped(section: section, key: key, value: value, format: fmt, scale: scale)
            if save { try ini.save() }
        } else {
            if let value { memory[controlId] = value } else { memory.removeValue(forKey: controlId) }
        }
    }

    public func isControlEnabled(_ ctrl: ControlSpec) -> Bool {
        ManifestLoader.evaluatePredicate(ctrl.enabledWhen, getSetting: getValue, getCapability: manifest.capabilityEnabled)
    }

    @discardableResult
    public func restoreTabDefaults(_ tabId: String, save: Bool = true) throws -> Bool {
        guard let tab = manifest.tab(id: tabId), tab.restoreDefaults else { return false }
        var touchedJson = false
        var touchedIni = Set<URL>()
        for sec in tab.sections {
            for ctrl in sec.controls {
                if !ctrl.hasDefault && ctrl.type != "text" && ctrl.type != "secret" && ctrl.type != "ordered_list" { continue }
                if ctrl.type == "action_row" || ctrl.type == "rebind_table" { continue }
                guard let bind = ctrl.bind, ctrl.type != "secret" else {
                    if let def = ctrl.defaultValue { memory[ctrl.id] = def } else { memory.removeValue(forKey: ctrl.id) }
                    continue
                }
                let driver = (bind["driver"] as? String) ?? ""
                if driver == "launcher_json", let key = bind["key"] as? String {
                    let eph = JsonValues.asBool(bind["ephemeral"]) == true
                    jsonStore.set(key, value: ctrl.defaultValue, ephemeral: eph)
                    if !eph { touchedJson = true }
                } else if driver == "ini",
                          let file = bind["file"] as? String,
                          let section = bind["section"] as? String,
                          let key = bind["key"] as? String {
                    let ini = try iniFor(file)
                    let fmt = (bind["format"] as? String) ?? "string"
                    let scale = JsonValues.asNumber(bind["scale"]) ?? 1.0
                    ini.setTyped(section: section, key: key, value: ctrl.defaultValue, format: fmt, scale: scale)
                    touchedIni.insert(ini.url)
                } else {
                    if let def = ctrl.defaultValue { memory[ctrl.id] = def } else { memory.removeValue(forKey: ctrl.id) }
                }
            }
        }
        if save {
            if touchedJson { try jsonStore.save() }
            for url in touchedIni { try iniDrivers[url]?.save() }
        }
        return true
    }

    public func allSettingsSnapshot(includeSecrets: Bool = false) -> [String: Any] {
        var snap: [String: Any] = [:]
        for (cid, ctrl) in manifest.controlsById {
            if ctrl.type == "secret" && !includeSecrets { continue }
            if ctrl.type == "action_row" { continue }
            if let v = getValue(cid) { snap[cid] = v }
        }
        return snap
    }

    public func collectSecretValues() -> [String] {
        var secrets: [String] = []
        for (cid, ctrl) in manifest.controlsById where ctrl.type == "secret" {
            if let s = getValue(cid) as? String, !s.isEmpty { secrets.append(s) }
        }
        return secrets
    }

    public func assembleLaunchPlan(adapterRunner: GameAdapterRunner?) throws -> LaunchPlan {
        var executable = ""
        var args: [String] = []
        var cwd = gameDir.path
        var env: [String: String] = [:]
        var warnings: [String] = []

        if let adapterRunner {
            let res = try adapterRunner.invoke(
                hook: "build_launch_plan",
                gameDir: gameDir.path,
                dataDir: dataDir.path,
                settings: allSettingsSnapshot(includeSecrets: false),
                secrets: collectSecretValues()
            )
            guard res.ok, let body = res.result else {
                throw AdapterError(res.errorMessage ?? "build_launch_plan failed")
            }
            executable = (body["executable"] as? String) ?? ""
            args = (body["args"] as? [String]) ?? []
            if let bodyCwd = body["cwd"] as? String, !bodyCwd.isEmpty { cwd = bodyCwd }
            if let bodyEnv = body["env"] as? [String: Any] {
                for (k, v) in bodyEnv { env[k] = String(describing: v) }
            }
            warnings = (body["preflightWarnings"] as? [String]) ?? []
        }

        for (cid, ctrl) in manifest.controlsById {
            guard let bind = ctrl.bind, ctrl.type != "secret", (bind["driver"] as? String) == "launch_plan" else { continue }
            let val = getValue(cid)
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
                    if !args.contains(rendered) { args.append(rendered) }
                }
            }
        }
        return LaunchPlan(executable: executable, args: args, cwd: cwd, env: env, preflightWarnings: warnings)
    }
}
