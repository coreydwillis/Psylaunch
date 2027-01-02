import CryptoKit
import Foundation

public struct InstallerCanceledError: Error, LocalizedError, Equatable {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

public struct GameInstallCandidate: Equatable {
    public let url: URL
    public let source: String
    public let label: String

    public init(url: URL, source: String, label: String = "") {
        self.url = url
        self.source = source
        self.label = label
    }
}

public struct EditionVerification: Equatable {
    public let ready: Bool
    public let status: String
    public let editionId: String?
    public let title: String
    public let subtitle: String
    public let missingFiles: [String]
}

public struct GogInstallerInfo: Equatable {
    public let installerExe: URL?
    public let expectedParts: [String]
    public let missingParts: [String]

    public var found: Bool { installerExe != nil }
    public var complete: Bool { installerExe != nil && missingParts.isEmpty }
}

public struct SearchRoots {
    public var homeDir: URL
    public var platform: String
    public var steamRoots: [URL]
    public var gogRegistryPaths: [URL]
    public var fixedDrives: [URL]
    public var removableRoots: [URL]
    public var applicationsDirs: [URL]
    public var extraRoots: [URL]
    public var registryValues: [String: String]?

    public init(
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        platform: String = "macos",
        steamRoots: [URL] = [],
        gogRegistryPaths: [URL] = [],
        fixedDrives: [URL] = [],
        removableRoots: [URL] = [],
        applicationsDirs: [URL] = [],
        extraRoots: [URL] = [],
        registryValues: [String: String]? = nil
    ) {
        self.homeDir = homeDir
        self.platform = platform
        self.steamRoots = steamRoots
        self.gogRegistryPaths = gogRegistryPaths
        self.fixedDrives = fixedDrives
        self.removableRoots = removableRoots
        self.applicationsDirs = applicationsDirs
        self.extraRoots = extraRoots
        self.registryValues = registryValues
    }
}

public enum GameInstaller {
    private static let portalDocRegex = try! NSRegularExpression(pattern: "^/run/user/\\d+/doc(?:/|$)")
    private static let vdfPathRegex = try! NSRegularExpression(pattern: "\"path\"\\s+\"([^\"]+)\"", options: [.caseInsensitive])
    private static let acfDirRegex = try! NSRegularExpression(pattern: "\"installdir\"\\s+\"([^\"]+)\"", options: [.caseInsensitive])
    private static let binPartRegex = try! NSRegularExpression(pattern: "-(\\d+)\\.bin$", options: [.caseInsensitive])
    private static let drivePrefixRegex = try! NSRegularExpression(pattern: "^[A-Za-z]:")
    private static let maxDiscoveryDirs = 2000

    public static let defaultSkipDirs: Set<String> = [
        "$recycle.bin", "system volume information", "node_modules", ".git", ".hg", ".svn",
        ".cache", ".trash", ".trash-1000", "windows", "winsxs", "system32", "syswow64",
        "__pycache__", "proc", "sys", "dev",
    ]

    public static func isPortalPath(_ path: String) -> Bool {
        let norm = path.replacingOccurrences(of: "\\", with: "/")
        let range = NSRange(location: 0, length: norm.utf16.count)
        return portalDocRegex.firstMatch(in: norm, range: range) != nil
    }

    public static func normalizePath(_ url: URL) -> URL {
        if isPortalPath(url.path) {
            return URL(fileURLWithPath: (url.path as NSString).standardizingPath, isDirectory: true)
        }
        return url.standardizedFileURL.resolvingSymlinksInPath()
    }

    public static func displayGamePath(_ url: URL, shortenHome: Bool = false, homeDir: URL? = nil) -> String {
        let text = normalizePath(url).path
        if shortenHome {
            let homeStr = (homeDir ?? FileManager.default.homeDirectoryForCurrentUser).path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            if !homeStr.isEmpty && text.hasPrefix("/\(homeStr)/") {
                return "~" + String(text.dropFirst(homeStr.count + 1))
            }
        }
        return text
    }

    public static func sha256File(at url: URL) -> String? {
        guard let handle = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? handle.close() }
        var hasher = SHA256()
        while true {
            let data = handle.readData(ofLength: 1 << 20)
            if data.isEmpty { break }
            hasher.update(data: data)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private static func formatBytes(_ bytes: Int64) -> String {
        var val = Double(max(0, bytes))
        let units = ["B", "KB", "MB", "GB", "TB"]
        var idx = 0
        while val >= 1024.0 && idx + 1 < units.count {
            val /= 1024.0
            idx += 1
        }
        if idx == 0 { return "\(Int64(val)) B" }
        return String(format: "%.1f %@", val, units[idx])
    }

    private static func isUnsafeRelative(_ entry: String) -> Bool {
        if entry.isEmpty || entry.contains("\0") { return true }
        let norm = entry.replacingOccurrences(of: "\\", with: "/")
        if norm.hasPrefix("/") { return true }
        let range = NSRange(location: 0, length: norm.utf16.count)
        if drivePrefixRegex.firstMatch(in: norm, range: range) != nil { return true }
        return norm.split(separator: "/").contains("..")
    }

    private static func dirNames(for manifest: ResolvedManifest) -> [String] {
        var names: [String] = []
        let inst = manifest.capabilities["installer"] as? [String: Any]
        if let raw = inst?["installDirNames"] as? [String] {
            for r in raw {
                let t = r.trimmingCharacters(in: .whitespacesAndNewlines)
                if !t.isEmpty && !isUnsafeRelative(t) && !names.contains(t) { names.append(t) }
            }
        }
        if !manifest.productName.isEmpty && !isUnsafeRelative(manifest.productName) && !names.contains(manifest.productName) {
            names.append(manifest.productName)
        }
        if let pid = manifest.product["id"] as? String, !pid.isEmpty, !isUnsafeRelative(pid), !names.contains(pid) {
            names.append(pid)
        }
        return names
    }

    private static func isSymlink(_ url: URL) -> Bool {
        if let vals = try? url.resourceValues(forKeys: [.isSymbolicLinkKey]), vals.isSymbolicLink == true {
            return true
        }
        if let attrs = try? FileManager.default.attributesOfItem(atPath: url.path),
           (attrs[.type] as? FileAttributeType) == .typeSymbolicLink {
            return true
        }
        return false
    }

    public static func resolveContainedCaseInsensitive(root: URL, relPath: String) -> URL? {
        guard !isUnsafeRelative(relPath) else { return nil }
        let fm = FileManager.default
        var isRootDir: ObjCBool = false
        guard !isSymlink(root), fm.fileExists(atPath: root.path, isDirectory: &isRootDir), isRootDir.boolValue else {
            return nil
        }
        let resolvedRoot = root.standardizedFileURL.resolvingSymlinksInPath()
        let prefix = resolvedRoot.path.hasSuffix("/") ? resolvedRoot.path : resolvedRoot.path + "/"
        let parts = relPath.replacingOccurrences(of: "\\", with: "/").split(separator: "/").map(String.init).filter { !$0.isEmpty && $0 != "." }
        guard !parts.isEmpty else { return nil }
        var cur = resolvedRoot
        for part in parts {
            let exact = cur.appendingPathComponent(part)
            if isSymlink(exact) { return nil }
            if fm.fileExists(atPath: exact.path) {
                cur = exact
                continue
            }
            var isDir: ObjCBool = false
            guard !isSymlink(cur),
                  fm.fileExists(atPath: cur.path, isDirectory: &isDir), isDir.boolValue,
                  let entries = try? fm.contentsOfDirectory(atPath: cur.path) else {
                return nil
            }
            let low = part.lowercased()
            guard let matched = entries.first(where: { $0.lowercased() == low }) else {
                return nil
            }
            let next = cur.appendingPathComponent(matched)
            if isSymlink(next) { return nil }
            cur = next
        }
        if isSymlink(cur) { return nil }
        let finalResolved = cur.standardizedFileURL.resolvingSymlinksInPath()
        guard finalResolved.path.hasPrefix(prefix),
              fm.fileExists(atPath: finalResolved.path) else {
            return nil
        }
        return finalResolved
    }

    public static func hasFileMarkers(at directory: URL, manifest: ResolvedManifest) -> (ok: Bool, missing: [String]) {
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let markers = ((inst?["fileMarkers"] as? [String]) ?? []).filter { !$0.isEmpty }
        var isDir: ObjCBool = false
        guard FileManager.default.fileExists(atPath: directory.path, isDirectory: &isDir), isDir.boolValue else {
            return (false, markers)
        }
        let missing = markers.filter { resolveContainedCaseInsensitive(root: directory, relPath: $0) == nil }
        return (missing.isEmpty, missing)
    }

    public static func steamLibraries(fromVdf vdfURL: URL) -> [URL] {
        guard let text = try? String(contentsOf: vdfURL, encoding: .utf8) else { return [] }
        let range = NSRange(location: 0, length: text.utf16.count)
        return vdfPathRegex.matches(in: text, range: range).compactMap { m in
            guard let r = Range(m.range(at: 1), in: text) else { return nil }
            let clean = String(text[r]).replacingOccurrences(of: "\\\\", with: "\\").trimmingCharacters(in: .whitespacesAndNewlines)
            return clean.isEmpty ? nil : URL(fileURLWithPath: clean, isDirectory: true)
        }
    }

    private static func parseAcfInstallDir(_ acfURL: URL) -> String? {
        guard let text = try? String(contentsOf: acfURL, encoding: .utf8) else { return nil }
        let range = NSRange(location: 0, length: text.utf16.count)
        guard let m = acfDirRegex.firstMatch(in: text, range: range),
              let r = Range(m.range(at: 1), in: text) else { return nil }
        let val = String(text[r]).trimmingCharacters(in: .whitespacesAndNewlines)
        return (val.isEmpty || isUnsafeRelative(val)) ? nil : val
    }

    private static func parseHeroicInstalls(_ configURL: URL, gogIds: Set<String>, dirNames: [String]) -> [URL] {
        guard let data = try? Data(contentsOf: configURL),
              let parsed = try? JSONSerialization.jsonObject(with: data) else { return [] }
        let entries: [[String: Any]]
        if let dict = parsed as? [String: Any], let arr = dict["installed"] as? [[String: Any]] {
            entries = arr
        } else if let arr = parsed as? [[String: Any]] {
            entries = arr
        } else {
            return []
        }
        let lowerNames = Set(dirNames.map { $0.lowercased() })
        var out: [URL] = []
        for entry in entries {
            guard let path = (entry["install_path"] as? String) ?? (entry["installPath"] as? String), !path.isEmpty else { continue }
            let appName = (entry["appName"] as? String) ?? (entry["app_name"] as? String) ?? ""
            let title = (entry["title"] as? String) ?? ""
            let url = URL(fileURLWithPath: path, isDirectory: true)
            if (!gogIds.isEmpty && gogIds.contains(appName)) || lowerNames.contains(title.lowercased()) || lowerNames.contains(url.lastPathComponent.lowercased()) {
                out.append(url)
            }
        }
        return out
    }

    private static func defaultRemovableRoots(platform: String) -> [URL] {
        let fm = FileManager.default
        var roots: [URL] = []
        var seen = Set<String>()
        func add(_ url: URL) {
            guard seen.insert(url.path).inserted else { return }
            var isDir: ObjCBool = false
            let vals = try? url.resourceValues(forKeys: [.isSymbolicLinkKey])
            if vals?.isSymbolicLink != true, fm.fileExists(atPath: url.path, isDirectory: &isDir), isDir.boolValue {
                roots.append(url)
            }
        }
        if platform == "macos" {
            let vols = URL(fileURLWithPath: "/Volumes", isDirectory: true)
            if let children = try? fm.contentsOfDirectory(at: vols, includingPropertiesForKeys: [.isSymbolicLinkKey]) {
                for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                    let vals = try? child.resourceValues(forKeys: [.isSymbolicLinkKey])
                    if vals?.isSymbolicLink == true && child.resolvingSymlinksInPath().path == "/" {
                        continue
                    }
                    add(child)
                }
            }
        } else if platform == "linux" {
            add(URL(fileURLWithPath: "/run/media/mmcblk0p1", isDirectory: true))
            for base in ["/run/media", "/media"] {
                let bURL = URL(fileURLWithPath: base, isDirectory: true)
                if let children = try? fm.contentsOfDirectory(at: bURL, includingPropertiesForKeys: [.isSymbolicLinkKey]) {
                    for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                        add(child)
                        if let subs = try? fm.contentsOfDirectory(at: child, includingPropertiesForKeys: [.isSymbolicLinkKey]) {
                            for sub in subs.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                                add(sub)
                            }
                        }
                    }
                }
            }
            let mnt = URL(fileURLWithPath: "/mnt", isDirectory: true)
            if let children = try? fm.contentsOfDirectory(at: mnt, includingPropertiesForKeys: [.isSymbolicLinkKey]) {
                for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                    add(child)
                }
            }
        }
        return roots
    }

    private static func wildcardMatch(_ text: String, pattern: String) -> Bool {
        let t = Array(text.lowercased())
        let p = Array(pattern.lowercased())
        var ti = 0
        var pi = 0
        var starIdx = -1
        var matchIdx = 0
        while ti < t.count {
            if pi < p.count && (p[pi] == "?" || p[pi] == t[ti]) {
                ti += 1
                pi += 1
            } else if pi < p.count && p[pi] == "*" {
                starIdx = pi
                matchIdx = ti
                pi += 1
            } else if starIdx != -1 {
                pi = starIdx + 1
                matchIdx += 1
                ti = matchIdx
            } else {
                return false
            }
        }
        while pi < p.count && p[pi] == "*" { pi += 1 }
        return pi == p.count
    }

    private static func expandGlobPattern(_ pattern: String, skipDirs: Set<String>) -> [URL] {
        let norm = pattern.replacingOccurrences(of: "\\", with: "/")
        if !norm.contains("*") && !norm.contains("?") {
            return [URL(fileURLWithPath: norm, isDirectory: true)]
        }
        let fm = FileManager.default
        let isAbs = norm.hasPrefix("/")
        let parts = norm.split(separator: "/").map(String.init)
        guard !parts.isEmpty else { return [] }
        var cur: [URL] = isAbs ? [URL(fileURLWithPath: "/", isDirectory: true)] : [URL(fileURLWithPath: ".", isDirectory: true)]
        var visited = 0
        for (idx, seg) in parts.enumerated() {
            let hasWild = seg.contains("*") || seg.contains("?")
            let isLast = idx == parts.count - 1
            var next: [URL] = []
            for base in cur {
                if visited >= maxDiscoveryDirs { break }
                if !hasWild {
                    let cand = base.appendingPathComponent(seg, isDirectory: true)
                    var isDir: ObjCBool = false
                    if isLast || (fm.fileExists(atPath: cand.path, isDirectory: &isDir) && isDir.boolValue) {
                        next.append(cand)
                    }
                    continue
                }
                guard let children = try? fm.contentsOfDirectory(at: base, includingPropertiesForKeys: [.isSymbolicLinkKey, .isDirectoryKey]) else { continue }
                for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                    visited += 1
                    if visited > maxDiscoveryDirs { break }
                    let vals = try? child.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
                    if vals?.isSymbolicLink == true || vals?.isDirectory != true { continue }
                    let cname = child.lastPathComponent.lowercased()
                    if skipDirs.contains(cname) { continue }
                    if wildcardMatch(cname, pattern: seg) {
                        next.append(child)
                    }
                }
            }
            cur = next
            if cur.isEmpty { break }
        }
        return cur
    }

    private static func walkBoundedDirs(root: URL, maxDepth: Int, skipDirs: Set<String>) -> [URL] {
        let fm = FileManager.default
        var isDir: ObjCBool = false
        let rootVals = try? root.resourceValues(forKeys: [.isSymbolicLinkKey])
        guard maxDepth > 0, rootVals?.isSymbolicLink != true, fm.fileExists(atPath: root.path, isDirectory: &isDir), isDir.boolValue else {
            return [root]
        }
        var out: [URL] = [root]
        var queue: [(URL, Int)] = [(root, 0)]
        var qIdx = 0
        var visited = 0
        while qIdx < queue.count && visited < maxDiscoveryDirs {
            let (cur, depth) = queue[qIdx]
            qIdx += 1
            if depth >= maxDepth { continue }
            guard let children = try? fm.contentsOfDirectory(at: cur, includingPropertiesForKeys: [.isSymbolicLinkKey, .isDirectoryKey]) else { continue }
            for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                visited += 1
                if visited > maxDiscoveryDirs { break }
                let vals = try? child.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
                if vals?.isSymbolicLink == true || vals?.isDirectory != true { continue }
                if skipDirs.contains(child.lastPathComponent.lowercased()) { continue }
                out.append(child)
                if depth + 1 < maxDepth { queue.append((child, depth + 1)) }
            }
        }
        return out
    }

    private static func cleanRegistryPath(_ raw: String, stripFilename: Bool) -> String {
        var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return "" }
        if text.hasPrefix("\"") {
            let rest = text.dropFirst()
            if let endQuote = rest.firstIndex(of: "\"") {
                text = String(rest[..<endQuote])
            } else {
                text = text.trimmingCharacters(in: CharacterSet(charactersIn: "\""))
            }
        } else if let exeRange = text.range(of: "\\.exe\\b", options: [.regularExpression, .caseInsensitive]) {
            text = String(text[..<exeRange.upperBound])
        } else if let commaRange = text.range(of: ",\\s*-?\\d+$", options: .regularExpression) {
            text = String(text[..<commaRange.lowerBound])
        }
        text = text.trimmingCharacters(in: CharacterSet(charactersIn: " \""))
        guard !text.isEmpty else { return "" }
        let low = text.lowercased()
        if stripFilename || low.hasSuffix(".exe") || low.hasSuffix(".dll") || low.hasSuffix(".ico") {
            let norm = text.replacingOccurrences(of: "\\", with: "/")
            if let slash = norm.lastIndex(of: "/") {
                return String(norm[..<slash])
            }
        }
        return text
    }

    private static func lookupRegMap(_ lowerMap: [String: String], hive: String, key: String, valueName: String, view: String) -> String? {
        let normHive = hive.uppercased()
        let normKey = key.replacingOccurrences(of: "/", with: "\\").trimmingCharacters(in: CharacterSet(charactersIn: "\\"))
        let normVal = valueName == "(Default)" ? "" : valueName
        var candidates: [String] = []
        if view == "registry32" || view == "registry64" {
            candidates.append("\(normHive)\\\(view)\\\(normKey)\\\(normVal)")
        }
        candidates.append("\(normHive)\\\(normKey)\\\(normVal)")
        if normVal.isEmpty {
            candidates.append("\(normHive)\\\(normKey)\\(Default)")
        }
        for c in candidates {
            if let v = lowerMap[c.lowercased()], !v.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                return v
            }
        }
        return nil
    }

    private static func wow64Variants(key: String, view: String) -> [String] {
        let normKey = key.replacingOccurrences(of: "/", with: "\\").trimmingCharacters(in: CharacterSet(charactersIn: "\\"))
        let low = normKey.lowercased()
        if view == "registry64" { return [normKey] }
        if view == "registry32" {
            if low.hasPrefix("software\\") && !low.contains("wow6432node\\") {
                return ["SOFTWARE\\WOW6432Node\\" + String(normKey.dropFirst("SOFTWARE\\".count))]
            }
            return [normKey]
        }
        if low.hasPrefix("software\\") && !low.contains("wow6432node\\") {
            return [normKey, "SOFTWARE\\WOW6432Node\\" + String(normKey.dropFirst("SOFTWARE\\".count))]
        }
        return [normKey]
    }

    private static func evaluateRegistryLocators(_ rules: [[String: Any]], registryValues: [String: String]?) -> [String] {
        guard let registryValues, !rules.isEmpty else { return [] }
        var lowerMap: [String: String] = [:]
        for (k, v) in registryValues {
            lowerMap[k.replacingOccurrences(of: "/", with: "\\").lowercased()] = v
        }
        var out: [String] = []
        for rr in rules {
            let hive = ((rr["hive"] as? String) ?? "HKLM").uppercased()
            let rawKey = ((rr["key"] as? String) ?? "").replacingOccurrences(of: "/", with: "\\").trimmingCharacters(in: CharacterSet(charactersIn: "\\"))
            guard !rawKey.isEmpty else { continue }
            let kind = (rr["kind"] as? String) ?? "path"
            let view = (rr["view"] as? String) ?? "auto"
            let stripFn = JsonValues.asBool(rr["stripFilename"]) == true
            let valOpt = rr["value"] as? String
            if kind == "uninstall" {
                let keys = rawKey.lowercased().hasPrefix("software\\")
                    ? wow64Variants(key: rawKey, view: view)
                    : wow64Variants(key: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\\(rawKey)", view: view)
                let names = valOpt.map { [$0] } ?? ["InstallLocation", "UninstallString", "DisplayIcon"]
                for k in keys {
                    for vn in names {
                        if let raw = lookupRegMap(lowerMap, hive: hive, key: k, valueName: vn, view: view) {
                            let c = cleanRegistryPath(raw, stripFilename: stripFn || vn == "UninstallString" || vn == "DisplayIcon")
                            if !c.isEmpty { out.append(c) }
                        }
                    }
                }
            } else if kind == "app_paths" {
                let keys = rawKey.lowercased().hasPrefix("software\\")
                    ? wow64Variants(key: rawKey, view: view)
                    : wow64Variants(key: "SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\\(rawKey)", view: view)
                let names = valOpt.map { [$0] } ?? ["Path", ""]
                for k in keys {
                    for vn in names {
                        if let raw = lookupRegMap(lowerMap, hive: hive, key: k, valueName: vn, view: view) {
                            let c = cleanRegistryPath(raw, stripFilename: stripFn || vn.isEmpty)
                            if !c.isEmpty { out.append(c) }
                        }
                    }
                }
            } else {
                let keys = wow64Variants(key: rawKey, view: view)
                let vn = valOpt ?? ""
                for k in keys {
                    if let raw = lookupRegMap(lowerMap, hive: hive, key: k, valueName: vn, view: view) {
                        let c = cleanRegistryPath(raw, stripFilename: stripFn)
                        if !c.isEmpty { out.append(c) }
                    }
                }
            }
        }
        return out
    }

    private static func wineDriveCRoots(home: URL) -> [(url: URL, source: String)] {
        let fm = FileManager.default
        var roots: [(URL, String)] = [(home.appendingPathComponent(".wine/drive_c"), "wine")]
        let parents: [(URL, String)] = [
            (home.appendingPathComponent("Library/Application Support/CrossOver/Bottles"), "crossover"),
            (home.appendingPathComponent(".cxoffice"), "crossover"),
            (home.appendingPathComponent("Library/Containers/com.isaacmarovitz.Whisky/Bottles"), "whisky"),
            (home.appendingPathComponent("Library/Application Support/Whisky/Bottles"), "whisky"),
            (home.appendingPathComponent(".local/share/bottles/bottles"), "bottles"),
        ]
        for (parent, src) in parents {
            guard let children = try? fm.contentsOfDirectory(at: parent, includingPropertiesForKeys: nil) else { continue }
            for child in children {
                let dc = child.appendingPathComponent("drive_c")
                var isDir: ObjCBool = false
                if fm.fileExists(atPath: dc.path, isDirectory: &isDir), isDir.boolValue {
                    roots.append((dc, src))
                }
            }
        }
        return roots
    }

    private static func expandLocator(
        _ raw: String,
        home: URL,
        fixedDrives: [URL],
        removableRoots: [URL],
        allowRemovable: Bool
    ) -> [String] {
        var text = raw
        if text == "~" || text.hasPrefix("~/") {
            text = home.path + String(text.dropFirst(1))
        }
        text = text.replacingOccurrences(of: "$GAMES", with: home.appendingPathComponent("Games").path)
        text = text.replacingOccurrences(of: "$LOCALAPPDATA", with: home.appendingPathComponent("AppData/Local").path)
        text = text.replacingOccurrences(of: "$APPDATA", with: home.appendingPathComponent("AppData/Roaming").path)
        text = text.replacingOccurrences(of: "$PROGRAMFILES_X86", with: home.appendingPathComponent("Program Files (x86)").path)
        text = text.replacingOccurrences(of: "$PROGRAMFILES", with: home.appendingPathComponent("Program Files").path)
        var expanded = [text]
        if text.contains("$REMOVABLE") {
            guard allowRemovable && !removableRoots.isEmpty else { return [] }
            expanded = removableRoots.map { text.replacingOccurrences(of: "$REMOVABLE", with: $0.path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))) }
            expanded = expanded.map { $0.hasPrefix("/") ? $0 : "/" + $0 }
        }
        if expanded.contains(where: { $0.contains("$DRIVE_C") }) {
            var drives = fixedDrives.map { $0.path }
            if allowRemovable { drives.append(contentsOf: removableRoots.map { $0.path }) }
            if drives.isEmpty { drives = ["C:/"] }
            var out: [String] = []
            for item in expanded {
                if item.contains("$DRIVE_C") {
                    for d in drives { out.append(item.replacingOccurrences(of: "$DRIVE_C", with: d)) }
                } else {
                    out.append(item)
                }
            }
            expanded = out
        }
        return expanded
    }

    public static func discoverGameInstalls(
        manifest: ResolvedManifest,
        roots: SearchRoots = SearchRoots(),
        adapterRunner: GameAdapterRunner? = nil,
        dataDir: URL? = nil,
        gameDir: URL? = nil
    ) -> [GameInstallCandidate] {
        let fm = FileManager.default
        let home = roots.homeDir
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let names = dirNames(for: manifest)
        let steamAppId = (inst?["steamAppId"] as? String) ?? ""
        let gogIds = Set((inst?["gogGameIds"] as? [String]) ?? [])
        let scanRemovable = JsonValues.asBool(inst?["scanRemovableMedia"]) ?? true
        let removableRoots = roots.removableRoots.isEmpty && scanRemovable ? defaultRemovableRoots(platform: roots.platform) : roots.removableRoots
        var rawCandidates: [(URL, String)] = []

        for extra in roots.extraRoots {
            rawCandidates.append((extra, "native"))
            for n in names { rawCandidates.append((extra.appendingPathComponent(n), "native")) }
        }

        if let locators = inst?["locators"] as? [[String: Any]] {
            for rule in locators {
                if let platforms = rule["platforms"] as? [String], !platforms.contains(roots.platform) {
                    continue
                }
                let src = (rule["source"] as? String) ?? "native"
                let allowRem = JsonValues.asBool(rule["allowRemovable"]) ?? scanRemovable
                var skipDirs = defaultSkipDirs
                if let customSkips = rule["skipDirs"] as? [String] {
                    for sd in customSkips {
                        let t = sd.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                        if !t.isEmpty { skipDirs.insert(t) }
                    }
                }
                let maxDepth = max(0, JsonValues.asInt(rule["maxDepth"]) ?? 0)
                for rp in (rule["paths"] as? [String]) ?? [] {
                    if rp.replacingOccurrences(of: "\\", with: "/").split(separator: "/").contains("..") {
                        continue
                    }
                    for expanded in expandLocator(rp, home: home, fixedDrives: roots.fixedDrives, removableRoots: removableRoots, allowRemovable: allowRem) {
                        for matched in expandGlobPattern(expanded, skipDirs: skipDirs) {
                            if maxDepth > 0 {
                                for walked in walkBoundedDirs(root: matched, maxDepth: maxDepth, skipDirs: skipDirs) {
                                    rawCandidates.append((walked, src))
                                }
                            } else {
                                rawCandidates.append((matched, src))
                            }
                        }
                    }
                }
                if let regRules = rule["registry"] as? [[String: Any]] {
                    for rp in evaluateRegistryLocators(regRules, registryValues: roots.registryValues) {
                        rawCandidates.append((URL(fileURLWithPath: rp, isDirectory: true), src))
                    }
                }
            }
        }

        for g in roots.gogRegistryPaths { rawCandidates.append((g, "gog")) }

        if roots.registryValues != nil {
            if !steamAppId.isEmpty {
                for rp in evaluateRegistryLocators([["hive": "HKLM", "key": "Steam App \(steamAppId)", "kind": "uninstall", "view": "auto"]], registryValues: roots.registryValues) {
                    rawCandidates.append((URL(fileURLWithPath: rp, isDirectory: true), "steam"))
                }
            }
            for gid in gogIds.sorted() {
                for rp in evaluateRegistryLocators([["hive": "HKLM", "key": "SOFTWARE\\GOG.com\\Games\\\(gid)", "value": "path", "kind": "path", "view": "auto"]], registryValues: roots.registryValues) {
                    rawCandidates.append((URL(fileURLWithPath: rp, isDirectory: true), "gog"))
                }
            }
        }

        let appDirs = roots.applicationsDirs.isEmpty
            ? (roots.platform == "macos" ? [URL(fileURLWithPath: "/Applications"), home.appendingPathComponent("Applications")] : [])
            : roots.applicationsDirs
        for ad in appDirs {
            for n in names {
                rawCandidates.append((ad.appendingPathComponent(n), "native"))
                rawCandidates.append((ad.appendingPathComponent("\(n).app"), "native"))
            }
        }

        for n in names {
            rawCandidates.append((home.appendingPathComponent("Games/\(n)"), "native"))
            rawCandidates.append((home.appendingPathComponent("Games/Heroic/\(n)"), "heroic"))
            rawCandidates.append((home.appendingPathComponent("GOG Games/\(n)"), "gog"))
        }

        var extraSteamLibs: [URL] = []
        if scanRemovable {
            for rem in removableRoots {
                for n in names {
                    rawCandidates.append((rem.appendingPathComponent(n), "native"))
                    rawCandidates.append((rem.appendingPathComponent("Games/\(n)"), "native"))
                    rawCandidates.append((rem.appendingPathComponent("GOG Games/\(n)"), "gog"))
                }
                var isDir: ObjCBool = false
                if fm.fileExists(atPath: rem.appendingPathComponent("SteamLibrary/steamapps").path, isDirectory: &isDir), isDir.boolValue {
                    extraSteamLibs.append(rem.appendingPathComponent("SteamLibrary"))
                }
                if fm.fileExists(atPath: rem.appendingPathComponent("steamapps").path, isDirectory: &isDir), isDir.boolValue {
                    extraSteamLibs.append(rem)
                }
            }
        }

        let steamBases = roots.steamRoots.isEmpty
            ? [home.appendingPathComponent("Library/Application Support/Steam"), home.appendingPathComponent(".local/share/Steam")]
            : roots.steamRoots
        var allSteamLibs: [URL] = extraSteamLibs
        for sb in steamBases {
            allSteamLibs.append(sb)
            allSteamLibs.append(contentsOf: steamLibraries(fromVdf: sb.appendingPathComponent("steamapps/libraryfolders.vdf")))
        }
        for lib in allSteamLibs {
            let sa = lib.appendingPathComponent("steamapps")
            if !steamAppId.isEmpty, let instDir = parseAcfInstallDir(sa.appendingPathComponent("appmanifest_\(steamAppId).acf")) {
                rawCandidates.append((sa.appendingPathComponent("common/\(instDir)"), "steam"))
            }
            for n in names { rawCandidates.append((sa.appendingPathComponent("common/\(n)"), "steam")) }
        }

        for hcfg in [
            home.appendingPathComponent("Library/Application Support/heroic/gog_store/installed.json"),
            home.appendingPathComponent(".config/heroic/gog_store/installed.json"),
        ] where fm.fileExists(atPath: hcfg.path) {
            for hp in parseHeroicInstalls(hcfg, gogIds: gogIds, dirNames: names) {
                rawCandidates.append((hp, "heroic"))
            }
        }

        for (dc, src) in wineDriveCRoots(home: home) {
            for n in names {
                rawCandidates.append((dc.appendingPathComponent("GOG Games/\(n)"), src))
                rawCandidates.append((dc.appendingPathComponent("Program Files/\(n)"), src))
                rawCandidates.append((dc.appendingPathComponent("Program Files (x86)/\(n)"), src))
                rawCandidates.append((dc.appendingPathComponent("Program Files (x86)/GOG Galaxy/Games/\(n)"), src))
                rawCandidates.append((dc.appendingPathComponent("Games/\(n)"), src))
            }
        }

        if let runner = adapterRunner, let dd = dataDir {
            if let res = try? runner.invoke(hook: "detect_game", gameDir: gameDir?.path, dataDir: dd.path),
               res.ok,
               let arr = res.result?["candidates"] as? [[String: Any]] {
                for item in arr {
                    if let p = item["path"] as? String {
                        rawCandidates.append((URL(fileURLWithPath: p, isDirectory: true), (item["source"] as? String) ?? "adapter"))
                    }
                }
            }
        }

        var found: [GameInstallCandidate] = []
        var seen = Set<String>()
        for (url, src) in rawCandidates {
            if !hasFileMarkers(at: url, manifest: manifest).ok { continue }
            let norm = normalizePath(url)
            let key = roots.platform == "windows" ? norm.path.lowercased() : norm.path
            if seen.insert(key).inserted {
                found.append(GameInstallCandidate(url: norm, source: src, label: "\(manifest.productName) (\(src))"))
            }
        }
        return found
    }

    public static func resolveChosenGameDir(_ picked: URL, manifest: ResolvedManifest) -> URL? {
        let base = normalizePath(picked)
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let steamAppId = ((inst?["steamAppId"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        var probes: [URL] = [base]
        if !steamAppId.isEmpty {
            let acfChecks: [(URL, URL)] = [
                (base.appendingPathComponent("steamapps/appmanifest_\(steamAppId).acf"), base.appendingPathComponent("steamapps/common")),
                (base.appendingPathComponent("appmanifest_\(steamAppId).acf"), base.appendingPathComponent("common")),
            ]
            for (acfURL, commonRoot) in acfChecks {
                if let acfDir = parseAcfInstallDir(acfURL) {
                    probes.append(commonRoot.appendingPathComponent(acfDir))
                }
            }
        }
        for n in dirNames(for: manifest) {
            probes.append(base.appendingPathComponent(n))
            probes.append(base.appendingPathComponent("\(n).app"))
            probes.append(base.appendingPathComponent("common/\(n)"))
            probes.append(base.appendingPathComponent("steamapps/common/\(n)"))
        }
        probes.append(base.deletingLastPathComponent())
        for p in probes {
            if hasFileMarkers(at: p, manifest: manifest).ok {
                return normalizePath(p)
            }
        }
        return nil
    }

    public static func verifyGameEdition(
        gameDir: URL?,
        manifest: ResolvedManifest,
        adapterRunner: GameAdapterRunner? = nil,
        dataDir: URL? = nil,
        invokeAdapter: Bool = false
    ) -> EditionVerification {
        let ui = manifest.uiStrings
        let missingTitle = ManifestLoader.uiText(ui, "ui.home.status.missing_game")
        guard let gameDir else {
            return EditionVerification(ready: false, status: "missing", editionId: nil, title: missingTitle, subtitle: "", missingFiles: [])
        }
        let markerCheck = hasFileMarkers(at: gameDir, manifest: manifest)
        guard markerCheck.ok else {
            return EditionVerification(ready: false, status: "missing", editionId: nil, title: missingTitle, subtitle: "", missingFiles: markerCheck.missing)
        }

        if invokeAdapter, let runner = adapterRunner, let dd = dataDir,
           let res = try? runner.invoke(hook: "verify_edition", gameDir: gameDir.path, dataDir: dd.path),
           res.ok, let dict = res.result {
            let st = (dict["status"] as? String) ?? "unknown"
            let edId = dict["editionId"] as? String
            let summary = (dict["summary"] as? String) ?? ""
            let label = edId.flatMap { manifest.editions[$0] } ?? summary
            if st == "supported" {
                return EditionVerification(ready: true, status: st, editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.ready"), subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
            }
            if st == "compatible" {
                return EditionVerification(ready: true, status: st, editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.compatible"), subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
            }
            if st == "unsupported" {
                return EditionVerification(ready: false, status: st, editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.unsupported"), subtitle: label.isEmpty ? summary : label, missingFiles: [])
            }
            return EditionVerification(ready: true, status: "unknown", editionId: nil, title: ManifestLoader.uiText(ui, "ui.home.status.unknown_edition"), subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }

        let inst = manifest.capabilities["installer"] as? [String: Any]
        let editions = (inst?["editions"] as? [[String: Any]]) ?? []
        let hashed = editions.filter { ($0["sha256"] as? [String: String]).map { !$0.isEmpty } ?? false }
        let fallback = editions.filter { ($0["sha256"] as? [String: String]).map { $0.isEmpty } ?? true }

        var cache: [String: String?] = [:]
        func digestFor(_ rel: String) -> String? {
            if let existing = cache[rel] { return existing }
            guard let cand = resolveContainedCaseInsensitive(root: gameDir, relPath: rel) else {
                cache[rel] = nil
                return nil
            }
            let d = sha256File(at: cand)
            cache[rel] = d
            return d
        }

        for ed in hashed {
            guard let shaMap = ed["sha256"] as? [String: String] else { continue }
            let matched = shaMap.allSatisfy { (digestFor($0.key)?.lowercased() ?? "") == $0.value.lowercased() }
            if matched {
                return makeEditionResult(ed, manifest: manifest)
            }
        }
        if hashed.isEmpty, let first = fallback.first {
            return makeEditionResult(first, manifest: manifest)
        }
        if !hashed.isEmpty {
            return EditionVerification(ready: true, status: "unknown", editionId: nil, title: ManifestLoader.uiText(ui, "ui.home.status.unknown_edition"), subtitle: "<GAME_DIR>", missingFiles: [])
        }
        return EditionVerification(ready: true, status: "supported", editionId: nil, title: ManifestLoader.uiText(ui, "ui.home.status.ready"), subtitle: "<GAME_DIR>", missingFiles: [])
    }

    private static func makeEditionResult(_ ed: [String: Any], manifest: ResolvedManifest) -> EditionVerification {
        let ui = manifest.uiStrings
        let edId = (ed["id"] as? String) ?? ""
        let label = manifest.editions[edId] ?? edId
        let st = (ed["status"] as? String) ?? "supported"
        if st == "supported" {
            return EditionVerification(ready: true, status: "supported", editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.ready"), subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }
        if st == "compatible" {
            return EditionVerification(ready: true, status: "compatible", editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.compatible"), subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }
        return EditionVerification(ready: false, status: "unsupported", editionId: edId, title: ManifestLoader.uiText(ui, "ui.home.status.unsupported"), subtitle: label, missingFiles: [])
    }

    public static let maxGogBinParts = 128

    public static func inspectGogInstaller(at url: URL, manifest: ResolvedManifest) -> GogInstallerInfo {
        let fm = FileManager.default
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let prefix = ((inst?["gogInstallerPrefix"] as? String) ?? "setup_").lowercased()
        let declaredParts = JsonValues.asInt(inst?["gogBinParts"]) ?? 0
        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: url.path, isDirectory: &isDir) else {
            return GogInstallerInfo(installerExe: nil, expectedParts: [], missingParts: [])
        }
        var exe: URL? = nil
        if !isDir.boolValue {
            let low = url.lastPathComponent.lowercased()
            if low.hasPrefix(prefix) && low.hasSuffix(".exe") { exe = url }
        } else if let entries = try? fm.contentsOfDirectory(at: url, includingPropertiesForKeys: nil).sorted(by: { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedDescending }) {
            for e in entries {
                let low = e.lastPathComponent.lowercased()
                if low.hasPrefix(prefix) && low.hasSuffix(".exe") {
                    exe = e
                    break
                }
            }
        }
        guard let installerExe = exe else {
            return GogInstallerInfo(installerExe: nil, expectedParts: [], missingParts: [])
        }
        let folder = installerExe.deletingLastPathComponent()
        let stem = installerExe.deletingPathExtension().lastPathComponent
        if declaredParts < 0 || declaredParts > maxGogBinParts {
            return GogInstallerInfo(installerExe: installerExe, expectedParts: [], missingParts: ["\(stem)-invalid-part-count.bin"])
        }
        var maxPart = declaredParts
        if let entries = try? fm.contentsOfDirectory(atPath: folder.path) {
            for name in entries where name.lowercased().hasPrefix("\(stem.lowercased())-") {
                let range = NSRange(location: 0, length: name.utf16.count)
                if let m = binPartRegex.firstMatch(in: name, range: range),
                   let r = Range(m.range(at: 1), in: name) {
                    guard let num = Int(name[r]), num > 0, num <= maxGogBinParts else {
                        return GogInstallerInfo(installerExe: installerExe, expectedParts: [], missingParts: [name])
                    }
                    maxPart = max(maxPart, num)
                }
            }
        }
        let expected: [String] = maxPart > 0 ? (1...maxPart).map { "\(stem)-\($0).bin" } : []
        let missing = expected.filter { !fm.fileExists(atPath: folder.appendingPathComponent($0).path) }
        return GogInstallerInfo(installerExe: installerExe, expectedParts: expected, missingParts: missing)
    }

    private static func installerMatchTokens(for manifest: ResolvedManifest) -> [String] {
        var tokens: [String] = []
        let inst = manifest.capabilities["installer"] as? [String: Any]
        var rawItems: [String] = []
        if let pid = manifest.product["id"] as? String { rawItems.append(pid) }
        if !manifest.productName.isEmpty { rawItems.append(manifest.productName) }
        if let names = inst?["installDirNames"] as? [String] { rawItems.append(contentsOf: names) }
        if let gids = inst?["gogGameIds"] as? [String] { rawItems.append(contentsOf: gids) }
        for item in rawItems {
            let norm = item.lowercased().filter { $0.isLetter || $0.isNumber }
            if norm.count >= 3 && !tokens.contains(norm) { tokens.append(norm) }
        }
        return tokens
    }

    public static func discoverGogInstallers(manifest: ResolvedManifest, roots: SearchRoots = SearchRoots()) -> [GogInstallerInfo] {
        let fm = FileManager.default
        let home = roots.homeDir
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let prefix = ((inst?["gogInstallerPrefix"] as? String) ?? "setup_").lowercased()
        let specificPrefix = prefix != "setup_"
        let tokens = installerMatchTokens(for: manifest)
        var scanDirs: [URL] = [
            home.appendingPathComponent("Downloads", isDirectory: true),
            home.appendingPathComponent("Desktop", isDirectory: true),
            home.appendingPathComponent("Documents", isDirectory: true),
        ]
        let downloads = scanDirs[0]
        if let children = try? fm.contentsOfDirectory(at: downloads, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey]) {
            for child in children.sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
                let vals = try? child.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
                if vals?.isDirectory == true && vals?.isSymbolicLink != true && !defaultSkipDirs.contains(child.lastPathComponent.lowercased()) {
                    scanDirs.append(child)
                }
            }
        }
        scanDirs.append(contentsOf: roots.extraRoots)

        var found: [GogInstallerInfo] = []
        var seen = Set<String>()
        for d in scanDirs {
            guard let entries = try? fm.contentsOfDirectory(at: d, includingPropertiesForKeys: [.isDirectoryKey]) else { continue }
            for entry in entries.sorted(by: { $0.lastPathComponent > $1.lastPathComponent }) {
                let vals = try? entry.resourceValues(forKeys: [.isDirectoryKey])
                if vals?.isDirectory == true { continue }
                let low = entry.lastPathComponent.lowercased()
                if !low.hasPrefix(prefix) || !low.hasSuffix(".exe") { continue }
                if !specificPrefix {
                    let stemNorm = entry.deletingPathExtension().lastPathComponent.lowercased().filter { $0.isLetter || $0.isNumber }
                    if !tokens.isEmpty && !tokens.contains(where: { stemNorm.contains($0) }) { continue }
                }
                let key = normalizePath(entry).path
                if seen.contains(key) { continue }
                let info = inspectGogInstaller(at: entry, manifest: manifest)
                if info.found {
                    seen.insert(key)
                    found.append(info)
                }
            }
        }
        return found
    }

    public static func findExtractorTool(
        _ name: String,
        appDir: URL? = nil,
        whichFn: (String) -> String? = { tool in
            let pathEnv = ProcessInfo.processInfo.environment["PATH"] ?? "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin"
            for dir in pathEnv.split(separator: ":") {
                let cand = URL(fileURLWithPath: String(dir)).appendingPathComponent(tool)
                if FileManager.default.isExecutableFile(atPath: cand.path) { return cand.path }
            }
            return nil
        }
    ) -> String? {
        let fm = FileManager.default
        var dirs: [URL] = []
        if let envDir = ProcessInfo.processInfo.environment["PSYLAUNCH_TOOLS_DIR"], !envDir.isEmpty {
            dirs.append(URL(fileURLWithPath: envDir, isDirectory: true))
        }
        if let appDir {
            dirs.append(appDir.appendingPathComponent("tools", isDirectory: true))
            dirs.append(appDir.appendingPathComponent("Contents/Resources/tools", isDirectory: true))
            dirs.append(appDir.appendingPathComponent("Contents/MacOS/tools", isDirectory: true))
        }
        let bundleURL = Bundle.main.bundleURL
        dirs.append(bundleURL.appendingPathComponent("Contents/Resources/tools", isDirectory: true))
        dirs.append(bundleURL.appendingPathComponent("Contents/MacOS/tools", isDirectory: true))
        dirs.append(URL(fileURLWithPath: "/opt/homebrew/bin", isDirectory: true))
        dirs.append(URL(fileURLWithPath: "/usr/local/bin", isDirectory: true))
        for d in dirs {
            let cand = d.appendingPathComponent(name)
            if fm.isExecutableFile(atPath: cand.path) { return cand.path }
        }
        return whichFn(name)
    }

    private static func installerTotalBytes(_ info: GogInstallerInfo) -> Int64 {
        let fm = FileManager.default
        var total: Int64 = 0
        guard let exe = info.installerExe else { return 0 }
        let folder = exe.deletingLastPathComponent()
        if let attrs = try? fm.attributesOfItem(atPath: exe.path), let sz = attrs[.size] as? NSNumber {
            total += sz.int64Value
        }
        for part in info.expectedParts {
            let pURL = folder.appendingPathComponent(part)
            if let attrs = try? fm.attributesOfItem(atPath: pURL.path), let sz = attrs[.size] as? NSNumber {
                total += sz.int64Value
            }
        }
        return total
    }

    private static func defaultFreeBytes(at url: URL) -> Int64 {
        var probe = url
        let fm = FileManager.default
        while !fm.fileExists(atPath: probe.path) && probe.deletingLastPathComponent().path != probe.path {
            probe = probe.deletingLastPathComponent()
        }
        if let attrs = try? fm.attributesOfFileSystem(forPath: probe.path), let free = attrs[.systemFreeSize] as? NSNumber {
            return free.int64Value
        }
        return -1
    }

    public static func validateArchiveEntryPath(destRoot: URL, entryPath: String) throws -> URL {
        if isUnsafeRelative(entryPath) {
            throw ManifestError("Unsafe archive entry path rejected: \(entryPath)")
        }
        let root = destRoot.standardizedFileURL.resolvingSymlinksInPath()
        let rel = entryPath.replacingOccurrences(of: "\\", with: "/")
        let candidate = root.appendingPathComponent(rel).standardizedFileURL.resolvingSymlinksInPath()
        let prefix = root.path.hasSuffix("/") ? root.path : root.path + "/"
        guard candidate.path.hasPrefix(prefix) || candidate.path == root.path else {
            throw ManifestError("Archive entry escapes destination: \(entryPath)")
        }
        return candidate
    }

    public static func defaultGogInstallDir(manifest: ResolvedManifest, homeDir: URL = FileManager.default.homeDirectoryForCurrentUser) -> URL {
        let pid = (manifest.product["id"] as? String) ?? "game"
        return homeDir.appendingPathComponent("Games/\(pid)", isDirectory: true)
    }

    private static func runStreamingCmd(
        _ args: [String],
        toolPath: String,
        onProgress: ((Double, String) -> Void)?,
        cancelHandle: PrepareCancelHandle?,
        uiStrings: [String: String]
    ) throws -> (Int32, String) {
        if cancelHandle?.isCancelled == true {
            throw InstallerCanceledError(ManifestLoader.uiText(uiStrings, "ui.installer.canceled"))
        }
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: args[0])
        proc.arguments = Array(args.dropFirst())
        var env = ProcessInfo.processInfo.environment
        let toolDir = URL(fileURLWithPath: toolPath).deletingLastPathComponent().path
        let curPath = env["PATH"] ?? ""
        env["PATH"] = curPath.isEmpty ? toolDir : "\(toolDir):\(curPath)"
        proc.environment = env
        let outPipe = Pipe()
        let errPipe = Pipe()
        proc.standardOutput = outPipe
        proc.standardError = errPipe
        try proc.run()
        cancelHandle?.attach(process: proc)
        defer { cancelHandle?.attach(process: nil) }

        var errData = Data()
        let errGroup = DispatchGroup()
        errGroup.enter()
        DispatchQueue.global(qos: .utility).async {
            errData = errPipe.fileHandleForReading.readDataToEndOfFile()
            errGroup.leave()
        }

        var frac = 0.15
        let outHandle = outPipe.fileHandleForReading
        var pending = Data()
        while true {
            if cancelHandle?.isCancelled == true {
                GameAdapterRunner.terminateProcessTree(proc)
                throw InstallerCanceledError(ManifestLoader.uiText(uiStrings, "ui.installer.canceled"))
            }
            let chunk = outHandle.availableData
            if chunk.isEmpty { break }
            pending.append(chunk)
            while let nl = pending.firstIndex(of: 0x0A) {
                let lineData = pending[..<nl]
                pending.removeSubrange(...nl)
                let line = String(decoding: lineData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                if let onProgress, !line.isEmpty, (line.hasPrefix("- \"") || line.contains("Extracting") || line.hasSuffix("OK.")) {
                    frac = min(0.92, frac + 0.005)
                    let pct = Int((frac * 100.0).rounded())
                    onProgress(frac, ManifestLoader.uiText(uiStrings, "ui.installer.extracting_progress", ["percent": String(pct)]))
                }
            }
        }
        proc.waitUntilExit()
        errGroup.wait()
        if cancelHandle?.isCancelled == true {
            throw InstallerCanceledError(ManifestLoader.uiText(uiStrings, "ui.installer.canceled"))
        }
        return (proc.terminationStatus, String(decoding: errData, as: UTF8.self))
    }

    public static func extractGogInstaller(
        at installerPath: URL,
        manifest: ResolvedManifest,
        destDir: URL? = nil,
        appDir: URL? = nil,
        whichFn: (String) -> String? = { name in
            let pathEnv = ProcessInfo.processInfo.environment["PATH"] ?? "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin"
            for dir in pathEnv.split(separator: ":") {
                let cand = URL(fileURLWithPath: String(dir)).appendingPathComponent(name)
                if FileManager.default.isExecutableFile(atPath: cand.path) { return cand.path }
            }
            return nil
        },
        runCmd: (([String]) -> (Int32, String, String))? = nil,
        onProgress: ((Double, String) -> Void)? = nil,
        cancelHandle: PrepareCancelHandle? = nil,
        freeBytesFn: ((URL) -> Int64)? = nil
    ) throws -> URL {
        let info = inspectGogInstaller(at: installerPath, manifest: manifest)
        guard let exe = info.installerExe else {
            throw ManifestError("Selected file or folder does not contain a matching GOG installer (.exe).")
        }
        guard info.complete else {
            throw ManifestError("Missing GOG installer parts: \(info.missingParts.joined(separator: ", "))")
        }
        if cancelHandle?.isCancelled == true {
            throw InstallerCanceledError(ManifestLoader.uiText(manifest.uiStrings, "ui.installer.canceled"))
        }
        let fm = FileManager.default
        let targetDir = destDir ?? defaultGogInstallDir(manifest: manifest)
        try fm.createDirectory(at: targetDir.deletingLastPathComponent(), withIntermediateDirectories: true)

        let inst = manifest.capabilities["installer"] as? [String: Any]
        let declaredReq = Int64(JsonValues.asInt(inst?["requiredBytes"]) ?? 0)
        let estReq = Int64(Double(installerTotalBytes(info)) * 2.2)
        let requiredBytes = max(declaredReq, estReq)
        if requiredBytes > 0 {
            let avail = (freeBytesFn ?? defaultFreeBytes)(targetDir.deletingLastPathComponent())
            if avail >= 0 && avail < requiredBytes {
                throw ManifestError(ManifestLoader.uiText(
                    manifest.uiStrings,
                    "ui.installer.low_disk_space",
                    ["required": formatBytes(requiredBytes), "available": formatBytes(avail)]
                ))
            }
        }

        onProgress?(0.05, ManifestLoader.uiText(manifest.uiStrings, "ui.installer.extracting"))

        let staging = targetDir.deletingLastPathComponent().appendingPathComponent(".\(targetDir.lastPathComponent).extracting-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: staging, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: staging) }

        let listRunner: ([String]) -> (Int32, String, String) = runCmd ?? { args in
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: args[0])
            proc.arguments = Array(args.dropFirst())
            let outPipe = Pipe()
            let errPipe = Pipe()
            proc.standardOutput = outPipe
            proc.standardError = errPipe
            do {
                try proc.run()
                let out = String(decoding: outPipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                let err = String(decoding: errPipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                proc.waitUntilExit()
                return (proc.terminationStatus, out, err)
            } catch {
                return (1, "", error.localizedDescription)
            }
        }

        func runExtract(_ args: [String], toolPath: String) throws -> (Int32, String) {
            if let runCmd {
                if cancelHandle?.isCancelled == true {
                    throw InstallerCanceledError(ManifestLoader.uiText(manifest.uiStrings, "ui.installer.canceled"))
                }
                let (rc, _, err) = runCmd(args)
                if cancelHandle?.isCancelled == true {
                    throw InstallerCanceledError(ManifestLoader.uiText(manifest.uiStrings, "ui.installer.canceled"))
                }
                return (rc, err)
            }
            return try runStreamingCmd(args, toolPath: toolPath, onProgress: onProgress, cancelHandle: cancelHandle, uiStrings: manifest.uiStrings)
        }

        if let inno = findExtractorTool("innoextract", appDir: appDir, whichFn: whichFn) {
            let (lrc, lout, lerr) = listRunner([inno, "--list", exe.path])
            guard lrc == 0 else { throw ManifestError("innoextract --list failed (\(lrc)): \(lerr)") }
            for line in lout.split(separator: "\n") {
                let s = line.trimmingCharacters(in: .whitespaces)
                if s.hasPrefix("- \"") && s.count > 4 {
                    let rest = s.dropFirst(3)
                    if let endQuote = rest.firstIndex(of: "\"") {
                        _ = try validateArchiveEntryPath(destRoot: staging, entryPath: String(rest[..<endQuote]))
                    }
                }
            }
            onProgress?(0.15, ManifestLoader.uiText(manifest.uiStrings, "ui.installer.extracting_progress", ["percent": "15"]))
            let (erc, eerr) = try runExtract([inno, "--extract", "--output-dir", staging.path, exe.path], toolPath: inno)
            guard erc == 0 else { throw ManifestError("innoextract --extract failed (\(erc)): \(eerr)") }
        } else if let unar = findExtractorTool("unar", appDir: appDir, whichFn: whichFn) {
            guard let lsar = findExtractorTool("lsar", appDir: appDir, whichFn: whichFn) else {
                throw ManifestError("lsar is required to validate archive entries before running unar")
            }
            let (lrc, lout, lerr) = listRunner([lsar, "-j", exe.path])
            guard lrc == 0 else { throw ManifestError("lsar -j failed (\(lrc)): \(lerr)") }
            guard let listingData = lout.data(using: .utf8),
                  let listing = try? JSONSerialization.jsonObject(with: listingData) as? [String: Any],
                  let contents = listing["lsarContents"] as? [[String: Any]] else {
                throw ManifestError("Invalid lsar JSON output")
            }
            let stagingRoot = staging.standardizedFileURL.resolvingSymlinksInPath()
            let stagingPrefix = stagingRoot.path.hasSuffix("/") ? stagingRoot.path : stagingRoot.path + "/"
            for entry in contents {
                if let fname = entry["XADFileName"] as? String, !fname.isEmpty {
                    let memberURL = try validateArchiveEntryPath(destRoot: stagingRoot, entryPath: fname)
                    let isLink = JsonValues.asBool(entry["XADIsLink"]) == true
                    let linkTarget = entry["XADLinkTarget"] as? String
                    if isLink || linkTarget != nil {
                        guard let lt = linkTarget, !lt.isEmpty else {
                            throw ManifestError("Invalid link entry in archive: \(fname)")
                        }
                        let normLT = lt.replacingOccurrences(of: "\\", with: "/")
                        let ltRange = NSRange(location: 0, length: normLT.utf16.count)
                        if normLT.hasPrefix("/") || drivePrefixRegex.firstMatch(in: normLT, range: ltRange) != nil {
                            throw ManifestError("Absolute link target rejected in archive: \(lt)")
                        }
                        let resolvedLink = memberURL.deletingLastPathComponent().appendingPathComponent(normLT).standardizedFileURL.resolvingSymlinksInPath()
                        if !resolvedLink.path.hasPrefix(stagingPrefix) && resolvedLink.path != stagingRoot.path {
                            throw ManifestError("Link target escapes staging directory: \(lt)")
                        }
                    }
                }
            }
            onProgress?(0.15, ManifestLoader.uiText(manifest.uiStrings, "ui.installer.extracting_progress", ["percent": "15"]))
            let (erc, eerr) = try runExtract([unar, "-force-overwrite", "-no-directory", "-output-directory", staging.path, exe.path], toolPath: unar)
            guard erc == 0 else { throw ManifestError("unar failed (\(erc)): \(eerr)") }
        } else {
            throw ManifestError(ManifestLoader.uiText(manifest.uiStrings, "ui.installer.missing_extractor"))
        }

        if cancelHandle?.isCancelled == true {
            throw InstallerCanceledError(ManifestLoader.uiText(manifest.uiStrings, "ui.installer.canceled"))
        }

        // Reject escaping symlinks inside staging
        let root = staging.standardizedFileURL.resolvingSymlinksInPath()
        let rootPrefix = root.path.hasSuffix("/") ? root.path : root.path + "/"
        if let enumerator = fm.enumerator(at: root, includingPropertiesForKeys: [.isSymbolicLinkKey]) {
            for case let item as URL in enumerator {
                let vals = try? item.resourceValues(forKeys: [.isSymbolicLinkKey])
                if vals?.isSymbolicLink == true {
                    let resolved = item.resolvingSymlinksInPath()
                    if !resolved.path.hasPrefix(rootPrefix) && resolved.path != root.path {
                        throw ManifestError("Unsafe symlink escapes staging directory: \(item.lastPathComponent)")
                    }
                }
            }
        }

        var candidate = staging
        if !hasFileMarkers(at: candidate, manifest: manifest).ok {
            let appSub = staging.appendingPathComponent("app", isDirectory: true)
            if hasFileMarkers(at: appSub, manifest: manifest).ok {
                candidate = appSub
            }
        }
        let finalCheck = hasFileMarkers(at: candidate, manifest: manifest)
        guard finalCheck.ok else {
            throw ManifestError("Extracted archive is missing expected files: \(finalCheck.missing.joined(separator: ", "))")
        }

        var backup: URL? = nil
        if fm.fileExists(atPath: targetDir.path) {
            let b = targetDir.deletingLastPathComponent().appendingPathComponent(".\(targetDir.lastPathComponent).bak-\(UUID().uuidString.prefix(8))", isDirectory: true)
            try fm.moveItem(at: targetDir, to: b)
            backup = b
        }
        do {
            try fm.moveItem(at: candidate, to: targetDir)
        } catch {
            if let b = backup, fm.fileExists(atPath: b.path), !fm.fileExists(atPath: targetDir.path) {
                try? fm.moveItem(at: b, to: targetDir)
            }
            throw error
        }
        if let b = backup { try? fm.removeItem(at: b) }
        onProgress?(1.0, ManifestLoader.uiText(manifest.uiStrings, "ui.installer.complete"))
        return targetDir
    }
}
