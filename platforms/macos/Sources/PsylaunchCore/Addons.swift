import Compression
import CryptoKit
import Foundation

public struct ModConflictSummary: Equatable {
    public let modId: String
    public let conflictFiles: [String]
    public let overriddenBy: [String: String]
    public let winningCount: Int
    public let overriddenCount: Int

    public init(
        modId: String,
        conflictFiles: [String] = [],
        overriddenBy: [String: String] = [:],
        winningCount: Int = 0,
        overriddenCount: Int = 0
    ) {
        self.modId = modId
        self.conflictFiles = conflictFiles
        self.overriddenBy = overriddenBy
        self.winningCount = winningCount
        self.overriddenCount = overriddenCount
    }
}

public struct ModPackageInfo: Equatable {
    public let id: String
    public let name: String
    public let version: String
    public let author: String
    public let description: String
    public let thumbnailPath: String?
    public let relFiles: [String]
    public let enabled: Bool

    public init(
        id: String,
        name: String,
        version: String = "",
        author: String = "",
        description: String = "",
        thumbnailPath: String? = nil,
        relFiles: [String] = [],
        enabled: Bool = true
    ) {
        self.id = id
        self.name = name
        self.version = version
        self.author = author
        self.description = description
        self.thumbnailPath = thumbnailPath
        self.relFiles = relFiles
        self.enabled = enabled
    }
}

public struct ModImportResult: Equatable {
    public let mod: ModPackageInfo
    public let fileCount: Int
    public let totalBytes: Int64
}

public struct ModSuspensionResult: Equatable {
    public let suspendedCount: Int
    public let restoredCount: Int
    public let controlIds: [String]
    public let modIds: [String]

    public init(suspendedCount: Int = 0, restoredCount: Int = 0, controlIds: [String] = [], modIds: [String] = []) {
        self.suspendedCount = suspendedCount
        self.restoredCount = restoredCount
        self.controlIds = controlIds
        self.modIds = modIds
    }
}

public struct StagedAddonEntry: Equatable {
    public let relPath: String
    public let existedBefore: Bool
    public let originalSha256: String
    public let installedSha256: String
    public let size: Int64
}

public struct StagedAddonRecord: Equatable {
    public let id: String
    public let version: String
    public let installedAtUtc: String
    public let fileCount: Int
    public let totalBytes: Int64
    public let entries: [StagedAddonEntry]
}

public struct AddonInstallResult: Equatable {
    public let id: String
    public let fileCount: Int
    public let totalBytes: Int64
    public let recoveredCount: Int
}

public enum StagedAddonInstaller {
    static let idRegex = try! NSRegularExpression(pattern: "^[A-Za-z0-9_-]{1,64}$")
    static let driveRegex = try! NSRegularExpression(pattern: "^[A-Za-z]:")
    static let sha256Regex = try! NSRegularExpression(pattern: "^[0-9a-f]{64}$")
    static let reservedDeviceNames: Set<String> = [
        "con", "prn", "aux", "nul",
        "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9",
    ]

    static func matches(_ regex: NSRegularExpression, _ value: String) -> Bool {
        let range = NSRange(location: 0, length: value.utf16.count)
        return regex.firstMatch(in: value, range: range) != nil
    }

    static func validateId(_ raw: String, label: String) throws -> String {
        let aid = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !aid.contains(".."), matches(idRegex, aid) else {
            throw ManifestError("Invalid \(label) id: \(raw)")
        }
        return aid
    }

    public static func isUnsafeRelativePath(_ rel: String) -> Bool {
        if rel.isEmpty || rel.contains("\0") { return true }
        let norm = rel.replacingOccurrences(of: "\\", with: "/")
        if norm.hasPrefix("/") || matches(driveRegex, norm) { return true }
        for segSub in norm.split(separator: "/", omittingEmptySubsequences: false) {
            let seg = String(segSub)
            if seg.isEmpty || seg == "." || seg == ".." { return true }
            if seg.contains(":") { return true }
            let stem = (seg.split(separator: ".", maxSplits: 1).first.map(String.init) ?? seg)
                .trimmingCharacters(in: .whitespaces)
                .lowercased()
            if reservedDeviceNames.contains(stem) { return true }
            if seg.hasSuffix(" ") || seg.hasSuffix(".") { return true }
        }
        return false
    }

    static func normalizeRelSlashes(_ rel: String) -> String {
        rel.replacingOccurrences(of: "\\", with: "/")
            .split(separator: "/")
            .map(String.init)
            .filter { !$0.isEmpty && $0 != "." }
            .joined(separator: "/")
    }

    static func isSymlinkOrUnreadable(_ url: URL) -> Bool {
        var st = stat()
        if lstat(url.path, &st) != 0 {
            if errno == ENOENT || errno == ENOTDIR {
                return false
            }
            return true
        }
        return (st.st_mode & S_IFMT) == S_IFLNK
    }

    @discardableResult
    static func ensureNoSymlinkChain(root: URL, candidate: URL, allowRootEqual: Bool = false) throws -> URL {
        let rootLex = root.standardizedFileURL
        let candLex = candidate.standardizedFileURL
        if isSymlinkOrUnreadable(rootLex) {
            throw ManifestError("Refusing symlinked directory: \(rootLex.lastPathComponent)")
        }
        let rootPath = rootLex.path.hasSuffix("/") && rootLex.path.count > 1 ? String(rootLex.path.dropLast()) : rootLex.path
        let candPath = candLex.path.hasSuffix("/") && candLex.path.count > 1 ? String(candLex.path.dropLast()) : candLex.path
        if candPath == rootPath {
            if !allowRootEqual {
                throw ManifestError("Path must reference a child inside root directory.")
            }
            return rootLex.resolvingSymlinksInPath()
        }
        let prefix = rootPath.hasSuffix("/") ? rootPath : rootPath + "/"
        guard candPath.hasPrefix(prefix) else {
            throw ManifestError("Path escapes root directory: \(candLex.lastPathComponent)")
        }
        let relStr = String(candPath.dropFirst(prefix.count))
        var cur = rootLex
        for part in relStr.split(separator: "/") {
            cur = cur.appendingPathComponent(String(part))
            if isSymlinkOrUnreadable(cur) {
                throw ManifestError("Refusing symlinked path: \(part)")
            }
        }
        let rootResURL = rootLex.resolvingSymlinksInPath()
        let rootRes = rootResURL.path
        let candRes = rootResURL.appendingPathComponent(relStr).standardizedFileURL.resolvingSymlinksInPath().path
        let resPrefix = rootRes.hasSuffix("/") ? rootRes : rootRes + "/"
        if allowRootEqual && candRes == rootRes {
            return URL(fileURLWithPath: candRes)
        }
        guard candRes.hasPrefix(resPrefix) else {
            throw ManifestError("Resolved path escapes root directory: \(candLex.lastPathComponent)")
        }
        return URL(fileURLWithPath: candRes)
    }

    static func sha256File(at url: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while true {
            let chunk = handle.readData(ofLength: 1 << 20)
            if chunk.isEmpty { break }
            hasher.update(data: chunk)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    static func atomicWriteBytes(to target: URL, data: Data) throws {
        let fm = FileManager.default
        let dir = target.deletingLastPathComponent()
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        let tmp = dir.appendingPathComponent(".\(target.lastPathComponent).\(UUID().uuidString.prefix(8)).tmp")
        do {
            try data.write(to: tmp, options: .atomic)
            if fm.fileExists(atPath: target.path) {
                _ = try fm.replaceItemAt(target, withItemAt: tmp)
            } else {
                try fm.moveItem(at: tmp, to: target)
            }
        } catch {
            try? fm.removeItem(at: tmp)
            throw error
        }
    }

    static func atomicWriteJson(to target: URL, obj: [String: Any]) throws {
        let data = try JSONSerialization.data(withJSONObject: obj, options: [.prettyPrinted, .sortedKeys])
        var out = data
        out.append(0x0A)
        try atomicWriteBytes(to: target, data: out)
    }

    static func atomicCopyFile(from src: URL, to dest: URL) throws {
        let fm = FileManager.default
        let dir = dest.deletingLastPathComponent()
        try fm.createDirectory(at: dir, withIntermediateDirectories: true)
        let tmp = dir.appendingPathComponent(".\(dest.lastPathComponent).\(UUID().uuidString.prefix(8)).tmp")
        do {
            try fm.copyItem(at: src, to: tmp)
            if fm.fileExists(atPath: dest.path) {
                _ = try fm.replaceItemAt(dest, withItemAt: tmp)
            } else {
                try fm.moveItem(at: tmp, to: dest)
            }
        } catch {
            try? fm.removeItem(at: tmp)
            throw error
        }
    }

    static func requiredDiskBytes(_ totalBytes: Int64) -> Int64 {
        let clamped = max(Int64(0), totalBytes)
        if clamped > Int64.max / 22 { return Int64.max }
        return max(Int64(1), (clamped * 22 + 9) / 10)
    }

    static func freeDiskBytes(at path: URL) -> Int64 {
        var probe = path.standardizedFileURL
        let fm = FileManager.default
        while !fm.fileExists(atPath: probe.path) {
            let parent = probe.deletingLastPathComponent()
            if parent.path == probe.path { break }
            probe = parent
        }
        if let vals = try? probe.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey, .volumeAvailableCapacityKey]) {
            if let cap = vals.volumeAvailableCapacityForImportantUsage, cap > 0 { return cap }
            if let cap = vals.volumeAvailableCapacity { return Int64(cap) }
        }
        return Int64.max
    }

    static func formatBytes(_ numBytes: Int64) -> String {
        var val = Double(max(Int64(0), numBytes))
        let units = ["B", "KB", "MB", "GB"]
        for (i, u) in units.enumerated() {
            if val < 1024.0 || i == units.count - 1 {
                return i == 0 ? "\(Int64(val)) B" : String(format: "%.1f %@", val, u)
            }
            val /= 1024.0
        }
        return "\(numBytes) B"
    }

    static func pruneEmptyParents(startDir: URL, stopRoot: URL) {
        let fm = FileManager.default
        let rootRes = stopRoot.standardizedFileURL.resolvingSymlinksInPath().path
        let prefix = rootRes.hasSuffix("/") ? rootRes : rootRes + "/"
        var cur = startDir.standardizedFileURL
        while true {
            let curRes = cur.resolvingSymlinksInPath().path
            if curRes == rootRes || !curRes.hasPrefix(prefix) { break }
            if isSymlinkOrUnreadable(cur) { break }
            guard let items = try? fm.contentsOfDirectory(atPath: cur.path), items.isEmpty else { break }
            if (try? fm.removeItem(at: cur)) == nil { break }
            let parent = cur.deletingLastPathComponent()
            if parent.path == cur.path { break }
            cur = parent
        }
    }

    public static func addonsRoot(dataDir: URL) throws -> URL {
        let dd = dataDir.standardizedFileURL
        if isSymlinkOrUnreadable(dd) {
            throw ManifestError("Refusing symlinked data directory.")
        }
        let root = dd.appendingPathComponent("addons", isDirectory: true)
        if isSymlinkOrUnreadable(root) {
            throw ManifestError("Refusing symlinked addons directory.")
        }
        return root
    }

    static func journalURL(dataDir: URL) throws -> URL {
        try addonsRoot(dataDir: dataDir).appendingPathComponent("journal.json")
    }

    static func installedRoot(dataDir: URL) throws -> URL {
        let inst = try addonsRoot(dataDir: dataDir).appendingPathComponent("installed", isDirectory: true)
        if isSymlinkOrUnreadable(inst) {
            throw ManifestError("Refusing symlinked addons/installed directory.")
        }
        return inst
    }

    static func parseEntry(_ raw: [String: Any]) -> StagedAddonEntry? {
        guard let rel = raw["relPath"] as? String,
              let existed = JsonValues.asBool(raw["existedBefore"]),
              let origSha = raw["originalSha256"] as? String,
              let instSha = raw["installedSha256"] as? String,
              let sizeInt = JsonValues.asInt(raw["size"]), sizeInt >= 0,
              !isUnsafeRelativePath(rel) else { return nil }
        let oLow = origSha.lowercased()
        let iLow = instSha.lowercased()
        if existed && !matches(sha256Regex, oLow) { return nil }
        if !matches(sha256Regex, iLow) { return nil }
        return StagedAddonEntry(
            relPath: normalizeRelSlashes(rel),
            existedBefore: existed,
            originalSha256: oLow,
            installedSha256: iLow,
            size: Int64(sizeInt)
        )
    }

    static func parseRecord(_ doc: [String: Any], expectedId: String? = nil, strict: Bool = true) -> StagedAddonRecord? {
        guard let aid = doc["id"] as? String, !aid.contains(".."), matches(idRegex, aid) else { return nil }
        if let exp = expectedId, aid != exp { return nil }
        guard let rawEntries = doc["entries"] as? [Any] else { return nil }
        var entries: [StagedAddonEntry] = []
        var seen: Set<String> = []
        for item in rawEntries {
            guard let dict = item as? [String: Any], let parsed = parseEntry(dict) else {
                if strict { return nil }
                continue
            }
            let low = parsed.relPath.lowercased()
            if seen.contains(low) {
                if strict { return nil }
                continue
            }
            seen.insert(low)
            entries.append(parsed)
        }
        let fileCount: Int
        if let rawFc = doc["fileCount"] {
            guard !JsonValues.isBool(rawFc), let fc = JsonValues.asInt(rawFc) else { return nil }
            fileCount = fc
        } else if strict {
            return nil
        } else {
            fileCount = entries.count
        }
        if strict && fileCount != entries.count { return nil }
        let totalBytes = Int64(max(0, JsonValues.asInt(doc["totalBytes"]) ?? entries.reduce(0) { $0 + Int($1.size) }))
        return StagedAddonRecord(
            id: aid,
            version: (doc["version"] as? String) ?? "",
            installedAtUtc: (doc["installedAtUtc"] as? String) ?? "",
            fileCount: fileCount,
            totalBytes: totalBytes,
            entries: entries
        )
    }

    public static func listInstalledAddons(dataDir: URL) throws -> [StagedAddonRecord] {
        let fm = FileManager.default
        let inst = try installedRoot(dataDir: dataDir)
        if !fm.fileExists(atPath: inst.path) {
            if isSymlinkOrUnreadable(inst) {
                throw ManifestError("Installed add-on directory is symlinked or unreadable.")
            }
            return []
        }
        let children: [URL]
        do {
            children = try fm.contentsOfDirectory(at: inst, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey])
        } catch {
            throw ManifestError("Failed to read installed add-on directory: \(error.localizedDescription)")
        }
        var found: [StagedAddonRecord] = []
        for child in children.sorted(by: { $0.lastPathComponent.lowercased() < $1.lastPathComponent.lowercased() }) {
            let name = child.lastPathComponent
            if name.hasPrefix(".") || isSymlinkOrUnreadable(child) || name.contains("..") || !matches(idRegex, name) { continue }
            var isDir: ObjCBool = false
            if !fm.fileExists(atPath: child.path, isDirectory: &isDir) || !isDir.boolValue { continue }
            let meta = child.appendingPathComponent("manifest.json")
            var metaIsDir: ObjCBool = false
            if isSymlinkOrUnreadable(meta) || !fm.fileExists(atPath: meta.path, isDirectory: &metaIsDir) || metaIsDir.boolValue {
                throw ManifestError("Missing or invalid add-on manifest for '\(name)'.")
            }
            let data: Data
            do {
                data = try Data(contentsOf: meta)
            } catch {
                throw ManifestError("Corrupt add-on manifest for '\(name)': \(error.localizedDescription)")
            }
            guard let doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
                  let rec = parseRecord(doc, expectedId: name, strict: true) else {
                throw ManifestError("Corrupt or incomplete add-on manifest for '\(name)'.")
            }
            found.append(rec)
        }
        return found
    }

    static func restoreEntries(_ entries: [StagedAddonEntry], backupDir: URL, gameDir: URL, verifyInstalled: Bool = false) throws -> Int {
        let fm = FileManager.default
        let gd = gameDir.standardizedFileURL
        var isDir: ObjCBool = false
        guard !isSymlinkOrUnreadable(gd), fm.fileExists(atPath: gd.path, isDirectory: &isDir), isDir.boolValue else {
            throw ManifestError("Game directory is invalid or symlinked.")
        }
        for entry in entries {
            if isUnsafeRelativePath(entry.relPath) {
                throw ManifestError("Unsafe add-on entry path: \(entry.relPath)")
            }
            if entry.existedBefore {
                let bak = backupDir.appendingPathComponent(entry.relPath)
                try ensureNoSymlinkChain(root: backupDir, candidate: bak)
                guard fm.fileExists(atPath: bak.path) else {
                    throw ManifestError("Missing add-on backup file: \(entry.relPath)")
                }
                if try sha256File(at: bak) != entry.originalSha256 {
                    throw ManifestError("Add-on backup checksum mismatch: \(entry.relPath)")
                }
            }
            if verifyInstalled {
                let dest = gd.appendingPathComponent(entry.relPath)
                try ensureNoSymlinkChain(root: gd, candidate: dest)
                var destIsDir: ObjCBool = false
                let exists = fm.fileExists(atPath: dest.path, isDirectory: &destIsDir)
                if entry.existedBefore {
                    guard exists, !destIsDir.boolValue else {
                        throw ManifestError("Add-on destination file was modified externally: \(entry.relPath)")
                    }
                    let curSha = try sha256File(at: dest)
                    if curSha != entry.installedSha256 && curSha != entry.originalSha256 {
                        throw ManifestError("Add-on destination file was modified externally: \(entry.relPath)")
                    }
                } else if exists {
                    if try destIsDir.boolValue || sha256File(at: dest) != entry.installedSha256 {
                        throw ManifestError("Add-on destination file was modified externally: \(entry.relPath)")
                    }
                }
            }
        }
        var restored = 0
        for entry in entries.reversed() {
            let dest = gd.appendingPathComponent(entry.relPath)
            try ensureNoSymlinkChain(root: gd, candidate: dest)
            if entry.existedBefore {
                let bak = backupDir.appendingPathComponent(entry.relPath)
                try atomicCopyFile(from: bak, to: dest)
                restored += 1
            } else if fm.fileExists(atPath: dest.path) {
                var destIsDir: ObjCBool = false
                if fm.fileExists(atPath: dest.path, isDirectory: &destIsDir), destIsDir.boolValue {
                    throw ManifestError("Refusing to delete directory during add-on restore: \(entry.relPath)")
                }
                try fm.removeItem(at: dest)
                pruneEmptyParents(startDir: dest.deletingLastPathComponent(), stopRoot: gd)
                restored += 1
            }
        }
        return restored
    }

    public static func recoverInterruptedAddon(dataDir: URL, gameDir: URL) throws -> AddonInstallResult? {
        let fm = FileManager.default
        let jpath = try journalURL(dataDir: dataDir)
        if !fm.fileExists(atPath: jpath.path) {
            if isSymlinkOrUnreadable(jpath) { throw ManifestError("Refusing symlinked add-on journal.") }
            return nil
        }
        if isSymlinkOrUnreadable(jpath) { throw ManifestError("Refusing symlinked add-on journal.") }
        let data = try Data(contentsOf: jpath)
        guard var doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let rec = parseRecord(doc, strict: true) else {
            throw ManifestError("Invalid add-on journal record.")
        }
        let addonDir = try installedRoot(dataDir: dataDir).appendingPathComponent(rec.id, isDirectory: true)
        try ensureNoSymlinkChain(root: try addonsRoot(dataDir: dataDir), candidate: addonDir)
        let phase = doc["phase"] as? String
        if phase == "committed" {
            if fm.fileExists(atPath: jpath.path) {
                try fm.removeItem(at: jpath)
            }
            return AddonInstallResult(id: rec.id, fileCount: rec.fileCount, totalBytes: rec.totalBytes, recoveredCount: 0)
        }
        if phase == "installing" {
            let meta = addonDir.appendingPathComponent("manifest.json")
            if fm.fileExists(atPath: meta.path) || isSymlinkOrUnreadable(meta) {
                var metaIsDir: ObjCBool = false
                guard !isSymlinkOrUnreadable(meta), fm.fileExists(atPath: meta.path, isDirectory: &metaIsDir), !metaIsDir.boolValue else {
                    throw ManifestError("Refusing symlinked or invalid add-on manifest during recovery.")
                }
                let mdata: Data
                do {
                    mdata = try Data(contentsOf: meta)
                } catch {
                    throw ManifestError("Corrupt add-on manifest during recovery for '\(rec.id)': \(error.localizedDescription)")
                }
                guard let mdoc = (try? JSONSerialization.jsonObject(with: mdata)) as? [String: Any],
                      parseRecord(mdoc, expectedId: rec.id, strict: true) != nil else {
                    throw ManifestError("Corrupt or incomplete add-on manifest during recovery for '\(rec.id)'.")
                }
                if fm.fileExists(atPath: jpath.path) {
                    try fm.removeItem(at: jpath)
                }
                return AddonInstallResult(id: rec.id, fileCount: rec.fileCount, totalBytes: rec.totalBytes, recoveredCount: 0)
            }
        }
        let restored: Int
        if phase == "restored" || phase == "preparing" {
            restored = 0
        } else {
            restored = try restoreEntries(
                rec.entries,
                backupDir: addonDir.appendingPathComponent("backups"),
                gameDir: gameDir,
                verifyInstalled: phase == "removing"
            )
            doc["phase"] = "restored"
            try atomicWriteJson(to: jpath, obj: doc)
        }
        if fm.fileExists(atPath: addonDir.path) && !isSymlinkOrUnreadable(addonDir) {
            try fm.removeItem(at: addonDir)
        }
        if fm.fileExists(atPath: jpath.path) {
            try fm.removeItem(at: jpath)
        }
        return AddonInstallResult(id: rec.id, fileCount: rec.fileCount, totalBytes: rec.totalBytes, recoveredCount: restored)
    }

    static func collectFilesStrict(rootDir: URL, curDir: URL, out: inout [(String, URL)], seenLow: inout Set<String>) throws {
        let fm = FileManager.default
        let children = try fm.contentsOfDirectory(at: curDir, includingPropertiesForKeys: [.isDirectoryKey])
            .sorted { $0.lastPathComponent.lowercased() < $1.lastPathComponent.lowercased() }
        let rootPath = rootDir.standardizedFileURL.path
        let prefix = rootPath.hasSuffix("/") ? rootPath : rootPath + "/"
        for child in children {
            if isSymlinkOrUnreadable(child) {
                throw ManifestError("Refusing symlink inside add-on source: \(child.lastPathComponent)")
            }
            var isDir: ObjCBool = false
            fm.fileExists(atPath: child.path, isDirectory: &isDir)
            if isDir.boolValue {
                try collectFilesStrict(rootDir: rootDir, curDir: child, out: &out, seenLow: &seenLow)
            } else {
                let cpath = child.standardizedFileURL.path
                guard cpath.hasPrefix(prefix) else { throw ManifestError("Add-on file escapes source dir.") }
                let rel = normalizeRelSlashes(String(cpath.dropFirst(prefix.count)))
                if isUnsafeRelativePath(rel) { throw ManifestError("Unsafe add-on source path: \(rel)") }
                let low = rel.lowercased()
                if seenLow.contains(low) { throw ManifestError("Duplicate add-on file path (case-insensitive): \(rel)") }
                seenLow.insert(low)
                out.append((rel, child))
            }
        }
    }

    public static func installStagedAddon(
        addonId: String,
        version: String,
        sourceDir: URL,
        gameDir: URL,
        dataDir: URL,
        allowConflict: Bool = false,
        availableBytesOverride: Int64? = nil
    ) throws -> AddonInstallResult {
        let fm = FileManager.default
        let aid = try validateId(addonId, label: "add-on")
        let jpath = try journalURL(dataDir: dataDir)
        if fm.fileExists(atPath: jpath.path) || isSymlinkOrUnreadable(jpath) {
            throw ManifestError("An interrupted add-on transaction must be recovered first.")
        }
        let gd = gameDir.standardizedFileURL
        let src = sourceDir.standardizedFileURL
        var isDir: ObjCBool = false
        guard !isSymlinkOrUnreadable(gd), fm.fileExists(atPath: gd.path, isDirectory: &isDir), isDir.boolValue else {
            throw ManifestError("Game directory is invalid or symlinked.")
        }
        var srcIsDir: ObjCBool = false
        guard !isSymlinkOrUnreadable(src), fm.fileExists(atPath: src.path, isDirectory: &srcIsDir), srcIsDir.boolValue else {
            throw ManifestError("Add-on source directory is invalid or symlinked.")
        }
        let instRoot = try installedRoot(dataDir: dataDir)
        let addonDir = instRoot.appendingPathComponent(aid, isDirectory: true)
        if fm.fileExists(atPath: addonDir.path) || isSymlinkOrUnreadable(addonDir) {
            throw ManifestError("Add-on '\(aid)' is already installed.")
        }
        var payload: [(String, URL)] = []
        var seenLow: Set<String> = []
        try collectFilesStrict(rootDir: src, curDir: src, out: &payload, seenLow: &seenLow)
        guard !payload.isEmpty else {
            throw ManifestError("Add-on source directory contains no files.")
        }
        if !allowConflict {
            var claims: [String: String] = [:]
            for rec in try listInstalledAddons(dataDir: dataDir) {
                for e in rec.entries { claims[e.relPath.lowercased()] = rec.id }
            }
            for (rel, _) in payload {
                if let other = claims[rel.lowercased()] {
                    throw ManifestError("Add-on \(aid) conflicts with installed add-on \(other) on \(rel).")
                }
            }
        }

        var payloadBytes: Int64 = 0
        var backupBytes: Int64 = 0
        var entries: [StagedAddonEntry] = []
        for (rel, srcFile) in payload {
            let dest = gd.appendingPathComponent(rel)
            try ensureNoSymlinkChain(root: gd, candidate: dest)
            let attrs = try fm.attributesOfItem(atPath: srcFile.path)
            let sz = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            payloadBytes += sz
            var existed = false
            var origSha = ""
            var destIsDir: ObjCBool = false
            if fm.fileExists(atPath: dest.path, isDirectory: &destIsDir) {
                if destIsDir.boolValue {
                    throw ManifestError("Cannot overwrite directory with add-on file: \(rel)")
                }
                existed = true
                let dattrs = try fm.attributesOfItem(atPath: dest.path)
                backupBytes += (dattrs[.size] as? NSNumber)?.int64Value ?? 0
                origSha = try sha256File(at: dest)
            }
            let instSha = try sha256File(at: srcFile)
            entries.append(StagedAddonEntry(relPath: rel, existedBefore: existed, originalSha256: origSha, installedSha256: instSha, size: sz))
        }

        let reqBytes = requiredDiskBytes(payloadBytes + backupBytes)
        let avail = availableBytesOverride ?? min(freeDiskBytes(at: dataDir), freeDiskBytes(at: gd))
        if avail < reqBytes {
            throw ManifestError("Not enough disk space to install add-on (\(formatBytes(reqBytes)) needed, \(formatBytes(avail)) available).")
        }

        let isoFmt = ISO8601DateFormatter()
        isoFmt.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        var doc: [String: Any] = [
            "id": aid,
            "version": version,
            "installedAtUtc": isoFmt.string(from: Date()),
            "phase": "preparing",
            "fileCount": entries.count,
            "totalBytes": payloadBytes,
            "entries": entries.map { e -> [String: Any] in
                [
                    "relPath": e.relPath,
                    "existedBefore": e.existedBefore,
                    "originalSha256": e.originalSha256,
                    "installedSha256": e.installedSha256,
                    "size": e.size,
                ]
            },
        ]
        try atomicWriteJson(to: jpath, obj: doc)
        let backupDir = addonDir.appendingPathComponent("backups", isDirectory: true)
        do {
            try fm.createDirectory(at: backupDir, withIntermediateDirectories: true)
            for entry in entries where entry.existedBefore {
                let srcOrig = gd.appendingPathComponent(entry.relPath)
                let bak = backupDir.appendingPathComponent(entry.relPath)
                try ensureNoSymlinkChain(root: backupDir, candidate: bak)
                try atomicCopyFile(from: srcOrig, to: bak)
                if try sha256File(at: bak) != entry.originalSha256 {
                    throw ManifestError("Backup checksum verification failed for \(entry.relPath).")
                }
            }
            doc["phase"] = "installing"
            try atomicWriteJson(to: jpath, obj: doc)
        } catch {
            try? fm.removeItem(at: addonDir)
            if !fm.fileExists(atPath: addonDir.path) && !isSymlinkOrUnreadable(addonDir) {
                try? fm.removeItem(at: jpath)
            }
            throw error
        }

        var committed = false
        do {
            for (idx, item) in payload.enumerated() {
                let (rel, srcFile) = item
                let dest = gd.appendingPathComponent(rel)
                try ensureNoSymlinkChain(root: gd, candidate: dest)
                try atomicCopyFile(from: srcFile, to: dest)
                if try sha256File(at: dest) != entries[idx].installedSha256 {
                    throw ManifestError("Installed checksum verification failed for \(rel).")
                }
            }
            var manifestDoc = doc
            manifestDoc.removeValue(forKey: "phase")
            try atomicWriteJson(to: addonDir.appendingPathComponent("manifest.json"), obj: manifestDoc)
            committed = true
            doc["phase"] = "committed"
            try atomicWriteJson(to: jpath, obj: doc)
            if fm.fileExists(atPath: jpath.path) {
                try fm.removeItem(at: jpath)
            }
        } catch {
            if !committed, (try? restoreEntries(entries, backupDir: backupDir, gameDir: gd)) != nil {
                do {
                    doc["phase"] = "restored"
                    try atomicWriteJson(to: jpath, obj: doc)
                    if fm.fileExists(atPath: addonDir.path) && !isSymlinkOrUnreadable(addonDir) {
                        try fm.removeItem(at: addonDir)
                    }
                    if fm.fileExists(atPath: jpath.path) {
                        try fm.removeItem(at: jpath)
                    }
                } catch {
                    // Retain journal (and addonDir if phase write failed) for startup recovery.
                }
            }
            throw error
        }
        return AddonInstallResult(id: aid, fileCount: entries.count, totalBytes: payloadBytes, recoveredCount: 0)
    }

    public static func removeStagedAddon(addonId: String, gameDir: URL, dataDir: URL) throws -> AddonInstallResult {
        let fm = FileManager.default
        let aid = try validateId(addonId, label: "add-on")
        let jpath = try journalURL(dataDir: dataDir)
        if fm.fileExists(atPath: jpath.path) || isSymlinkOrUnreadable(jpath) {
            throw ManifestError("An interrupted add-on transaction must be recovered first.")
        }
        let addonDir = try installedRoot(dataDir: dataDir).appendingPathComponent(aid, isDirectory: true)
        try ensureNoSymlinkChain(root: try addonsRoot(dataDir: dataDir), candidate: addonDir)
        let meta = addonDir.appendingPathComponent("manifest.json")
        guard fm.fileExists(atPath: meta.path), !isSymlinkOrUnreadable(meta) else {
            throw ManifestError("Add-on '\(aid)' is not installed.")
        }
        let data = try Data(contentsOf: meta)
        guard var doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              let rec = parseRecord(doc, expectedId: aid, strict: true) else {
            throw ManifestError("Corrupt or incomplete add-on manifest for '\(aid)'.")
        }
        let myPaths = Set(rec.entries.map { $0.relPath.lowercased() })
        for other in try listInstalledAddons(dataDir: dataDir) where other.id != aid {
            for oe in other.entries where myPaths.contains(oe.relPath.lowercased()) {
                throw ManifestError("Add-on \(aid) conflicts with installed add-on \(other.id) on \(oe.relPath).")
            }
        }
        doc["phase"] = "removing"
        try atomicWriteJson(to: jpath, obj: doc)
        let restored = try restoreEntries(rec.entries, backupDir: addonDir.appendingPathComponent("backups"), gameDir: gameDir, verifyInstalled: true)
        doc["phase"] = "restored"
        try atomicWriteJson(to: jpath, obj: doc)
        try fm.removeItem(at: addonDir)
        if fm.fileExists(atPath: jpath.path) {
            try fm.removeItem(at: jpath)
        }
        return AddonInstallResult(id: rec.id, fileCount: rec.fileCount, totalBytes: rec.totalBytes, recoveredCount: restored)
    }
}

public enum ModManager {
    static let defaultMaxModZipBytes: Int64 = 512 * 1024 * 1024
    static let minMaxModZipBytes: Int64 = 1024 * 1024
    static let maxMaxModZipBytes: Int64 = 2 * 1024 * 1024 * 1024
    static let maxMetadataBytes: Int64 = 1024 * 1024
    static let defaultThumbnails = ["thumbnail.png", "preview.png", "icon.png"]
    static let imageExts: Set<String> = ["png", "jpg", "jpeg", "webp"]
    static let ignoredFiles: Set<String> = ["mod.json", ".ds_store", "thumbs.db"]

    static func modsCap(_ manifest: ResolvedManifest) -> [String: Any] {
        (manifest.capabilities["mods"] as? [String: Any]) ?? [:]
    }

    public static func maxModZipBytes(manifest: ResolvedManifest) -> Int64 {
        let cap = modsCap(manifest)
        if let raw = cap["maxZipBytes"], !JsonValues.isBool(raw), let val = JsonValues.asInt(raw) {
            return max(minMaxModZipBytes, min(maxMaxModZipBytes, Int64(val)))
        }
        return defaultMaxModZipBytes
    }

    public static func modsRoot(gameDir: URL, manifest: ResolvedManifest) throws -> URL {
        let gd = gameDir.standardizedFileURL
        if StagedAddonInstaller.isSymlinkOrUnreadable(gd) {
            throw ManifestError("Refusing symlinked game directory.")
        }
        let rawDir = (modsCap(manifest)["modsDir"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let rel = rawDir.isEmpty ? "mods" : rawDir
        if StagedAddonInstaller.isUnsafeRelativePath(rel) {
            throw ManifestError("Unsafe capabilities.mods.modsDir: \(rel)")
        }
        let cand = gd.appendingPathComponent(StagedAddonInstaller.normalizeRelSlashes(rel), isDirectory: true)
        return try StagedAddonInstaller.ensureNoSymlinkChain(root: gd, candidate: cand)
    }

    static func collectModFiles(rootDir: URL, curDir: URL, out: inout [String]) {
        let fm = FileManager.default
        guard let children = try? fm.contentsOfDirectory(at: curDir, includingPropertiesForKeys: [.isDirectoryKey]) else { return }
        let rootPath = rootDir.standardizedFileURL.path
        let prefix = rootPath.hasSuffix("/") ? rootPath : rootPath + "/"
        for child in children.sorted(by: { $0.lastPathComponent.lowercased() < $1.lastPathComponent.lowercased() }) {
            if StagedAddonInstaller.isSymlinkOrUnreadable(child) { continue }
            var isDir: ObjCBool = false
            fm.fileExists(atPath: child.path, isDirectory: &isDir)
            if isDir.boolValue {
                collectModFiles(rootDir: rootDir, curDir: child, out: &out)
            } else {
                let cpath = child.standardizedFileURL.path
                guard cpath.hasPrefix(prefix) else { continue }
                let rel = StagedAddonInstaller.normalizeRelSlashes(String(cpath.dropFirst(prefix.count)))
                let fname = child.lastPathComponent.lowercased()
                if ignoredFiles.contains(rel.lowercased()) || ignoredFiles.contains(fname) { continue }
                out.append(rel)
            }
        }
    }

    static func loadSingleMod(modDir: URL, modId: String) throws -> ModPackageInfo {
        let fm = FileManager.default
        var name = modId
        var version = ""
        var author = ""
        var desc = ""
        var thumbRel: String? = nil
        let metaURL = modDir.appendingPathComponent("mod.json")
        if fm.fileExists(atPath: metaURL.path) || StagedAddonInstaller.isSymlinkOrUnreadable(metaURL) {
            if StagedAddonInstaller.isSymlinkOrUnreadable(metaURL) {
                throw ManifestError("Refusing symlinked mod.json in \(modId)")
            }
            let attrs = try? fm.attributesOfItem(atPath: metaURL.path)
            let sz = (attrs?[.size] as? NSNumber)?.int64Value ?? 0
            if sz <= maxMetadataBytes,
               let data = try? Data(contentsOf: metaURL),
               let raw = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] {
                if let n = raw["name"] as? String, !n.trimmingCharacters(in: .whitespaces).isEmpty {
                    name = n.trimmingCharacters(in: .whitespaces)
                }
                if let v = raw["version"] as? String { version = v.trimmingCharacters(in: .whitespaces) }
                if let a = raw["author"] as? String { author = a.trimmingCharacters(in: .whitespaces) }
                if let d = raw["description"] as? String { desc = d.trimmingCharacters(in: .whitespaces) }
                if let t = raw["thumbnail"] as? String, !t.trimmingCharacters(in: .whitespaces).isEmpty {
                    thumbRel = t.trimmingCharacters(in: .whitespaces)
                }
            }
        }
        var candidates: [String] = []
        if let tr = thumbRel, !StagedAddonInstaller.isUnsafeRelativePath(tr) {
            candidates.append(StagedAddonInstaller.normalizeRelSlashes(tr))
        }
        candidates.append(contentsOf: defaultThumbnails)
        var thumbAbs: String? = nil
        for rel in candidates {
            let p = modDir.appendingPathComponent(rel)
            if !imageExts.contains(p.pathExtension.lowercased()) { continue }
            guard let safe = try? StagedAddonInstaller.ensureNoSymlinkChain(root: modDir, candidate: p) else { continue }
            if fm.fileExists(atPath: safe.path) {
                thumbAbs = safe.path
                break
            }
        }
        var relFiles: [String] = []
        collectModFiles(rootDir: modDir, curDir: modDir, out: &relFiles)
        relFiles.sort { $0.lowercased() < $1.lowercased() }
        return ModPackageInfo(id: modId, name: name, version: version, author: author, description: desc, thumbnailPath: thumbAbs, relFiles: relFiles, enabled: true)
    }

    public static func discoverMods(gameDir: URL, manifest: ResolvedManifest) throws -> [ModPackageInfo] {
        let fm = FileManager.default
        let root = try modsRoot(gameDir: gameDir, manifest: manifest)
        if !fm.fileExists(atPath: root.path) { return [] }
        if StagedAddonInstaller.isSymlinkOrUnreadable(root) {
            throw ManifestError("Mods directory is not a valid regular directory.")
        }
        guard let children = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey]) else {
            return []
        }
        var found: [ModPackageInfo] = []
        for child in children.sorted(by: { $0.lastPathComponent.lowercased() < $1.lastPathComponent.lowercased() }) {
            let name = child.lastPathComponent
            if name.hasPrefix(".") || StagedAddonInstaller.isSymlinkOrUnreadable(child) || name.contains("..") || !StagedAddonInstaller.matches(StagedAddonInstaller.idRegex, name) {
                continue
            }
            var isDir: ObjCBool = false
            if !fm.fileExists(atPath: child.path, isDirectory: &isDir) || !isDir.boolValue { continue }
            if let info = try? loadSingleMod(modDir: child, modId: name) {
                found.append(info)
            }
        }
        return found
    }

    public static func computeModConflicts(_ modsInLoadOrder: [ModPackageInfo]) -> [String: ModConflictSummary] {
        var claims: [String: [(String, String)]] = [:]
        for mod in modsInLoadOrder where mod.enabled {
            var seen: Set<String> = []
            for rel in mod.relFiles {
                let norm = StagedAddonInstaller.normalizeRelSlashes(rel)
                let key = norm.lowercased()
                if norm.isEmpty || seen.contains(key) { continue }
                seen.insert(key)
                claims[key, default: []].append((mod.id, norm))
            }
        }
        var conflictFiles: [String: Set<String>] = [:]
        var overriddenBy: [String: [String: String]] = [:]
        var winCounts: [String: Int] = [:]
        for mod in modsInLoadOrder {
            conflictFiles[mod.id] = []
            overriddenBy[mod.id] = [:]
            winCounts[mod.id] = 0
        }
        for claimants in claims.values where claimants.count >= 2 {
            let (winnerId, winnerRel) = claimants[0]
            conflictFiles[winnerId, default: []].insert(winnerRel)
            winCounts[winnerId, default: 0] += 1
            for (loserId, loserRel) in claimants.dropFirst() {
                conflictFiles[loserId, default: []].insert(loserRel)
                overriddenBy[loserId, default: [:]][loserRel] = winnerId
            }
        }
        var out: [String: ModConflictSummary] = [:]
        for mod in modsInLoadOrder {
            let cf = (conflictFiles[mod.id] ?? []).sorted { $0.lowercased() < $1.lowercased() }
            let ob = overriddenBy[mod.id] ?? [:]
            out[mod.id] = ModConflictSummary(modId: mod.id, conflictFiles: cf, overriddenBy: ob, winningCount: winCounts[mod.id] ?? 0, overriddenCount: ob.count)
        }
        return out
    }

    private static func readU16LE(_ data: Data, _ offset: Int) -> UInt16 {
        UInt16(data[offset]) | (UInt16(data[offset + 1]) << 8)
    }

    private static func readU32LE(_ data: Data, _ offset: Int) -> UInt32 {
        UInt32(data[offset]) | (UInt32(data[offset + 1]) << 8) | (UInt32(data[offset + 2]) << 16) | (UInt32(data[offset + 3]) << 24)
    }

    private static func extractMemberStreaming(
        fh: FileHandle,
        dataPos: UInt64,
        compSize: UInt32,
        uncompSize: UInt32,
        method: UInt16,
        dest: URL,
        maxRemaining: Int64,
        outRel: String
    ) throws -> Int64 {
        let fm = FileManager.default
        try fh.seek(toOffset: dataPos)
        guard fm.createFile(atPath: dest.path, contents: nil),
              let outFh = try? FileHandle(forWritingTo: dest) else {
            throw ManifestError("Failed to create output file during mod import: \(outRel)")
        }
        defer { try? outFh.close() }

        let chunkSize = 65536
        var compRem = Int64(compSize)
        var entryWritten: Int64 = 0

        if method == 0 {
            while compRem > 0 {
                let toRead = Int(min(Int64(chunkSize), compRem))
                let chunk = fh.readData(ofLength: toRead)
                guard chunk.count == toRead else {
                    throw ManifestError("Truncated zip entry payload: \(outRel)")
                }
                compRem -= Int64(chunk.count)
                if entryWritten + Int64(chunk.count) > maxRemaining {
                    throw ManifestError("Mod archive exceeds maximum extracted size.")
                }
                if !chunk.isEmpty {
                    outFh.write(chunk)
                    entryWritten += Int64(chunk.count)
                }
            }
        } else if compSize == 0 {
            if uncompSize != 0 {
                throw ManifestError("Zip entry size mismatch: \(outRel)")
            }
            return 0
        } else {
            let dstBuf = UnsafeMutablePointer<UInt8>.allocate(capacity: chunkSize)
            defer { dstBuf.deallocate() }
            let dummySrc = UnsafeMutablePointer<UInt8>.allocate(capacity: 1)
            dummySrc.pointee = 0
            defer { dummySrc.deallocate() }
            var stream = compression_stream(
                dst_ptr: dstBuf,
                dst_size: chunkSize,
                src_ptr: dummySrc,
                src_size: 0,
                state: nil
            )
            let statusInit = compression_stream_init(&stream, COMPRESSION_STREAM_DECODE, COMPRESSION_ZLIB)
            guard statusInit != COMPRESSION_STATUS_ERROR else {
                throw ManifestError("Failed to initialize deflate decoder.")
            }
            defer { compression_stream_destroy(&stream) }
            var reachedEnd = false
            while !reachedEnd {
                let toRead = Int(min(Int64(chunkSize), compRem))
                let chunk = toRead > 0 ? fh.readData(ofLength: toRead) : Data()
                guard chunk.count == toRead else {
                    throw ManifestError("Truncated zip entry payload: \(outRel)")
                }
                compRem -= Int64(chunk.count)
                let flags: Int32 = (compRem == 0) ? Int32(COMPRESSION_STREAM_FINALIZE.rawValue) : 0
                try chunk.withUnsafeBytes { (rawBuf: UnsafeRawBufferPointer) in
                    let srcBase = rawBuf.baseAddress?.assumingMemoryBound(to: UInt8.self) ?? UnsafePointer(dummySrc)
                    stream.src_ptr = srcBase
                    stream.src_size = rawBuf.count
                    while true {
                        stream.dst_ptr = dstBuf
                        stream.dst_size = chunkSize
                        let st = compression_stream_process(&stream, flags)
                        let produced = chunkSize - stream.dst_size
                        if produced > 0 {
                            if entryWritten + Int64(produced) > maxRemaining {
                                throw ManifestError("Mod archive exceeds maximum extracted size.")
                            }
                            outFh.write(Data(bytes: dstBuf, count: produced))
                            entryWritten += Int64(produced)
                        }
                        if st == COMPRESSION_STATUS_END {
                            reachedEnd = true
                            break
                        } else if st == COMPRESSION_STATUS_ERROR {
                            throw ManifestError("Corrupt deflate stream in mod archive.")
                        } else if stream.src_size == 0 && stream.dst_size > 0 {
                            if flags != 0 && produced == 0 {
                                throw ManifestError("Truncated deflate stream in mod archive.")
                            }
                            if flags == 0 {
                                break
                            }
                        }
                    }
                }
            }
        }
        if entryWritten != Int64(uncompSize) {
            throw ManifestError("Zip entry size mismatch: \(outRel)")
        }
        return entryWritten
    }

    private struct ZipMember {
        let rawRel: String
        var outRel: String
        let method: UInt16
        let compSize: UInt32
        let uncompSize: UInt32
        let localOffset: UInt32
    }

    private static func sanitizeModIdFromFileName(_ zipURL: URL) -> String {
        let stem = zipURL.deletingPathExtension().lastPathComponent
        let replaced = stem.replacingOccurrences(of: "[^A-Za-z0-9_-]+", with: "-", options: .regularExpression)
        let trimmed = replaced.trimmingCharacters(in: CharacterSet(charactersIn: "-_"))
        let clipped = String(trimmed.prefix(64))
        if clipped.isEmpty || clipped.contains("..") || !StagedAddonInstaller.matches(StagedAddonInstaller.idRegex, clipped) {
            return "mod"
        }
        return clipped
    }

    public static func importModZip(
        zipURL: URL,
        gameDir: URL,
        manifest: ResolvedManifest,
        modId: String? = nil,
        availableBytesOverride: Int64? = nil
    ) throws -> ModImportResult {
        guard JsonValues.asBool(modsCap(manifest)["allowZipImport"]) == true else {
            throw ManifestError("Mod zip import is disabled in manifest.")
        }
        let fm = FileManager.default
        let zlex = zipURL.standardizedFileURL
        guard !StagedAddonInstaller.isSymlinkOrUnreadable(zlex), fm.fileExists(atPath: zlex.path) else {
            throw ManifestError("Mod archive does not exist or is a symlink.")
        }
        let root = try modsRoot(gameDir: gameDir, manifest: manifest)
        let maxBytes = maxModZipBytes(manifest: manifest)
        let explicitId = try modId.map { try StagedAddonInstaller.validateId($0, label: "mod") }

        let fh = try FileHandle(forReadingFrom: zlex)
        defer { try? fh.close() }
        let fileLen = try fh.seekToEnd()
        guard fileLen >= 22 else { throw ManifestError("Invalid zip archive (too small).") }
        let tailSize = UInt64(min(fileLen, 65557))
        try fh.seek(toOffset: fileLen - tailSize)
        let tail = fh.readData(ofLength: Int(tailSize))
        var eocdPos = -1
        if tail.count >= 22 {
            for i in stride(from: tail.count - 22, through: 0, by: -1) {
                if tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06 {
                    eocdPos = i
                    break
                }
            }
        }
        guard eocdPos >= 0 else { throw ManifestError("Invalid zip archive (missing end of central directory).") }
        let totalEntries = readU16LE(tail, eocdPos + 10)
        let cdSize = readU32LE(tail, eocdPos + 12)
        let cdOffset = readU32LE(tail, eocdPos + 16)
        if cdOffset == 0xffffffff || cdSize == 0xffffffff || totalEntries == 0xffff {
            throw ManifestError("ZIP64 archives are not supported.")
        }
        guard UInt64(cdOffset) + UInt64(cdSize) <= fileLen else {
            throw ManifestError("Invalid zip central directory bounds.")
        }
        try fh.seek(toOffset: UInt64(cdOffset))
        let cd = fh.readData(ofLength: Int(cdSize))
        guard cd.count == Int(cdSize) else { throw ManifestError("Truncated zip central directory.") }

        var members: [ZipMember] = []
        var seenRaw: Set<String> = []
        var rawTotal: Int64 = 0
        var pos = 0
        for _ in 0..<Int(totalEntries) {
            guard pos + 46 <= cd.count, readU32LE(cd, pos) == 0x02014b50 else {
                throw ManifestError("Corrupt zip central directory entry.")
            }
            let flags = readU16LE(cd, pos + 8)
            let method = readU16LE(cd, pos + 10)
            let compSize = readU32LE(cd, pos + 20)
            let uncompSize = readU32LE(cd, pos + 24)
            let nameLen = Int(readU16LE(cd, pos + 28))
            let extraLen = Int(readU16LE(cd, pos + 30))
            let commentLen = Int(readU16LE(cd, pos + 32))
            let extAttr = readU32LE(cd, pos + 38)
            let localOffset = readU32LE(cd, pos + 42)
            if compSize == 0xffffffff || uncompSize == 0xffffffff || localOffset == 0xffffffff {
                throw ManifestError("ZIP64 archives are not supported.")
            }
            let end = pos + 46 + nameLen + extraLen + commentLen
            guard end <= cd.count else { throw ManifestError("Truncated zip central directory metadata.") }
            let extraStart = pos + 46 + nameLen
            let extraEnd = extraStart + extraLen
            var epos = extraStart
            while epos + 4 <= extraEnd {
                let hdrId = readU16LE(cd, epos)
                let dataSz = Int(readU16LE(cd, epos + 2))
                if epos + 4 + dataSz > extraEnd { break }
                if hdrId == 0x0001 {
                    throw ManifestError("ZIP64 archives are not supported.")
                }
                epos += 4 + dataSz
            }
            let nameData = cd.subdata(in: (pos + 46)..<(pos + 46 + nameLen))
            let encoding: String.Encoding = (flags & 0x0800) != 0 ? .utf8 : .ascii
            guard let rawName = String(data: nameData, encoding: encoding) else {
                throw ManifestError("Invalid zip entry filename encoding.")
            }
            let name = rawName.replacingOccurrences(of: "\\", with: "/")
            pos = end
            if (flags & 0x0001) != 0 {
                throw ManifestError("Encrypted zip entries are not supported: \(name)")
            }
            if ((extAttr >> 16) & 0xF000) == 0xA000 {
                throw ManifestError("Symlink zip entries are not allowed: \(name)")
            }
            if name.isEmpty { continue }
            let isDir = name.hasSuffix("/")
            let trimmed = isDir ? String(name.dropLast(name.reversed().prefix(while: { $0 == "/" }).count)) : name
            if trimmed.isEmpty { continue }
            if StagedAddonInstaller.isUnsafeRelativePath(trimmed) {
                throw ManifestError("Unsafe archive entry path rejected: \(name)")
            }
            let norm = StagedAddonInstaller.normalizeRelSlashes(trimmed)
            if isDir { continue }
            if method != 0 && method != 8 {
                throw ManifestError("Unsupported zip compression method (\(method)) for \(norm)")
            }
            let low = norm.lowercased()
            if seenRaw.contains(low) {
                throw ManifestError("Duplicate zip entry path rejected: \(norm)")
            }
            seenRaw.insert(low)
            rawTotal += Int64(uncompSize)
            if rawTotal > maxBytes {
                throw ManifestError("Mod archive exceeds maximum extracted size (\(StagedAddonInstaller.formatBytes(maxBytes))).")
            }
            members.append(ZipMember(rawRel: norm, outRel: norm, method: method, compSize: compSize, uncompSize: uncompSize, localOffset: localOffset))
        }
        guard !members.isEmpty else { throw ManifestError("Mod archive contains no files.") }

        var topSegs: Set<String> = []
        var hasRootFile = false
        for m in members {
            if let slash = m.rawRel.firstIndex(of: "/") {
                topSegs.insert(String(m.rawRel[..<slash]).lowercased())
            } else {
                hasRootFile = true
            }
        }
        let stripLen: Int
        if topSegs.count == 1 && !hasRootFile, let slash = members[0].rawRel.firstIndex(of: "/") {
            stripLen = members[0].rawRel.distance(from: members[0].rawRel.startIndex, to: slash) + 1
        } else {
            stripLen = 0
        }
        var seenMapped: Set<String> = []
        for i in 0..<members.count {
            let outRel = stripLen > 0 ? String(members[i].rawRel.dropFirst(stripLen)) : members[i].rawRel
            if StagedAddonInstaller.isUnsafeRelativePath(outRel) {
                throw ManifestError("Unsafe normalized entry path rejected: \(outRel)")
            }
            let low = outRel.lowercased()
            if seenMapped.contains(low) {
                throw ManifestError("Duplicate normalized entry path rejected: \(outRel)")
            }
            seenMapped.insert(low)
            members[i].outRel = outRel
        }

        let reqBytes = StagedAddonInstaller.requiredDiskBytes(rawTotal)
        let avail = availableBytesOverride ?? StagedAddonInstaller.freeDiskBytes(at: root)
        if avail < reqBytes {
            throw ManifestError("Not enough disk space to import mod (\(StagedAddonInstaller.formatBytes(reqBytes)) needed, \(StagedAddonInstaller.formatBytes(avail)) available).")
        }

        try fm.createDirectory(at: root, withIntermediateDirectories: true)
        let staging = root.appendingPathComponent(".import-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: staging, withIntermediateDirectories: true)
        var extractedTotal: Int64 = 0
        var targetId = explicitId
        let targetDir: URL
        do {
            for m in members {
                let dest = staging.appendingPathComponent(m.outRel)
                try StagedAddonInstaller.ensureNoSymlinkChain(root: staging, candidate: dest)
                try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
                try fh.seek(toOffset: UInt64(m.localOffset))
                let lh = fh.readData(ofLength: 30)
                guard lh.count == 30, readU32LE(lh, 0) == 0x04034b50 else {
                    throw ManifestError("Corrupt zip local header for \(m.outRel)")
                }
                if (readU16LE(lh, 6) & 0x0001) != 0 {
                    throw ManifestError("Encrypted zip entries are not supported: \(m.outRel)")
                }
                let dataPos = UInt64(m.localOffset) + 30 + UInt64(readU16LE(lh, 26)) + UInt64(readU16LE(lh, 28))
                guard dataPos + UInt64(m.compSize) <= fileLen else {
                    throw ManifestError("Zip entry exceeds archive bounds: \(m.outRel)")
                }
                let remaining = max(Int64(0), maxBytes - extractedTotal)
                let written = try extractMemberStreaming(
                    fh: fh,
                    dataPos: dataPos,
                    compSize: m.compSize,
                    uncompSize: m.uncompSize,
                    method: m.method,
                    dest: dest,
                    maxRemaining: remaining,
                    outRel: m.outRel
                )
                extractedTotal += written
                if extractedTotal > maxBytes {
                    throw ManifestError("Mod archive exceeds maximum extracted size (\(StagedAddonInstaller.formatBytes(maxBytes))).")
                }
            }
            if targetId == nil {
                let metaFile = staging.appendingPathComponent("mod.json")
                if fm.fileExists(atPath: metaFile.path), !StagedAddonInstaller.isSymlinkOrUnreadable(metaFile),
                   let data = try? Data(contentsOf: metaFile),
                   Int64(data.count) <= maxMetadataBytes,
                   let mdoc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
                   let rawId = mdoc["id"] as? String {
                    let cand = rawId.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !cand.contains("..") && StagedAddonInstaller.matches(StagedAddonInstaller.idRegex, cand) {
                        targetId = cand
                    }
                }
            }
            let finalId = targetId ?? sanitizeModIdFromFileName(zlex)
            targetDir = root.appendingPathComponent(finalId, isDirectory: true)
            if fm.fileExists(atPath: targetDir.path) || StagedAddonInstaller.isSymlinkOrUnreadable(targetDir) {
                throw ManifestError("Mod '\(finalId)' is already installed.")
            }
            try StagedAddonInstaller.ensureNoSymlinkChain(root: root, candidate: targetDir)
            try fm.moveItem(at: staging, to: targetDir)
            targetId = finalId
        } catch {
            try? fm.removeItem(at: staging)
            throw error
        }
        let modInfo = try loadSingleMod(modDir: targetDir, modId: targetId!)
        return ModImportResult(mod: modInfo, fileCount: members.count, totalBytes: extractedTotal)
    }

    public static func mergeDiscoveredMods(currentItems: [Any], discovered: [ModPackageInfo]) -> [[String: Any]] {
        var byId: [String: ModPackageInfo] = [:]
        for m in discovered { byId[m.id] = m }
        var result: [[String: Any]] = []
        var seen: Set<String> = []
        for entry in currentItems {
            if var dict = entry as? [String: Any] {
                let eid = (dict["id"] as? String) ?? ""
                if !eid.isEmpty, let meta = byId[eid] {
                    seen.insert(eid)
                    if dict["name"] == nil { dict["name"] = meta.name }
                    applyMeta(&dict, meta)
                }
                result.append(dict)
            } else if let str = entry as? String {
                if let meta = byId[str] {
                    seen.insert(str)
                    var d: [String: Any] = ["id": meta.id, "name": meta.name, "enabled": true]
                    applyMeta(&d, meta)
                    result.append(d)
                } else {
                    result.append(["id": str, "name": str, "enabled": true])
                }
            }
        }
        for meta in discovered where !seen.contains(meta.id) {
            var d: [String: Any] = ["id": meta.id, "name": meta.name, "enabled": meta.enabled]
            applyMeta(&d, meta)
            result.append(d)
        }
        return result
    }

    private static func applyMeta(_ d: inout [String: Any], _ meta: ModPackageInfo) {
        if !meta.version.isEmpty { d["version"] = meta.version }
        if !meta.author.isEmpty { d["author"] = meta.author }
        if !meta.description.isEmpty { d["description"] = meta.description }
        if let tp = meta.thumbnailPath, !tp.isEmpty { d["thumbnailPath"] = tp }
        d["files"] = meta.relFiles
    }

    public static func mpSuspensionURL(dataDir: URL) throws -> URL {
        let dd = dataDir.standardizedFileURL
        if StagedAddonInstaller.isSymlinkOrUnreadable(dd) {
            throw ManifestError("Refusing symlinked data directory.")
        }
        return dd.appendingPathComponent("mp-mod-suspension.json")
    }

    static func modListControlIds(_ manifest: ResolvedManifest) -> [String] {
        var ids: [String] = []
        var seen: Set<String> = []
        for tab in manifest.tabs {
            for sec in tab.sections {
                for ctrl in sec.controls where ctrl.type == "ordered_list" && !seen.contains(ctrl.id) {
                    let bindKey = (ctrl.bind?["key"] as? String) ?? (ctrl.bind?["settingKey"] as? String) ?? ""
                    if tab.id == "mods" || ctrl.id.hasPrefix("mods") || bindKey.hasPrefix("mods.") || ctrl.detailsPane || ctrl.showConflicts || ctrl.allowZipDrop {
                        seen.insert(ctrl.id)
                        ids.append(ctrl.id)
                    }
                }
            }
        }
        return ids
    }

    static func entryKey(_ entry: Any, index: Int) -> String {
        if let d = entry as? [String: Any], let eid = d["id"] as? String, !eid.isEmpty { return eid }
        return "__index__:\(index)"
    }

    public static func suspendModsForMp(session: RuntimeSession) throws -> ModSuspensionResult {
        guard JsonValues.asBool(modsCap(session.manifest)["suspendInMultiplayer"]) == true else {
            return ModSuspensionResult()
        }
        let fm = FileManager.default
        let stateURL = try mpSuspensionURL(dataDir: session.dataDir)
        if StagedAddonInstaller.isSymlinkOrUnreadable(stateURL) {
            throw ManifestError("Refusing symlinked mp-mod-suspension.json.")
        }
        if fm.fileExists(atPath: stateURL.path) { return ModSuspensionResult() }

        var savedControls: [String: [String]] = [:]
        var originals: [String: [Any]] = [:]
        var suspendedIds: [String] = []
        for cid in modListControlIds(session.manifest) {
            guard let items = session.getValue(cid) as? [Any] else { continue }
            var enabledKeys: [String] = []
            for (idx, entry) in items.enumerated() {
                if let d = entry as? [String: Any], (JsonValues.asBool(d["enabled"]) ?? true) {
                    let ek = entryKey(entry, index: idx)
                    enabledKeys.append(ek)
                    suspendedIds.append(ek)
                }
            }
            if !enabledKeys.isEmpty {
                savedControls[cid] = enabledKeys
                originals[cid] = items
            }
        }
        if savedControls.isEmpty { return ModSuspensionResult() }
        let isoFmt = ISO8601DateFormatter()
        isoFmt.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        let payload: [String: Any] = [
            "version": 1,
            "createdAtUtc": isoFmt.string(from: Date()),
            "controls": savedControls,
        ]
        try StagedAddonInstaller.atomicWriteJson(to: stateURL, obj: payload)
        var attempted: [String] = []
        do {
            for (cid, items) in originals {
                var updated: [Any] = []
                for entry in items {
                    if var d = entry as? [String: Any], (JsonValues.asBool(d["enabled"]) ?? true) {
                        d["enabled"] = false
                        updated.append(d)
                    } else {
                        updated.append(entry)
                    }
                }
                attempted.append(cid)
                try session.setValue(cid, value: updated, save: true)
            }
        } catch {
            var rollbackOk = true
            for cid in attempted {
                if let orig = originals[cid] {
                    do {
                        try session.setValue(cid, value: orig, save: true)
                    } catch {
                        rollbackOk = false
                    }
                }
            }
            if rollbackOk {
                try? fm.removeItem(at: stateURL)
            }
            throw error
        }
        return ModSuspensionResult(suspendedCount: suspendedIds.count, restoredCount: 0, controlIds: savedControls.keys.sorted(), modIds: suspendedIds)
    }

    public static func restoreSuspendedMods(session: RuntimeSession, isGameRunning: Bool = false) throws -> ModSuspensionResult {
        if isGameRunning { return ModSuspensionResult() }
        let fm = FileManager.default
        let stateURL = try mpSuspensionURL(dataDir: session.dataDir)
        if !fm.fileExists(atPath: stateURL.path) {
            if StagedAddonInstaller.isSymlinkOrUnreadable(stateURL) {
                throw ManifestError("Refusing symlinked mp-mod-suspension.json.")
            }
            return ModSuspensionResult()
        }
        if StagedAddonInstaller.isSymlinkOrUnreadable(stateURL) {
            throw ManifestError("Refusing symlinked mp-mod-suspension.json.")
        }
        let data = try Data(contentsOf: stateURL)
        guard let doc = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              JsonValues.asInt(doc["version"]) == 1,
              let ctrls = doc["controls"] as? [String: Any] else {
            throw ManifestError("Invalid mp-mod-suspension.json format.")
        }
        var pendingUpdates: [(String, [Any])] = []
        var restoredIds: [String] = []
        var touched: [String] = []
        for (cid, rawKeysAny) in ctrls {
            guard let rawKeys = rawKeysAny as? [String] else {
                throw ManifestError("Invalid control entry in mp-mod-suspension.json.")
            }
            let want = Set(rawKeys)
            if want.isEmpty { continue }
            guard let cur = session.getValue(cid) as? [Any] else {
                throw ManifestError("Cannot restore suspended mods: control '\(cid)' is missing or invalid.")
            }
            var updated: [Any] = []
            var foundKeys: Set<String> = []
            for (idx, entry) in cur.enumerated() {
                let ek = entryKey(entry, index: idx)
                if var d = entry as? [String: Any], want.contains(ek) {
                    d["enabled"] = true
                    updated.append(d)
                    restoredIds.append(ek)
                    foundKeys.insert(ek)
                } else {
                    updated.append(entry)
                }
            }
            if foundKeys.count != want.count {
                throw ManifestError("Cannot restore suspended mods: missing recorded mod entries in '\(cid)'.")
            }
            pendingUpdates.append((cid, updated))
        }
        for (cid, updated) in pendingUpdates {
            try session.setValue(cid, value: updated, save: true)
            touched.append(cid)
        }
        if fm.fileExists(atPath: stateURL.path) {
            try fm.removeItem(at: stateURL)
        }
        return ModSuspensionResult(suspendedCount: 0, restoredCount: restoredIds.count, controlIds: touched.sorted(), modIds: restoredIds)
    }

    public static func isMultiplayerLaunchMode(_ launchMode: String?) -> Bool {
        return launchMode == "multiplayer_host" || launchMode == "multiplayer_join"
    }

    public static func isSafeModThumbnail(path: String?, gameDir: URL, manifest: ResolvedManifest) -> Bool {
        guard let raw = path, !raw.isEmpty else { return false }
        let p = URL(fileURLWithPath: raw)
        if !imageExts.contains(p.pathExtension.lowercased()) { return false }
        do {
            let root = try modsRoot(gameDir: gameDir, manifest: manifest)
            var isDir: ObjCBool = false
            guard FileManager.default.fileExists(atPath: root.path, isDirectory: &isDir), isDir.boolValue else { return false }
            let safe = try StagedAddonInstaller.ensureNoSymlinkChain(root: root, candidate: p)
            var fIsDir: ObjCBool = false
            return FileManager.default.fileExists(atPath: safe.path, isDirectory: &fIsDir) && !fIsDir.boolValue
        } catch {
            return false
        }
    }
}
