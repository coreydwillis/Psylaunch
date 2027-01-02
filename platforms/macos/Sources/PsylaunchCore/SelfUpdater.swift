import CryptoKit
import Foundation

public struct ReleaseAsset: Equatable {
    public let name: String
    public let url: String
    public let sha256: String?
}

public struct ReleaseUpdate: Equatable {
    public let tag: String
    public let title: String
    public let notes: String
    public let htmlURL: String
    public let prerelease: Bool
    public let assets: [ReleaseAsset]

    public init(tag: String, title: String, notes: String, htmlURL: String, prerelease: Bool, assets: [ReleaseAsset]) {
        self.tag = tag
        self.title = title
        self.notes = notes
        self.htmlURL = htmlURL
        self.prerelease = prerelease
        self.assets = assets
    }
}

public struct InstallMode: Equatable {
    public let canSelfInstall: Bool
    public let mode: String
    public let reason: String
}

private final class TrustedRedirectDelegate: NSObject, URLSessionTaskDelegate {
    var blockedError: Error? = nil

    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest,
        completionHandler: @escaping (URLRequest?) -> Void
    ) {
        guard let nextURL = request.url?.absoluteString, SelfUpdater.isTrustedGitHubURL(nextURL) else {
            blockedError = ManifestError("Blocked untrusted redirect URL: \(request.url?.absoluteString ?? "")")
            completionHandler(nil)
            return
        }
        if !SelfUpdater.isGitHubAPIURL(nextURL) {
            var sanitized = request
            sanitized.setValue(nil, forHTTPHeaderField: "Authorization")
            completionHandler(sanitized)
            return
        }
        completionHandler(request)
    }
}

public enum SelfUpdater {
    public static let allowedUpdateHosts: Set<String> = [
        "github.com",
        "api.github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github-releases.githubusercontent.com",
    ]

    private static let semverRegex = try! NSRegularExpression(
        pattern: "^[vV]?(\\d+)\\.(\\d+)\\.(\\d+)(?:-(alpha|beta|rc)\\.(\\d+))?(?:\\+.*)?$"
    )
    private static let singleOsRegex = try! NSRegularExpression(
        pattern: "-(?:windows|win32|win64|macos|darwin|osx|linux|appimage|flatpak|ci|test|nightly|dev)(?:[._-]|$)",
        options: [.caseInsensitive]
    )
    private static let sha256LineRegex = try! NSRegularExpression(pattern: "^([0-9a-fA-F]{64})\\s+\\*?(\\S+)$")
    private static let hex64Regex = try! NSRegularExpression(pattern: "^[0-9a-f]{64}$")

    public static func isTrustedGitHubURL(_ urlString: String) -> Bool {
        guard !urlString.isEmpty,
              let comps = URLComponents(string: urlString),
              comps.scheme?.lowercased() == "https",
              comps.user == nil, comps.password == nil,
              let host = comps.host?.lowercased() else {
            return false
        }
        return allowedUpdateHosts.contains(host)
    }

    public static func parseSemver(_ tag: String) -> (Int, Int, Int, Int, Int) {
        let trimmed = tag.trimmingCharacters(in: .whitespacesAndNewlines)
        let range = NSRange(location: 0, length: trimmed.utf16.count)
        guard let m = semverRegex.firstMatch(in: trimmed, range: range),
              let r1 = Range(m.range(at: 1), in: trimmed),
              let r2 = Range(m.range(at: 2), in: trimmed),
              let r3 = Range(m.range(at: 3), in: trimmed),
              let maj = Int(trimmed[r1]),
              let min = Int(trimmed[r2]),
              let pat = Int(trimmed[r3]) else {
            return (0, 0, 0, 0, 0)
        }
        var kind = ""
        if let rk = Range(m.range(at: 4), in: trimmed) { kind = String(trimmed[rk]).lowercased() }
        var preNum = 0
        if let rn = Range(m.range(at: 5), in: trimmed) { preNum = Int(trimmed[rn]) ?? 0 }
        let ranks = ["": 3, "rc": 2, "beta": 1, "alpha": 0]
        return (maj, min, pat, ranks[kind] ?? 0, preNum)
    }

    public static func compareSemver(_ a: String, _ b: String) -> Int {
        let ta = parseSemver(a)
        let tb = parseSemver(b)
        if ta < tb { return -1 }
        if ta > tb { return 1 }
        return 0
    }

    public static func isSingleOsTestTag(_ tag: String) -> Bool {
        let trimmed = tag.trimmingCharacters(in: .whitespacesAndNewlines)
        let range = NSRange(location: 0, length: trimmed.utf16.count)
        return singleOsRegex.firstMatch(in: trimmed, range: range) != nil
    }

    public static func parseSha256Sums(_ content: String) -> [String: String] {
        var out: [String: String] = [:]
        for line in content.split(separator: "\n") {
            let trimmed = line.trimmingCharacters(in: .whitespacesAndNewlines)
            let range = NSRange(location: 0, length: trimmed.utf16.count)
            if let m = sha256LineRegex.firstMatch(in: trimmed, range: range),
               let rh = Range(m.range(at: 1), in: trimmed),
               let rf = Range(m.range(at: 2), in: trimmed) {
                let name = URL(fileURLWithPath: String(trimmed[rf])).lastPathComponent
                out[name] = String(trimmed[rh]).lowercased()
            }
        }
        return out
    }

    public static func selectLatestRelease(
        _ releases: [[String: Any]],
        currentTag: String,
        assetPrefix: String = "",
        includePrereleases: Bool = false,
        repository: String = "coreydwillis/Psylaunch"
    ) -> ReleaseUpdate? {
        var bestTuple = parseSemver(currentTag)
        var best: ReleaseUpdate? = nil
        let lowPrefix = assetPrefix.lowercased()

        for rel in releases {
            if JsonValues.asBool(rel["draft"]) == true { continue }
            let isPre = JsonValues.asBool(rel["prerelease"]) == true
            if isPre && !includePrereleases { continue }
            let tag = ((rel["tag_name"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if tag.isEmpty || isSingleOsTestTag(tag) { continue }
            let ver = parseSemver(tag)
            if ver == (0, 0, 0, 0, 0) || ver <= bestTuple { continue }

            let rawAssets = (rel["assets"] as? [[String: Any]]) ?? []
            let nonSumNames = rawAssets.compactMap { a -> String? in
                let n = (a["name"] as? String) ?? ""
                return n.uppercased() == "SHA256SUMS" ? nil : n.lowercased()
            }
            if !lowPrefix.isEmpty && !nonSumNames.isEmpty && !nonSumNames.contains(where: { $0.hasPrefix(lowPrefix) }) {
                continue
            }

            var assets: [ReleaseAsset] = []
            for a in rawAssets {
                guard let name = a["name"] as? String, !name.isEmpty,
                      let dl = a["browser_download_url"] as? String,
                      isTrustedGitHubURL(dl) else { continue }
                var sha: String? = nil
                if let digest = a["digest"] as? String, digest.lowercased().hasPrefix("sha256:") {
                    let cand = String(digest.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                    let r = NSRange(location: 0, length: cand.utf16.count)
                    if hex64Regex.firstMatch(in: cand, range: r) != nil { sha = cand }
                }
                assets.append(ReleaseAsset(name: name, url: dl, sha256: sha))
            }

            let html = (rel["html_url"] as? String) ?? ""
            let safeHtml = isTrustedGitHubURL(html) ? html : "https://github.com/\(repository)/releases"
            bestTuple = ver
            best = ReleaseUpdate(
                tag: tag,
                title: (rel["name"] as? String) ?? tag,
                notes: ((rel["body"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines),
                htmlURL: safeHtml,
                prerelease: isPre,
                assets: assets
            )
        }
        return best
    }

    private static func hostArch() -> String {
        #if arch(arm64)
        return "arm64"
        #else
        return "x64"
        #endif
    }

    public static func selectPlatformAsset(update: ReleaseUpdate, platform: String = "macos", assetPrefix: String = "", arch: String? = nil) -> ReleaseAsset? {
        let lowPrefix = assetPrefix.lowercased()
        let exts: [String]
        let otherPlatforms: [String]
        switch platform {
        case "macos":
            exts = [".dmg"]
            otherPlatforms = ["windows", "win32", "win64", "linux"]
        case "windows":
            exts = [".exe", ".zip"]
            otherPlatforms = ["macos", "darwin", "linux"]
        default:
            exts = [".tar.xz", ".tar.gz"]
            otherPlatforms = ["windows", "win32", "win64", "macos", "darwin"]
        }
        var targetArch = (arch ?? hostArch()).lowercased()
        if targetArch == "aarch64" || targetArch == "arm64e" { targetArch = "arm64" }
        else if targetArch == "x86_64" || targetArch == "amd64" { targetArch = "x64" }

        let wantTokens = targetArch == "arm64" ? ["arm64", "aarch64"] : ["x64", "x86_64", "amd64"]
        let otherTokens = targetArch == "arm64" ? ["x64", "x86_64", "amd64"] : ["arm64", "aarch64"]

        var neutral: ReleaseAsset? = nil
        for asset in update.assets {
            let low = asset.name.lowercased()
            if !lowPrefix.isEmpty && !low.hasPrefix(lowPrefix) { continue }
            if !exts.contains(where: { low.hasSuffix($0) }) { continue }
            if otherPlatforms.contains(where: { low.contains($0) }) { continue }
            if otherTokens.contains(where: { low.contains($0) }) { continue }
            if wantTokens.contains(where: { low.contains($0) }) { return asset }
            if neutral == nil { neutral = asset }
        }
        return neutral
    }

    public static func fetchTrustedData(
        url urlString: String,
        headers: [String: String] = ["User-Agent": "Psylaunch-Updater/1.0"],
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil
    ) throws -> Data {
        guard isTrustedGitHubURL(urlString) else {
            throw ManifestError("Blocked untrusted update URL: \(urlString)")
        }
        if let fetcher {
            let (data, finalURL) = try fetcher(urlString, headers)
            guard isTrustedGitHubURL(finalURL) else {
                throw ManifestError("Blocked untrusted redirect destination: \(finalURL)")
            }
            return data
        }
        guard let url = URL(string: urlString) else {
            throw ManifestError("Invalid update URL: \(urlString)")
        }
        var req = URLRequest(url: url, timeoutInterval: 20)
        for (k, v) in headers { req.setValue(v, forHTTPHeaderField: k) }

        let delegate = TrustedRedirectDelegate()
        let session = URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        let sem = DispatchSemaphore(value: 0)
        var outData: Data? = nil
        var outURL: String = ""
        var outError: Error? = nil

        session.dataTask(with: req) { data, resp, err in
            outData = data
            outURL = resp?.url?.absoluteString ?? ""
            outError = delegate.blockedError ?? err
            sem.signal()
        }.resume()
        sem.wait()

        if let outError { throw outError }
        guard isTrustedGitHubURL(outURL) else {
            throw ManifestError("Blocked untrusted final URL: \(outURL)")
        }
        return outData ?? Data()
    }

    public static func isGitHubAPIURL(_ urlString: String) -> Bool {
        guard let url = URL(string: urlString),
              let scheme = url.scheme?.lowercased(), scheme == "https",
              url.user == nil, url.password == nil,
              let host = url.host?.lowercased() else {
            return false
        }
        if let port = url.port, port != 443 {
            return false
        }
        return host == "api.github.com"
    }

    public static func resolveGitHubToken(
        env: [String: String]? = nil,
        ghTokenRunner: (() -> String?)? = nil
    ) -> String? {
        let source = env ?? ProcessInfo.processInfo.environment
        for key in ["PSYLAUNCH_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN"] {
            if let raw = source[key]?.trimmingCharacters(in: .whitespacesAndNewlines),
               !raw.isEmpty,
               !raw.contains("\n"),
               !raw.contains("\r") {
                return raw
            }
        }
        if let runner = ghTokenRunner {
            if let raw = runner()?.trimmingCharacters(in: .whitespacesAndNewlines),
               !raw.isEmpty,
               !raw.contains("\n"),
               !raw.contains("\r") {
                return raw
            }
            return nil
        }
        let proc = Process()
        proc.executableURL = URL(fileURLWithPath: "/usr/bin/env")
        proc.arguments = ["gh", "auth", "token"]
        let outPipe = Pipe()
        let errPipe = Pipe()
        proc.standardOutput = outPipe
        proc.standardError = errPipe
        do {
            try proc.run()
        } catch {
            return nil
        }
        let deadline = Date().addingTimeInterval(2.0)
        while proc.isRunning && Date() < deadline {
            Thread.sleep(forTimeInterval: 0.02)
        }
        if proc.isRunning {
            proc.terminate()
            return nil
        }
        guard proc.terminationStatus == 0 else { return nil }
        let data = outPipe.fileHandleForReading.readDataToEndOfFile()
        guard let raw = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty,
              !raw.contains("\n"),
              !raw.contains("\r") else {
            return nil
        }
        return raw
    }

    public static func checkForUpdates(
        repository: String,
        currentTag: String,
        assetPrefix: String = "",
        includePrereleases: Bool = false,
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil,
        env: [String: String]? = nil,
        ghTokenRunner: (() -> String?)? = nil
    ) throws -> ReleaseUpdate? {
        let url = "https://api.github.com/repos/\(repository)/releases?per_page=15"
        var headers = ["User-Agent": "Psylaunch-Updater/1.0", "Accept": "application/vnd.github+json"]
        if let token = resolveGitHubToken(env: env, ghTokenRunner: ghTokenRunner), isGitHubAPIURL(url) {
            headers["Authorization"] = "Bearer \(token)"
        }
        let data = try fetchTrustedData(url: url, headers: headers, fetcher: fetcher)
        guard let list = (try JSONSerialization.jsonObject(with: data)) as? [[String: Any]] else {
            return nil
        }
        return selectLatestRelease(list, currentTag: currentTag, assetPrefix: assetPrefix, includePrereleases: includePrereleases, repository: repository)
    }

    public static func verifyAndDownloadAsset(
        update: ReleaseUpdate,
        asset: ReleaseAsset,
        destURL: URL,
        expectedSha256: String? = nil,
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil
    ) throws -> String {
        var expected = (expectedSha256 ?? asset.sha256 ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if expected.isEmpty {
            guard let sumsAsset = update.assets.first(where: { $0.name.uppercased() == "SHA256SUMS" }) else {
                throw ManifestError("Missing SHA256SUMS checksum manifest for release asset")
            }
            let sumsData = try fetchTrustedData(url: sumsAsset.url, fetcher: fetcher)
            let sums = parseSha256Sums(String(decoding: sumsData, as: UTF8.self))
            expected = sums[asset.name] ?? ""
        }
        let range = NSRange(location: 0, length: expected.utf16.count)
        guard hex64Regex.firstMatch(in: expected, range: range) != nil else {
            throw ManifestError("Missing valid SHA-256 digest for \(asset.name)")
        }

        let fm = FileManager.default
        try fm.createDirectory(at: destURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        let partURL = destURL.deletingLastPathComponent().appendingPathComponent(destURL.lastPathComponent + ".part")
        do {
            let data = try fetchTrustedData(url: asset.url, fetcher: fetcher)
            let actual = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
            guard actual == expected else {
                throw ManifestError("SHA-256 mismatch for \(asset.name): expected \(expected), got \(actual)")
            }
            try data.write(to: partURL, options: .atomic)
            if fm.fileExists(atPath: destURL.path) { try fm.removeItem(at: destURL) }
            try fm.moveItem(at: partURL, to: destURL)
            return actual
        } catch {
            try? fm.removeItem(at: partURL)
            throw error
        }
    }

    public static func detectInstallMode(
        installURL: URL,
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser
    ) -> InstallMode {
        let path = installURL.path
        let downloads = homeDir.appendingPathComponent("Downloads").path
        if path.contains("/AppTranslocation/") || path.hasPrefix("/Volumes/") || path.hasPrefix(downloads + "/") {
            return InstallMode(canSelfInstall: false, mode: "open_release_page", reason: "Move the app to /Applications before installing updates.")
        }
        if !FileManager.default.isWritableFile(atPath: installURL.deletingLastPathComponent().path) {
            return InstallMode(canSelfInstall: false, mode: "open_release_page", reason: "Application directory is not writable.")
        }
        return InstallMode(canSelfInstall: true, mode: "app_swap", reason: "")
    }
}

public final class UpdateTransactionManager {
    public let dataDir: URL
    public let stateURL: URL

    public init(dataDir: URL) {
        self.dataDir = dataDir
        self.stateURL = dataDir.appendingPathComponent("updates/update-state.json")
    }

    private func load() -> [String: Any] {
        guard FileManager.default.fileExists(atPath: stateURL.path) else {
            return [:]
        }
        do {
            let data = try Data(contentsOf: stateURL)
            guard let dict = (try JSONSerialization.jsonObject(with: data)) as? [String: Any] else {
                return ["status": "rollback_failed", "lastError": "Update state file is not a JSON object."]
            }
            return dict
        } catch {
            return ["status": "rollback_failed", "lastError": "Failed to read update state: \(error.localizedDescription)"]
        }
    }

    private func save(_ state: [String: Any]) throws {
        try FileManager.default.createDirectory(at: stateURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        let data = try JSONSerialization.data(withJSONObject: state, options: [.prettyPrinted, .sortedKeys])
        try data.write(to: stateURL, options: .atomic)
    }

    public func recordPendingBootVerify(version: String, installPath: URL, backupPath: URL, maxBootAttempts: Int = 2) throws {
        try save([
            "status": "pending_boot_verify",
            "version": version,
            "installPath": installPath.path,
            "backupPath": backupPath.path,
            "bootAttempts": 0,
            "maxBootAttempts": maxBootAttempts,
        ])
    }

    @discardableResult
    public func onStartupCheck() -> String {
        var state = load()
        if (state["status"] as? String) == "rollback_failed" { return "rollback_failed" }
        guard (state["status"] as? String) == "pending_boot_verify" else { return "none" }
        let attempts = (JsonValues.asInt(state["bootAttempts"]) ?? 0) + 1
        let maxAttempts = JsonValues.asInt(state["maxBootAttempts"]) ?? 2
        state["bootAttempts"] = attempts
        if attempts >= maxAttempts {
            let fm = FileManager.default
            guard let instStr = state["installPath"] as? String,
                  let bakStr = state["backupPath"] as? String,
                  !instStr.isEmpty, !bakStr.isEmpty else {
                state["status"] = "rollback_failed"
                state["lastError"] = "Missing install or backup path during startup rollback."
                try? save(state)
                return "rollback_failed"
            }
            let instURL = URL(fileURLWithPath: instStr)
            let bakURL = URL(fileURLWithPath: bakStr)
            guard fm.fileExists(atPath: bakURL.path) else {
                state["status"] = "rollback_failed"
                state["lastError"] = "Backup bundle missing during startup rollback."
                try? save(state)
                return "rollback_failed"
            }
            let failedURL = instURL.deletingLastPathComponent().appendingPathComponent(instURL.lastPathComponent + ".failed")
            do {
                if fm.fileExists(atPath: failedURL.path) {
                    try fm.removeItem(at: failedURL)
                }
                if fm.fileExists(atPath: instURL.path) {
                    try fm.moveItem(at: instURL, to: failedURL)
                }
                try fm.moveItem(at: bakURL, to: instURL)
            } catch {
                if fm.fileExists(atPath: failedURL.path), !fm.fileExists(atPath: instURL.path) {
                    try? fm.moveItem(at: failedURL, to: instURL)
                }
                state["status"] = "rollback_failed"
                state["lastError"] = error.localizedDescription
                try? save(state)
                return "rollback_failed"
            }
            try? fm.removeItem(at: failedURL)
            state["status"] = "rolled_back"
            state.removeValue(forKey: "lastError")
            try? save(state)
            return "rolled_back"
        }
        try? save(state)
        return "verifying"
    }

    public func markStartupHealthy() {
        var state = load()
        guard (state["status"] as? String) == "pending_boot_verify" else { return }
        let bakStr = state["backupPath"] as? String
        state["status"] = "healthy"
        do {
            try save(state)
        } catch {
            return
        }
        if let bakStr = bakStr, !bakStr.isEmpty {
            try? FileManager.default.removeItem(atPath: bakStr)
        }
    }

    @discardableResult
    public func applyAppBundleSwap(stagedAppURL: URL, targetAppURL: URL, newVersion: String) throws -> URL {
        let fm = FileManager.default
        let plistURL = stagedAppURL.appendingPathComponent("Contents/Info.plist")
        guard fm.fileExists(atPath: plistURL.path) else {
            throw ManifestError("Staged app bundle is missing Contents/Info.plist: \(stagedAppURL.lastPathComponent)")
        }
        let parent = targetAppURL.deletingLastPathComponent()
        try fm.createDirectory(at: parent, withIntermediateDirectories: true)
        let newURL = parent.appendingPathComponent(".\(targetAppURL.lastPathComponent).new", isDirectory: true)
        let bakURL = parent.appendingPathComponent(".\(targetAppURL.lastPathComponent).bak", isDirectory: true)
        try? fm.removeItem(at: newURL)
        try? fm.removeItem(at: bakURL)

        try fm.copyItem(at: stagedAppURL, to: newURL)
        do {
            try recordPendingBootVerify(version: newVersion, installPath: targetAppURL, backupPath: bakURL)
        } catch {
            try? fm.removeItem(at: newURL)
            throw error
        }
        var movedExisting = false
        do {
            if fm.fileExists(atPath: targetAppURL.path) {
                try fm.moveItem(at: targetAppURL, to: bakURL)
                movedExisting = true
            }
            try fm.moveItem(at: newURL, to: targetAppURL)
        } catch {
            var rollbackOk = true
            if movedExisting && fm.fileExists(atPath: bakURL.path) && !fm.fileExists(atPath: targetAppURL.path) {
                do {
                    try fm.moveItem(at: bakURL, to: targetAppURL)
                } catch {
                    rollbackOk = false
                }
            }
            try? fm.removeItem(at: newURL)
            try? save([
                "status": rollbackOk ? "failed" : "rollback_failed",
                "version": newVersion,
                "installPath": targetAppURL.path,
                "backupPath": bakURL.path,
                "lastError": error.localizedDescription,
            ])
            throw error
        }
        return targetAppURL
    }

    @discardableResult
    public func applyDmgUpdate(
        dmgURL: URL,
        targetAppURL: URL,
        newVersion: String,
        mountRunner: ((URL, URL) -> (Int32, String))? = nil,
        detachRunner: ((URL) -> Void)? = nil
    ) throws -> URL {
        let mode = SelfUpdater.detectInstallMode(installURL: targetAppURL)
        guard mode.canSelfInstall else {
            throw ManifestError(mode.reason.isEmpty ? "Install location is read-only; open the release page to update." : mode.reason)
        }
        let fm = FileManager.default
        let mountPoint = fm.temporaryDirectory.appendingPathComponent("psylaunch-dmg-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: mountPoint, withIntermediateDirectories: true)
        let attachFn: (URL, URL) -> (Int32, String) = mountRunner ?? { dmg, mp in
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            proc.arguments = ["attach", "-nobrowse", "-readonly", "-mountpoint", mp.path, dmg.path]
            let errPipe = Pipe()
            proc.standardOutput = Pipe()
            proc.standardError = errPipe
            do {
                try proc.run()
                let err = String(decoding: errPipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                proc.waitUntilExit()
                return (proc.terminationStatus, err)
            } catch {
                return (1, error.localizedDescription)
            }
        }
        let detachFn: (URL) -> Void = detachRunner ?? { mp in
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            proc.arguments = ["detach", "-quiet", mp.path]
            proc.standardOutput = Pipe()
            proc.standardError = Pipe()
            try? proc.run()
            proc.waitUntilExit()
        }

        let (rc, errText) = attachFn(dmgURL, mountPoint)
        guard rc == 0 else {
            try? fm.removeItem(at: mountPoint)
            throw ManifestError("Failed to mount update DMG (\(rc)): \(errText)")
        }
        defer {
            detachFn(mountPoint)
            try? fm.removeItem(at: mountPoint)
        }

        let entries = (try? fm.contentsOfDirectory(at: mountPoint, includingPropertiesForKeys: nil)) ?? []
        guard let stagedApp = entries.first(where: { $0.pathExtension.lowercased() == "app" }) else {
            throw ManifestError("Update DMG does not contain an .app bundle")
        }
        return try applyAppBundleSwap(stagedAppURL: stagedApp, targetAppURL: targetAppURL, newVersion: newVersion)
    }
}
