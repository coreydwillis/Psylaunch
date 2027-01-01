import CryptoKit
import Foundation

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
    public var applicationsDirs: [URL]
    public var extraRoots: [URL]

    public init(
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        platform: String = "macos",
        steamRoots: [URL] = [],
        gogRegistryPaths: [URL] = [],
        applicationsDirs: [URL] = [],
        extraRoots: [URL] = []
    ) {
        self.homeDir = homeDir
        self.platform = platform
        self.steamRoots = steamRoots
        self.gogRegistryPaths = gogRegistryPaths
        self.applicationsDirs = applicationsDirs
        self.extraRoots = extraRoots
    }
}

public enum GameInstaller {
    private static let portalDocRegex = try! NSRegularExpression(pattern: "^/run/user/\\d+/doc(?:/|$)")
    private static let vdfPathRegex = try! NSRegularExpression(pattern: "\"path\"\\s+\"([^\"]+)\"", options: [.caseInsensitive])
    private static let acfDirRegex = try! NSRegularExpression(pattern: "\"installdir\"\\s+\"([^\"]+)\"", options: [.caseInsensitive])
    private static let binPartRegex = try! NSRegularExpression(pattern: "-(\\d+)\\.bin$", options: [.caseInsensitive])
    private static let drivePrefixRegex = try! NSRegularExpression(pattern: "^[A-Za-z]:")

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

    public static func hasFileMarkers(at directory: URL, manifest: ResolvedManifest) -> (ok: Bool, missing: [String]) {
        let inst = manifest.capabilities["installer"] as? [String: Any]
        let markers = ((inst?["fileMarkers"] as? [String]) ?? []).filter { !$0.isEmpty }
        var isDir: ObjCBool = false
        guard FileManager.default.fileExists(atPath: directory.path, isDirectory: &isDir), isDir.boolValue else {
            return (false, markers)
        }
        let root = directory.standardizedFileURL.resolvingSymlinksInPath()
        let prefix = root.path.hasSuffix("/") ? root.path : root.path + "/"
        let missing = markers.filter { marker in
            if isUnsafeRelative(marker) { return true }
            let rel = marker.replacingOccurrences(of: "\\", with: "/")
            let cand = root.appendingPathComponent(rel).standardizedFileURL.resolvingSymlinksInPath()
            if !cand.path.hasPrefix(prefix) && cand.path != root.path { return true }
            return !FileManager.default.fileExists(atPath: cand.path)
        }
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

    private static func expandLocator(_ raw: String, home: URL) -> String {
        var text = raw
        if text == "~" || text.hasPrefix("~/") {
            text = home.path + String(text.dropFirst(1))
        }
        text = text.replacingOccurrences(of: "$GAMES", with: home.appendingPathComponent("Games").path)
        text = text.replacingOccurrences(of: "$LOCALAPPDATA", with: home.appendingPathComponent("AppData/Local").path)
        text = text.replacingOccurrences(of: "$APPDATA", with: home.appendingPathComponent("AppData/Roaming").path)
        text = text.replacingOccurrences(of: "$PROGRAMFILES_X86", with: home.appendingPathComponent("Program Files (x86)").path)
        text = text.replacingOccurrences(of: "$PROGRAMFILES", with: home.appendingPathComponent("Program Files").path)
        text = text.replacingOccurrences(of: "$DRIVE_C", with: "C:/")
        return text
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
                for rp in (rule["paths"] as? [String]) ?? [] {
                    if rp.replacingOccurrences(of: "\\", with: "/").split(separator: "/").contains("..") {
                        continue
                    }
                    rawCandidates.append((URL(fileURLWithPath: expandLocator(rp, home: home), isDirectory: true), src))
                }
            }
        }

        for g in roots.gogRegistryPaths { rawCandidates.append((g, "gog")) }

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

        let steamBases = roots.steamRoots.isEmpty
            ? [home.appendingPathComponent("Library/Application Support/Steam"), home.appendingPathComponent(".local/share/Steam")]
            : roots.steamRoots
        var allSteamLibs: [URL] = []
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
            if seen.insert(norm.path).inserted {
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
        let missingTitle = ui["ui.home.status.missing_game"] ?? "No game folder selected"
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
                return EditionVerification(ready: true, status: st, editionId: edId, title: ui["ui.home.status.ready"] ?? "Ready to launch", subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
            }
            if st == "compatible" {
                return EditionVerification(ready: true, status: st, editionId: edId, title: ui["ui.home.status.compatible"] ?? "Compatible game copy", subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
            }
            if st == "unsupported" {
                return EditionVerification(ready: false, status: st, editionId: edId, title: ui["ui.home.status.unsupported"] ?? "Unsupported or encrypted game copy", subtitle: label.isEmpty ? summary : label, missingFiles: [])
            }
            return EditionVerification(ready: true, status: "unknown", editionId: nil, title: ui["ui.home.status.unknown_edition"] ?? "Unverified game copy", subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }

        let inst = manifest.capabilities["installer"] as? [String: Any]
        let editions = (inst?["editions"] as? [[String: Any]]) ?? []
        let hashed = editions.filter { ($0["sha256"] as? [String: String]).map { !$0.isEmpty } ?? false }
        let fallback = editions.filter { ($0["sha256"] as? [String: String]).map { $0.isEmpty } ?? true }

        let rootResolved = gameDir.standardizedFileURL.resolvingSymlinksInPath()
        let rootPrefix = rootResolved.path.hasSuffix("/") ? rootResolved.path : rootResolved.path + "/"
        var cache: [String: String?] = [:]
        func digestFor(_ rel: String) -> String? {
            if let existing = cache[rel] { return existing }
            if isUnsafeRelative(rel) {
                cache[rel] = nil
                return nil
            }
            let normRel = rel.replacingOccurrences(of: "\\", with: "/")
            let cand = rootResolved.appendingPathComponent(normRel).standardizedFileURL.resolvingSymlinksInPath()
            guard cand.path.hasPrefix(rootPrefix) else {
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
            return EditionVerification(ready: true, status: "unknown", editionId: nil, title: ui["ui.home.status.unknown_edition"] ?? "Unverified game copy", subtitle: "<GAME_DIR>", missingFiles: [])
        }
        return EditionVerification(ready: true, status: "supported", editionId: nil, title: ui["ui.home.status.ready"] ?? "Ready to launch", subtitle: "<GAME_DIR>", missingFiles: [])
    }

    private static func makeEditionResult(_ ed: [String: Any], manifest: ResolvedManifest) -> EditionVerification {
        let ui = manifest.uiStrings
        let edId = (ed["id"] as? String) ?? ""
        let label = manifest.editions[edId] ?? edId
        let st = (ed["status"] as? String) ?? "supported"
        if st == "supported" {
            return EditionVerification(ready: true, status: "supported", editionId: edId, title: ui["ui.home.status.ready"] ?? "Ready to launch", subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }
        if st == "compatible" {
            return EditionVerification(ready: true, status: "compatible", editionId: edId, title: ui["ui.home.status.compatible"] ?? "Compatible game copy", subtitle: label.isEmpty ? "<GAME_DIR>" : label, missingFiles: [])
        }
        return EditionVerification(ready: false, status: "unsupported", editionId: edId, title: ui["ui.home.status.unsupported"] ?? "Unsupported or encrypted game copy", subtitle: label, missingFiles: [])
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
        } else if let entries = try? fm.contentsOfDirectory(at: url, includingPropertiesForKeys: nil).sorted(by: { $0.lastPathComponent < $1.lastPathComponent }) {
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

    public static func extractGogInstaller(
        at installerPath: URL,
        manifest: ResolvedManifest,
        destDir: URL? = nil,
        whichFn: (String) -> String? = { name in
            let pathEnv = ProcessInfo.processInfo.environment["PATH"] ?? "/usr/local/bin:/opt/homebrew/bin:/usr/bin:/bin"
            for dir in pathEnv.split(separator: ":") {
                let cand = URL(fileURLWithPath: String(dir)).appendingPathComponent(name)
                if FileManager.default.isExecutableFile(atPath: cand.path) { return cand.path }
            }
            return nil
        },
        runCmd: ([String]) -> (Int32, String, String) = { args in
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
    ) throws -> URL {
        let info = inspectGogInstaller(at: installerPath, manifest: manifest)
        guard let exe = info.installerExe else {
            throw ManifestError("Selected file or folder does not contain a matching GOG installer (.exe).")
        }
        guard info.complete else {
            throw ManifestError("Missing GOG installer parts: \(info.missingParts.joined(separator: ", "))")
        }
        let fm = FileManager.default
        let targetDir = destDir ?? defaultGogInstallDir(manifest: manifest)
        try fm.createDirectory(at: targetDir.deletingLastPathComponent(), withIntermediateDirectories: true)
        let staging = targetDir.deletingLastPathComponent().appendingPathComponent(".\(targetDir.lastPathComponent).extracting-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: staging, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: staging) }

        if let inno = whichFn("innoextract") {
            let (lrc, lout, lerr) = runCmd([inno, "--list", exe.path])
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
            let (erc, _, eerr) = runCmd([inno, "--extract", "--output-dir", staging.path, exe.path])
            guard erc == 0 else { throw ManifestError("innoextract --extract failed (\(erc)): \(eerr)") }
        } else if let unar = whichFn("unar") {
            guard let lsar = whichFn("lsar") else {
                throw ManifestError("lsar is required to validate archive entries before running unar")
            }
            let (lrc, lout, lerr) = runCmd([lsar, "-j", exe.path])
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
            let (erc, _, eerr) = runCmd([unar, "-force-overwrite", "-no-directory", "-output-directory", staging.path, exe.path])
            guard erc == 0 else { throw ManifestError("unar failed (\(erc)): \(eerr)") }
        } else {
            throw ManifestError(manifest.uiStrings["ui.installer.missing_extractor"] ?? "Install innoextract and unar to unpack GOG offline installers")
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
        return targetDir
    }
}
