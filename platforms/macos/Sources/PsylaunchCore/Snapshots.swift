import CryptoKit
import Foundation

public struct SnapshotEntry: Equatable {
    public let targetId: String
    public let base: String
    public let targetPath: String
    public let relPath: String
    public let size: Int64
    public let sha256: String
    public let isFile: Bool
}

public struct SnapshotInfo: Equatable {
    public let id: String
    public let createdAtUtc: String
    public let productId: String
    public let productVersion: String
    public let label: String
    public let fileCount: Int
    public let totalBytes: Int64
    public let entries: [SnapshotEntry]
}

public enum SnapshotManager {
    private static let idRegex = try! NSRegularExpression(pattern: "^[A-Za-z0-9_-]{1,64}$")
    private static let driveRegex = try! NSRegularExpression(pattern: "^[A-Za-z]:")

    private static func isUnsafeRel(_ rel: String) -> Bool {
        if rel.isEmpty || rel.contains("\0") { return true }
        let norm = rel.replacingOccurrences(of: "\\", with: "/")
        if norm.hasPrefix("/") { return true }
        let range = NSRange(location: 0, length: norm.utf16.count)
        if driveRegex.firstMatch(in: norm, range: range) != nil { return true }
        return norm.split(separator: "/").contains("..")
    }

    private static func validateSnapshotId(_ raw: String) throws -> String {
        let sid = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let range = NSRange(location: 0, length: sid.utf16.count)
        guard !sid.contains(".."), idRegex.firstMatch(in: sid, range: range) != nil else {
            throw ManifestError("Invalid snapshot id: \(raw)")
        }
        return sid
    }

    private static func sha256File(at url: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while true {
            let data = handle.readData(ofLength: 1 << 20)
            if data.isEmpty { break }
            hasher.update(data: data)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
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

    private static func hasSymlinkAncestor(root: URL, candidate: URL) -> Bool {
        let rootLexPath = root.standardizedFileURL.path
        let rootPath = root.standardizedFileURL.resolvingSymlinksInPath().path
        var cur = candidate.standardizedFileURL
        while true {
            if isSymlink(cur) {
                return true
            }
            if cur.path == rootLexPath || cur.resolvingSymlinksInPath().path == rootPath { break }
            let parent = cur.deletingLastPathComponent()
            if parent.path == cur.path { break }
            cur = parent
        }
        return false
    }

    public static func snapshotsRoot(dataDir: URL) -> URL {
        dataDir.standardizedFileURL.resolvingSymlinksInPath().appendingPathComponent("snapshots", isDirectory: true)
    }

    private static func parseDoc(_ doc: [String: Any], strict: Bool = false) -> SnapshotInfo? {
        guard let sid = doc["id"] as? String else { return nil }
        let range = NSRange(location: 0, length: sid.utf16.count)
        guard idRegex.firstMatch(in: sid, range: range) != nil else { return nil }
        var entries: [SnapshotEntry] = []
        if let rawAny = doc["entries"] {
            guard let rawEntries = rawAny as? [Any] else { return nil }
            for item in rawEntries {
                guard let r = item as? [String: Any],
                      let tid = r["targetId"] as? String, !tid.isEmpty,
                      let base = r["base"] as? String, !base.isEmpty,
                      let tpath = r["targetPath"] as? String, !tpath.isEmpty,
                      let rel = r["relPath"] as? String, !rel.isEmpty,
                      let sha = r["sha256"] as? String, !sha.isEmpty,
                      idRegex.firstMatch(in: tid, range: NSRange(location: 0, length: tid.utf16.count)) != nil else {
                    if strict { return nil }
                    continue
                }
                entries.append(SnapshotEntry(
                    targetId: tid,
                    base: base,
                    targetPath: tpath,
                    relPath: rel,
                    size: Int64(JsonValues.asInt(r["size"]) ?? 0),
                    sha256: sha.lowercased(),
                    isFile: JsonValues.asBool(r["isFile"]) == true
                ))
            }
        } else if strict {
            return nil
        }
        let fileCount = JsonValues.asInt(doc["fileCount"]) ?? entries.count
        if strict && fileCount != entries.count {
            return nil
        }
        return SnapshotInfo(
            id: sid,
            createdAtUtc: (doc["createdAtUtc"] as? String) ?? "",
            productId: (doc["productId"] as? String) ?? "",
            productVersion: (doc["productVersion"] as? String) ?? "",
            label: (doc["label"] as? String) ?? "",
            fileCount: fileCount,
            totalBytes: Int64(JsonValues.asInt(doc["totalBytes"]) ?? 0),
            entries: entries
        )
    }

    public static func listSnapshots(dataDir: URL) -> [SnapshotInfo] {
        let fm = FileManager.default
        let root = snapshotsRoot(dataDir: dataDir)
        if isSymlink(root) { return [] }
        guard let children = try? fm.contentsOfDirectory(at: root, includingPropertiesForKeys: [.isDirectoryKey, .isSymbolicLinkKey]) else {
            return []
        }
        var found: [SnapshotInfo] = []
        for child in children {
            if child.lastPathComponent.hasPrefix(".") { continue }
            let vals = try? child.resourceValues(forKeys: [.isDirectoryKey, .isSymbolicLinkKey])
            if vals?.isDirectory != true || isSymlink(child) { continue }
            let meta = child.appendingPathComponent("snapshot.json")
            if isSymlink(meta) { continue }
            guard let data = try? Data(contentsOf: meta),
                  let doc = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let info = parseDoc(doc),
                  info.id == child.lastPathComponent else { continue }
            found.append(info)
        }
        return found.sorted { ($0.createdAtUtc, $0.id) > ($1.createdAtUtc, $1.id) }
    }

    public static func createSnapshot(
        manifest: ResolvedManifest,
        dataDir: URL,
        resolveBase: (String) throws -> URL,
        label: String = ""
    ) throws -> SnapshotInfo {
        let fm = FileManager.default
        let cap = (manifest.capabilities["snapshots"] as? [String: Any]) ?? [:]
        guard JsonValues.asBool(cap["enabled"]) == true else {
            throw ManifestError("Snapshots capability is not enabled.")
        }
        let maxSnaps = max(1, JsonValues.asInt(cap["maxSnapshots"]) ?? 10)
        let includeSettings = JsonValues.asBool(cap["includeLauncherSettings"]) ?? true

        let root = snapshotsRoot(dataDir: dataDir)
        if isSymlink(root) {
            throw ManifestError("Refusing to write to symlinked snapshots directory")
        }
        try fm.createDirectory(at: root, withIntermediateDirectories: true)

        let now = Date()
        let compactFmt = DateFormatter()
        compactFmt.locale = Locale(identifier: "en_US_POSIX")
        compactFmt.timeZone = TimeZone(secondsFromGMT: 0)
        compactFmt.dateFormat = "yyyyMMdd'T'HHmmssSSS'Z'"
        let isoFmt = ISO8601DateFormatter()
        isoFmt.formatOptions = [.withInternetDateTime, .withFractionalSeconds]

        let snapId = "\(compactFmt.string(from: now))-\(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(8).lowercased())"
        let staging = root.appendingPathComponent(".staging-\(UUID().uuidString.prefix(8))", isDirectory: true)
        let filesDir = staging.appendingPathComponent("files", isDirectory: true)
        try fm.createDirectory(at: filesDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: staging) }

        var entries: [SnapshotEntry] = []

        func captureFile(targetId: String, base: String, targetPath: String, baseRoot: URL, srcFile: URL, relPosix: String, isFile: Bool) throws {
            let tidRange = NSRange(location: 0, length: targetId.utf16.count)
            guard idRegex.firstMatch(in: targetId, range: tidRange) != nil else {
                throw ManifestError("Unsafe snapshot target id: \(targetId)")
            }
            if hasSymlinkAncestor(root: baseRoot, candidate: srcFile) {
                throw ManifestError("Refusing to snapshot symlinked path: \(srcFile.lastPathComponent)")
            }
            if isUnsafeRel(relPosix) {
                throw ManifestError("Unsafe snapshot relative path: \(relPosix)")
            }
            let dest = filesDir.appendingPathComponent(targetId).appendingPathComponent(relPosix)
            try fm.createDirectory(at: dest.deletingLastPathComponent(), withIntermediateDirectories: true)
            try fm.copyItem(at: srcFile, to: dest)
            let attrs = try fm.attributesOfItem(atPath: dest.path)
            let sz = (attrs[.size] as? NSNumber)?.int64Value ?? 0
            let digest = try sha256File(at: dest)
            entries.append(SnapshotEntry(targetId: targetId, base: base, targetPath: targetPath, relPath: relPosix, size: sz, sha256: digest, isFile: isFile))
        }

        if includeSettings {
            let dd = try resolveBase("data_dir")
            let storeRel = (manifest.settingsSchema["storeFile"] as? String) ?? "settings.json"
            for relName in [storeRel, "registry-store.json"] where !isUnsafeRel(relName) {
                let src = try ManifestLoader.resolveSafePath(baseDir: dd, relPath: relName, fieldName: "snapshots.launcherSettings")
                var isDir: ObjCBool = false
                if fm.fileExists(atPath: src.path, isDirectory: &isDir), !isDir.boolValue {
                    try captureFile(targetId: "_launcher", base: "data_dir", targetPath: relName, baseRoot: dd, srcFile: src, relPosix: relName.replacingOccurrences(of: "\\", with: "/"), isFile: true)
                }
            }
        }

        if let targets = cap["targets"] as? [[String: Any]] {
            for tgt in targets {
                let tid = ((tgt["id"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let base = ((tgt["base"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let tpath = ((tgt["path"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let optional = JsonValues.asBool(tgt["optional"]) ?? true
                if tid.isEmpty || base.isEmpty || tpath.isEmpty || isUnsafeRel(tpath) { continue }
                if idRegex.firstMatch(in: tid, range: NSRange(location: 0, length: tid.utf16.count)) == nil {
                    throw ManifestError("Unsafe snapshot target id: \(tid)")
                }
                let baseRoot = try resolveBase(base)
                let resolved = try ManifestLoader.resolveSafePath(baseDir: baseRoot, relPath: tpath, fieldName: "snapshots.targets.\(tid)")
                var isDir: ObjCBool = false
                if !fm.fileExists(atPath: resolved.path, isDirectory: &isDir) {
                    if optional { continue }
                    throw ManifestError("Required snapshot target missing: \(tid) (\(tpath))")
                }
                if hasSymlinkAncestor(root: baseRoot, candidate: resolved) {
                    throw ManifestError("Refusing to snapshot symlinked target: \(tid)")
                }
                let normTpath = tpath.replacingOccurrences(of: "\\", with: "/")
                if !isDir.boolValue {
                    try captureFile(targetId: tid, base: base, targetPath: normTpath, baseRoot: baseRoot, srcFile: resolved, relPosix: resolved.lastPathComponent, isFile: true)
                } else {
                    let prefix = resolved.path.hasSuffix("/") ? resolved.path : resolved.path + "/"
                    if let en = fm.enumerator(at: resolved, includingPropertiesForKeys: [.isSymbolicLinkKey, .isDirectoryKey]) {
                        var fileURLs: [URL] = []
                        for case let item as URL in en {
                            let vals = try? item.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
                            if vals?.isSymbolicLink == true {
                                throw ManifestError("Refusing to snapshot symlinked entry: \(item.lastPathComponent)")
                            }
                            if vals?.isDirectory != true {
                                fileURLs.append(item)
                            }
                        }
                        for f in fileURLs.sorted(by: { $0.path < $1.path }) {
                            let fp = f.standardizedFileURL.resolvingSymlinksInPath().path
                            let rel = fp.hasPrefix(prefix) ? String(fp.dropFirst(prefix.count)) : f.lastPathComponent
                            try captureFile(targetId: tid, base: base, targetPath: normTpath, baseRoot: baseRoot, srcFile: f, relPosix: rel, isFile: false)
                        }
                    }
                }
            }
        }

        let totalBytes = entries.reduce(Int64(0)) { $0 + $1.size }
        let doc: [String: Any] = [
            "schemaVersion": 1,
            "id": snapId,
            "createdAtUtc": isoFmt.string(from: now),
            "productId": (manifest.product["id"] as? String) ?? "",
            "productVersion": manifest.productVersion,
            "label": String(label.prefix(120)),
            "fileCount": entries.count,
            "totalBytes": totalBytes,
            "entries": entries.map { entry -> [String: Any] in
                [
                    "targetId": entry.targetId,
                    "base": entry.base,
                    "targetPath": entry.targetPath,
                    "relPath": entry.relPath,
                    "size": entry.size,
                    "sha256": entry.sha256,
                    "isFile": entry.isFile,
                ]
            },
        ]
        let encoded = try JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted, .sortedKeys])
        try encoded.write(to: staging.appendingPathComponent("snapshot.json"), options: .atomic)
        let finalDir = root.appendingPathComponent(snapId, isDirectory: true)
        try fm.moveItem(at: staging, to: finalDir)

        let existing = listSnapshots(dataDir: dataDir)
        if existing.count > maxSnaps {
            for old in existing.dropFirst(maxSnaps) {
                try? fm.removeItem(at: root.appendingPathComponent(old.id, isDirectory: true))
            }
        }
        guard let info = parseDoc(doc) else { throw ManifestError("Failed to parse created snapshot metadata") }
        return info
    }

    @discardableResult
    public static func restoreSnapshot(
        dataDir: URL,
        snapshotId: String,
        resolveBase: (String) throws -> URL
    ) throws -> SnapshotInfo {
        let fm = FileManager.default
        let sid = try validateSnapshotId(snapshotId)
        let root = snapshotsRoot(dataDir: dataDir)
        if isSymlink(root) {
            throw ManifestError("Refusing to restore from symlinked snapshots directory")
        }
        let snapDir = root.appendingPathComponent(sid, isDirectory: true)
        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: snapDir.path, isDirectory: &isDir), isDir.boolValue else {
            throw ManifestError("Snapshot not found: \(sid)")
        }
        if isSymlink(snapDir) {
            throw ManifestError("Refusing to restore from symlinked snapshot directory")
        }
        let meta = snapDir.appendingPathComponent("snapshot.json")
        var isMetaDir: ObjCBool = false
        guard !isSymlink(meta), fm.fileExists(atPath: meta.path, isDirectory: &isMetaDir), !isMetaDir.boolValue else {
            throw ManifestError("Snapshot metadata missing: \(sid)")
        }
        let data = try Data(contentsOf: meta)
        guard let raw = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let info = parseDoc(raw, strict: true) else {
            throw ManifestError("Invalid snapshot metadata: \(sid)")
        }

        let rawFilesRoot = snapDir.appendingPathComponent("files", isDirectory: true)
        if isSymlink(rawFilesRoot) {
            throw ManifestError("Refusing to restore from symlinked snapshot files directory: \(sid)")
        }
        var isFilesDir: ObjCBool = false
        if !info.entries.isEmpty && !(fm.fileExists(atPath: rawFilesRoot.path, isDirectory: &isFilesDir) && isFilesDir.boolValue) {
            throw ManifestError("Snapshot files directory missing: \(sid)")
        }
        let filesRoot = rawFilesRoot.standardizedFileURL.resolvingSymlinksInPath()
        let filesPrefix = filesRoot.path.hasSuffix("/") ? filesRoot.path : filesRoot.path + "/"
        var planned: [(src: URL, dest: URL)] = []

        for entry in info.entries {
            if isUnsafeRel(entry.targetId) || isUnsafeRel(entry.targetPath) || isUnsafeRel(entry.relPath) {
                throw ManifestError("Unsafe path in snapshot \(sid)")
            }
            let normRel = entry.relPath.replacingOccurrences(of: "\\", with: "/")
            let rawSrc = rawFilesRoot.appendingPathComponent(entry.targetId).appendingPathComponent(normRel)
            if isSymlink(rawSrc) || hasSymlinkAncestor(root: rawFilesRoot, candidate: rawSrc) {
                throw ManifestError("Missing or unsafe snapshot file: \(entry.targetId)/\(entry.relPath)")
            }
            let src = rawSrc.standardizedFileURL.resolvingSymlinksInPath()
            var isSrcDir: ObjCBool = false
            guard src.path.hasPrefix(filesPrefix), fm.fileExists(atPath: src.path, isDirectory: &isSrcDir), !isSrcDir.boolValue else {
                throw ManifestError("Missing or unsafe snapshot file: \(entry.targetId)/\(entry.relPath)")
            }
            if try sha256File(at: src) != entry.sha256 {
                throw ManifestError("Snapshot checksum mismatch: \(entry.targetId)/\(entry.relPath)")
            }
            let baseRoot = try resolveBase(entry.base)
            let dest: URL
            if entry.targetId == "_launcher" {
                dest = try ManifestLoader.resolveSafePath(baseDir: baseRoot, relPath: entry.relPath, fieldName: "snapshot.restore")
            } else if entry.isFile {
                dest = try ManifestLoader.resolveSafePath(baseDir: baseRoot, relPath: entry.targetPath, fieldName: "snapshot.restore")
            } else {
                let targetRoot = try ManifestLoader.resolveSafePath(baseDir: baseRoot, relPath: entry.targetPath, fieldName: "snapshot.restore")
                dest = try ManifestLoader.resolveSafePath(baseDir: targetRoot, relPath: entry.relPath, fieldName: "snapshot.restore")
            }
            if hasSymlinkAncestor(root: baseRoot, candidate: dest) {
                throw ManifestError("Refusing to restore over symlinked path: \(dest.path)")
            }
            planned.append((src: src, dest: dest))
        }

        let rollbackDir = root.appendingPathComponent(".rollback-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: rollbackDir, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: rollbackDir) }
        var backups: [(dest: URL, backup: URL?)] = []
        do {
            for (idx, pair) in planned.enumerated() {
                if fm.fileExists(atPath: pair.dest.path) {
                    let b = rollbackDir.appendingPathComponent("\(idx)")
                    try fm.copyItem(at: pair.dest, to: b)
                    backups.append((pair.dest, b))
                } else {
                    backups.append((pair.dest, nil))
                }
            }
            for pair in planned {
                try fm.createDirectory(at: pair.dest.deletingLastPathComponent(), withIntermediateDirectories: true)
                let tmp = pair.dest.deletingLastPathComponent().appendingPathComponent(".\(pair.dest.lastPathComponent).restore-\(UUID().uuidString.prefix(6)).tmp")
                defer { try? fm.removeItem(at: tmp) }
                try fm.copyItem(at: pair.src, to: tmp)
                if fm.fileExists(atPath: pair.dest.path) {
                    _ = try fm.replaceItemAt(pair.dest, withItemAt: tmp)
                } else {
                    try fm.moveItem(at: tmp, to: pair.dest)
                }
            }
        } catch {
            for b in backups.reversed() {
                if let backup = b.backup, fm.fileExists(atPath: backup.path) {
                    try? fm.createDirectory(at: b.dest.deletingLastPathComponent(), withIntermediateDirectories: true)
                    try? fm.removeItem(at: b.dest)
                    try? fm.copyItem(at: backup, to: b.dest)
                } else if b.backup == nil {
                    try? fm.removeItem(at: b.dest)
                }
            }
            throw error
        }
        return info
    }

    @discardableResult
    public static func deleteSnapshot(dataDir: URL, snapshotId: String) throws -> Bool {
        let fm = FileManager.default
        let sid = try validateSnapshotId(snapshotId)
        let root = snapshotsRoot(dataDir: dataDir)
        if isSymlink(root) {
            throw ManifestError("Refusing to delete from symlinked snapshots directory")
        }
        let target = root.appendingPathComponent(sid, isDirectory: true)
        var isDir: ObjCBool = false
        guard fm.fileExists(atPath: target.path, isDirectory: &isDir), isDir.boolValue else { return false }
        if isSymlink(target) {
            return false
        }
        try fm.removeItem(at: target)
        return true
    }
}
