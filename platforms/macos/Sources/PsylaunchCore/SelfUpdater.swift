import CryptoKit
#if canImport(Darwin)
import Darwin
#endif
import Foundation

public struct ReleaseAsset: Equatable {
    public let name: String
    public let url: String
    public let sha256: String?
    public let size: Int64

    public init(name: String, url: String, sha256: String?, size: Int64 = 0) {
        self.name = name
        self.url = url
        self.sha256 = sha256
        self.size = size
    }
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

public struct HttpFetchResult {
    public let statusCode: Int
    public let data: Data
    public let finalURL: String
    public let headers: [String: String]
    public let notModified: Bool

    public init(statusCode: Int, data: Data, finalURL: String, headers: [String: String] = [:], notModified: Bool = false) {
        self.statusCode = statusCode
        self.data = data
        self.finalURL = finalURL
        self.headers = headers
        self.notModified = notModified
    }
}

public struct UpdateCheckResult {
    public let update: ReleaseUpdate?
    public let notModified: Bool
    public let etag: String
    public let rateLimited: Bool
    public let retryAfterSec: Int
    public let rateLimitResetUTC: String
    public let error: String

    public init(
        update: ReleaseUpdate? = nil,
        notModified: Bool = false,
        etag: String = "",
        rateLimited: Bool = false,
        retryAfterSec: Int = 0,
        rateLimitResetUTC: String = "",
        error: String = ""
    ) {
        self.update = update
        self.notModified = notModified
        self.etag = etag
        self.rateLimited = rateLimited
        self.retryAfterSec = retryAfterSec
        self.rateLimitResetUTC = rateLimitResetUTC
        self.error = error
    }
}

public struct UpdateCanceledError: Error, LocalizedError {
    public let message: String

    public init(_ message: String = "Update canceled.") {
        self.message = message
    }

    public var errorDescription: String? { message }
}

public final class UpdateCancelToken {
    private let lock = NSLock()
    private var cancelled = false
    private weak var activeTask: URLSessionTask?

    public init() {}

    public var isCancelled: Bool {
        lock.lock()
        defer { lock.unlock() }
        return cancelled
    }

    public func attach(_ task: URLSessionTask) {
        var shouldCancel = false
        lock.lock()
        activeTask = task
        shouldCancel = cancelled
        lock.unlock()
        if shouldCancel {
            task.cancel()
        }
    }

    public func cancel() {
        var taskToCancel: URLSessionTask?
        lock.lock()
        cancelled = true
        taskToCancel = activeTask
        lock.unlock()
        taskToCancel?.cancel()
    }
}

public struct InstallMode: Equatable {
    public let canSelfInstall: Bool
    public let mode: String
    public let reason: String
}

public struct AtomicSwapError: Error, LocalizedError {
    public let underlying: Error
    public let rollbackSucceeded: Bool

    public init(underlying: Error, rollbackSucceeded: Bool) {
        self.underlying = underlying
        self.rollbackSucceeded = rollbackSucceeded
    }

    public var errorDescription: String? { underlying.localizedDescription }
}

private final class BoundedDataDelegate: NSObject, URLSessionDataDelegate {
    let maxBytes: Int64
    let sem: DispatchSemaphore
    var blockedError: Error? = nil
    var statusCode: Int = 200
    var headers: [String: String] = [:]
    var finalURL: String = ""
    var buffer = Data()

    init(maxBytes: Int64, sem: DispatchSemaphore) {
        self.maxBytes = maxBytes
        self.sem = sem
    }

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

    func urlSession(
        _ session: URLSession,
        dataTask: URLSessionDataTask,
        didReceive response: URLResponse,
        completionHandler: @escaping (URLSession.ResponseDisposition) -> Void
    ) {
        if let http = response as? HTTPURLResponse {
            statusCode = http.statusCode
            var map: [String: String] = [:]
            for (k, v) in http.allHeaderFields {
                map[String(describing: k).lowercased()] = String(describing: v)
            }
            headers = map
        }
        finalURL = response.url?.absoluteString ?? ""
        if response.expectedContentLength > 0 && response.expectedContentLength > maxBytes {
            blockedError = ManifestError("Response exceeds maximum allowed size (\(maxBytes) bytes).")
            completionHandler(.cancel)
            return
        }
        completionHandler(.allow)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        if Int64(buffer.count) + Int64(data.count) > maxBytes {
            blockedError = ManifestError("Response exceeds maximum allowed size (\(maxBytes) bytes).")
            dataTask.cancel()
            return
        }
        buffer.append(data)
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        if finalURL.isEmpty {
            finalURL = task.response?.url?.absoluteString ?? ""
        }
        if blockedError == nil, let error {
            blockedError = error
        }
        sem.signal()
    }
}

private final class StreamingDownloadDelegate: NSObject, URLSessionDataDelegate {
    let fileHandle: FileHandle
    let maxBytes: Int64
    let expectedSize: Int64
    let cancelToken: UpdateCancelToken?
    let onProgress: ((Int64, Int64) -> Void)?
    let sem: DispatchSemaphore

    var hasher = SHA256()
    var bytesWritten: Int64 = 0
    var totalBytes: Int64 = 0
    var finalURL: String = ""
    var streamError: Error? = nil

    init(
        fileHandle: FileHandle,
        maxBytes: Int64,
        expectedSize: Int64,
        cancelToken: UpdateCancelToken?,
        onProgress: ((Int64, Int64) -> Void)?,
        sem: DispatchSemaphore
    ) {
        self.fileHandle = fileHandle
        self.maxBytes = maxBytes
        self.expectedSize = expectedSize
        self.totalBytes = expectedSize > 0 ? expectedSize : 0
        self.cancelToken = cancelToken
        self.onProgress = onProgress
        self.sem = sem
    }

    func urlSession(
        _ session: URLSession,
        task: URLSessionTask,
        willPerformHTTPRedirection response: HTTPURLResponse,
        newRequest request: URLRequest,
        completionHandler: @escaping (URLRequest?) -> Void
    ) {
        if cancelToken?.isCancelled == true {
            streamError = UpdateCanceledError()
            completionHandler(nil)
            return
        }
        guard let nextURL = request.url?.absoluteString, SelfUpdater.isTrustedGitHubURL(nextURL) else {
            streamError = ManifestError("Blocked untrusted redirect URL: \(request.url?.absoluteString ?? "")")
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

    func urlSession(
        _ session: URLSession,
        dataTask: URLSessionDataTask,
        didReceive response: URLResponse,
        completionHandler: @escaping (URLSession.ResponseDisposition) -> Void
    ) {
        if cancelToken?.isCancelled == true {
            streamError = UpdateCanceledError()
            completionHandler(.cancel)
            return
        }
        finalURL = response.url?.absoluteString ?? ""
        if let http = response as? HTTPURLResponse, !(200...299).contains(http.statusCode) {
            streamError = ManifestError("Download failed with HTTP \(http.statusCode).")
            completionHandler(.cancel)
            return
        }
        if response.expectedContentLength > 0 {
            if response.expectedContentLength > maxBytes {
                streamError = ManifestError("Update asset exceeds maximum allowed size (\(maxBytes) bytes).")
                completionHandler(.cancel)
                return
            }
            totalBytes = response.expectedContentLength
        }
        completionHandler(.allow)
    }

    func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        if streamError != nil {
            dataTask.cancel()
            return
        }
        if cancelToken?.isCancelled == true {
            streamError = UpdateCanceledError()
            dataTask.cancel()
            return
        }
        if bytesWritten + Int64(data.count) > maxBytes {
            streamError = ManifestError("Update asset exceeds maximum allowed size (\(maxBytes) bytes).")
            dataTask.cancel()
            return
        }
        if expectedSize > 0 && bytesWritten + Int64(data.count) > expectedSize {
            streamError = ManifestError("Update asset exceeds expected size (\(expectedSize) bytes).")
            dataTask.cancel()
            return
        }
        do {
            try fileHandle.write(contentsOf: data)
        } catch {
            streamError = error
            dataTask.cancel()
            return
        }
        hasher.update(data: data)
        bytesWritten += Int64(data.count)
        onProgress?(bytesWritten, totalBytes)
    }

    func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
        if finalURL.isEmpty {
            finalURL = task.response?.url?.absoluteString ?? ""
        }
        if streamError == nil {
            if cancelToken?.isCancelled == true {
                streamError = UpdateCanceledError()
            } else if let error {
                streamError = error
            }
        }
        sem.signal()
    }
}

public enum SelfUpdater {
    public static let defaultApiMaxBytes: Int64 = 4 * 1024 * 1024
    public static let defaultMaxAssetBytes: Int64 = 256 * 1024 * 1024
    public static let defaultStreamTimeout: TimeInterval = 60
    public static let watchdogStartedEnv = "PSYLAUNCH_UPDATE_STARTED"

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

    private static let windowsReservedNames: Set<String> = [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ]

    public static func isSafeAssetName(_ name: String) -> Bool {
        guard !name.isEmpty, name.count <= 255 else { return false }
        if name == "." || name == ".." { return false }
        if name.trimmingCharacters(in: .whitespacesAndNewlines) != name { return false }
        if name.hasSuffix(".") || name.hasSuffix(" ") { return false }
        for scalar in name.unicodeScalars {
            if scalar.value < 32 || scalar.value == 127 || scalar == "/" || scalar == "\\" || scalar == ":" {
                return false
            }
        }
        let stem = (name.split(separator: ".", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) ?? name).uppercased()
        return !windowsReservedNames.contains(stem)
    }

    public static func validateSafeAssetName(_ name: String) throws -> String {
        guard isSafeAssetName(name) else {
            throw ManifestError("Unsafe release asset filename rejected: \(name)")
        }
        return name
    }

    public static func safeAssetDownloadURL(updatesDir: URL, assetName: String) throws -> URL {
        let safeName = try validateSafeAssetName(assetName)
        let baseURL = updatesDir.standardizedFileURL.resolvingSymlinksInPath()
        let candidate = updatesDir.appendingPathComponent(safeName, isDirectory: false)
        if let attrs = try? FileManager.default.attributesOfItem(atPath: candidate.path),
           (attrs[.type] as? FileAttributeType) == .typeSymbolicLink {
            throw ManifestError("Unsafe release asset symlink destination rejected: \(safeName)")
        }
        guard candidate.deletingLastPathComponent().standardizedFileURL.resolvingSymlinksInPath().path == baseURL.path else {
            throw ManifestError("Release asset path escapes updates directory: \(safeName)")
        }
        return candidate
    }

    private static func sanitizeHeaders(_ headers: [String: String], for urlString: String) -> [String: String] {
        guard !isGitHubAPIURL(urlString) else { return headers }
        return headers.filter { $0.key.lowercased() != "authorization" }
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
                guard let name = a["name"] as? String, isSafeAssetName(name),
                      let dl = a["browser_download_url"] as? String,
                      isTrustedGitHubURL(dl) else { continue }
                var sha: String? = nil
                if let digest = a["digest"] as? String, digest.lowercased().hasPrefix("sha256:") {
                    let cand = String(digest.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                    let r = NSRange(location: 0, length: cand.utf16.count)
                    if hex64Regex.firstMatch(in: cand, range: r) != nil { sha = cand }
                }
                let assetSize = Int64(JsonValues.asInt(a["size"]) ?? 0)
                assets.append(ReleaseAsset(name: name, url: dl, sha256: sha, size: max(0, assetSize)))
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

    public static func fetchTrustedHTTP(
        url urlString: String,
        headers: [String: String] = ["User-Agent": "Psylaunch-Updater/1.0"],
        maxBytes: Int64 = defaultApiMaxBytes,
        timeout: TimeInterval = 20,
        fetcher: ((String, [String: String]) throws -> HttpFetchResult)? = nil
    ) throws -> HttpFetchResult {
        guard isTrustedGitHubURL(urlString) else {
            throw ManifestError("Blocked untrusted update URL: \(urlString)")
        }
        let cleanHeaders = sanitizeHeaders(headers, for: urlString)
        if let fetcher {
            let res = try fetcher(urlString, cleanHeaders)
            guard isTrustedGitHubURL(res.finalURL) else {
                throw ManifestError("Blocked untrusted redirect destination: \(res.finalURL)")
            }
            if Int64(res.data.count) > maxBytes {
                throw ManifestError("Response exceeds maximum allowed size (\(maxBytes) bytes).")
            }
            return res
        }
        guard let url = URL(string: urlString) else {
            throw ManifestError("Invalid update URL: \(urlString)")
        }
        var req = URLRequest(url: url, timeoutInterval: timeout)
        for (k, v) in cleanHeaders { req.setValue(v, forHTTPHeaderField: k) }

        let sem = DispatchSemaphore(value: 0)
        let delegate = BoundedDataDelegate(maxBytes: maxBytes, sem: sem)
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = timeout
        config.timeoutIntervalForResource = max(timeout, 60)
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        let task = session.dataTask(with: req)
        task.resume()
        sem.wait()

        if let err = delegate.blockedError {
            throw err
        }
        guard isTrustedGitHubURL(delegate.finalURL) else {
            throw ManifestError("Blocked untrusted final URL: \(delegate.finalURL)")
        }
        return HttpFetchResult(
            statusCode: delegate.statusCode,
            data: delegate.buffer,
            finalURL: delegate.finalURL,
            headers: delegate.headers,
            notModified: delegate.statusCode == 304
        )
    }

    public static func fetchTrustedData(
        url urlString: String,
        headers: [String: String] = ["User-Agent": "Psylaunch-Updater/1.0"],
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil
    ) throws -> Data {
        guard isTrustedGitHubURL(urlString) else {
            throw ManifestError("Blocked untrusted update URL: \(urlString)")
        }
        let cleanHeaders = sanitizeHeaders(headers, for: urlString)
        if let fetcher {
            let (data, finalURL) = try fetcher(urlString, cleanHeaders)
            guard isTrustedGitHubURL(finalURL) else {
                throw ManifestError("Blocked untrusted redirect destination: \(finalURL)")
            }
            return data
        }
        let res = try fetchTrustedHTTP(url: urlString, headers: cleanHeaders, maxBytes: defaultApiMaxBytes)
        guard (200...299).contains(res.statusCode) else {
            throw ManifestError("Request failed with HTTP \(res.statusCode).")
        }
        return res.data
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

    private static func loadReleasesCache(at cacheURL: URL?, repository: String) -> [[String: Any]]? {
        guard let cacheURL, FileManager.default.fileExists(atPath: cacheURL.path),
              let data = try? Data(contentsOf: cacheURL),
              let obj = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any],
              (obj["repository"] as? String) == repository,
              let list = obj["releases"] as? [[String: Any]] else {
            return nil
        }
        return list
    }

    private static func saveReleasesCache(at cacheURL: URL?, repository: String, releases: [[String: Any]]) {
        guard let cacheURL else { return }
        let doc: [String: Any] = ["repository": repository, "releases": releases]
        guard let data = try? JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted, .sortedKeys]) else {
            return
        }
        try? FileManager.default.createDirectory(at: cacheURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? data.write(to: cacheURL, options: .atomic)
    }

    public static func checkForUpdatesDetailed(
        repository: String,
        currentTag: String,
        assetPrefix: String = "",
        includePrereleases: Bool = false,
        etag: String = "",
        rateLimitResetUTC: String = "",
        cacheURL: URL? = nil,
        nowUTC: Date = Date(),
        fetcher: ((String, [String: String]) throws -> HttpFetchResult)? = nil,
        env: [String: String]? = nil,
        ghTokenRunner: (() -> String?)? = nil
    ) throws -> UpdateCheckResult {
        if !rateLimitResetUTC.isEmpty {
            let fmt = ISO8601DateFormatter()
            fmt.formatOptions = [.withInternetDateTime]
            if let resetDate = fmt.date(from: rateLimitResetUTC), resetDate > nowUTC {
                return UpdateCheckResult(
                    etag: etag,
                    rateLimited: true,
                    retryAfterSec: max(1, Int(resetDate.timeIntervalSince(nowUTC))),
                    rateLimitResetUTC: rateLimitResetUTC,
                    error: "GitHub API rate limit exceeded."
                )
            }
        }

        let url = "https://api.github.com/repos/\(repository)/releases?per_page=15"
        var headers = ["User-Agent": "Psylaunch-Updater/1.0", "Accept": "application/vnd.github+json"]
        let cached = loadReleasesCache(at: cacheURL, repository: repository)
        if !etag.isEmpty && cached != nil {
            headers["If-None-Match"] = etag
        }
        if let token = resolveGitHubToken(env: env, ghTokenRunner: ghTokenRunner), isGitHubAPIURL(url) {
            headers["Authorization"] = "Bearer \(token)"
        }
        let res = try fetchTrustedHTTP(url: url, headers: headers, maxBytes: defaultApiMaxBytes, fetcher: fetcher)
        let lowerHeaders = Dictionary(uniqueKeysWithValues: res.headers.map { ($0.key.lowercased(), $0.value) })
        let respEtag = (lowerHeaders["etag"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)

        if res.notModified || res.statusCode == 304 {
            let cachedUpdate = cached.flatMap {
                selectLatestRelease($0, currentTag: currentTag, assetPrefix: assetPrefix, includePrereleases: includePrereleases, repository: repository)
            }
            return UpdateCheckResult(
                update: cachedUpdate,
                notModified: true,
                etag: respEtag.isEmpty ? etag : respEtag
            )
        }

        let remaining = lowerHeaders["x-ratelimit-remaining"]?.trimmingCharacters(in: .whitespacesAndNewlines)
        let retryAfterHeader = lowerHeaders["retry-after"]?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if res.statusCode == 429 || (res.statusCode == 403 && (remaining == "0" || !retryAfterHeader.isEmpty)) {
            var waitSec = 300
            if let sec = Int(retryAfterHeader), sec > 0 {
                waitSec = min(3600, max(60, sec))
            } else if let resetRaw = lowerHeaders["x-ratelimit-reset"]?.trimmingCharacters(in: .whitespacesAndNewlines),
                      let epoch = TimeInterval(resetRaw), epoch > 0 {
                let delta = Int(epoch - nowUTC.timeIntervalSince1970)
                waitSec = min(3600, max(60, delta))
            }
            let resetDate = nowUTC.addingTimeInterval(TimeInterval(waitSec))
            let fmt = ISO8601DateFormatter()
            fmt.formatOptions = [.withInternetDateTime]
            return UpdateCheckResult(
                etag: etag,
                rateLimited: true,
                retryAfterSec: waitSec,
                rateLimitResetUTC: fmt.string(from: resetDate),
                error: "GitHub API rate limit exceeded."
            )
        }

        guard (200...299).contains(res.statusCode) else {
            throw ManifestError("GitHub release check failed with HTTP \(res.statusCode).")
        }
        guard let list = (try JSONSerialization.jsonObject(with: res.data)) as? [[String: Any]] else {
            return UpdateCheckResult(etag: respEtag.isEmpty ? etag : respEtag)
        }
        saveReleasesCache(at: cacheURL, repository: repository, releases: list)
        let update = selectLatestRelease(list, currentTag: currentTag, assetPrefix: assetPrefix, includePrereleases: includePrereleases, repository: repository)
        return UpdateCheckResult(update: update, etag: respEtag.isEmpty ? etag : respEtag)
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

    public static func streamTrustedFile(
        url urlString: String,
        destURL: URL,
        headers: [String: String] = ["User-Agent": "Psylaunch-Updater/1.0"],
        expectedSize: Int64 = 0,
        maxBytes: Int64 = defaultMaxAssetBytes,
        timeout: TimeInterval = defaultStreamTimeout,
        cancelToken: UpdateCancelToken? = nil,
        onProgress: ((Int64, Int64) -> Void)? = nil,
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil
    ) throws -> (sha256: String, bytesWritten: Int64, finalURL: String) {
        guard isTrustedGitHubURL(urlString) else {
            throw ManifestError("Blocked untrusted update URL: \(urlString)")
        }
        let cleanHeaders = sanitizeHeaders(headers, for: urlString)
        if expectedSize > 0 && expectedSize > maxBytes {
            throw ManifestError("Update asset exceeds maximum allowed size (\(maxBytes) bytes).")
        }
        if cancelToken?.isCancelled == true {
            throw UpdateCanceledError()
        }

        let fm = FileManager.default
        try fm.createDirectory(at: destURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        if fm.fileExists(atPath: destURL.path) {
            try fm.removeItem(at: destURL)
        }
        guard fm.createFile(atPath: destURL.path, contents: Data()) else {
            throw ManifestError("Failed to create download file: \(destURL.lastPathComponent)")
        }

        if let fetcher {
            let (data, finalURL) = try fetcher(urlString, cleanHeaders)
            guard isTrustedGitHubURL(finalURL) else {
                try? fm.removeItem(at: destURL)
                throw ManifestError("Blocked untrusted redirect destination: \(finalURL)")
            }
            if Int64(data.count) > maxBytes {
                try? fm.removeItem(at: destURL)
                throw ManifestError("Update asset exceeds maximum allowed size (\(maxBytes) bytes).")
            }
            let handle = try FileHandle(forWritingTo: destURL)
            defer { handle.closeFile() }
            try handle.truncate(atOffset: 0)
            var hasher = SHA256()
            let chunkSize = 65536
            var offset = 0
            let total = expectedSize > 0 ? expectedSize : Int64(data.count)
            while offset < data.count {
                if cancelToken?.isCancelled == true {
                    try? fm.removeItem(at: destURL)
                    throw UpdateCanceledError()
                }
                let end = min(offset + chunkSize, data.count)
                if expectedSize > 0 && Int64(end) > expectedSize {
                    try? fm.removeItem(at: destURL)
                    throw ManifestError("Update asset exceeds expected size (\(expectedSize) bytes).")
                }
                let slice = data.subdata(in: offset..<end)
                hasher.update(data: slice)
                try handle.write(contentsOf: slice)
                offset = end
                onProgress?(Int64(offset), total)
            }
            if data.isEmpty {
                onProgress?(0, total)
            }
            if expectedSize > 0 && Int64(data.count) != expectedSize {
                try? fm.removeItem(at: destURL)
                throw ManifestError("Asset size mismatch: expected \(expectedSize), got \(data.count).")
            }
            let digest = hasher.finalize().map { String(format: "%02x", $0) }.joined()
            return (digest, Int64(data.count), finalURL)
        }

        guard let url = URL(string: urlString) else {
            try? fm.removeItem(at: destURL)
            throw ManifestError("Invalid update URL: \(urlString)")
        }
        let handle = try FileHandle(forWritingTo: destURL)
        var closeHandle = true
        defer { if closeHandle { handle.closeFile() } }
        try handle.truncate(atOffset: 0)

        var req = URLRequest(url: url, timeoutInterval: timeout)
        for (k, v) in cleanHeaders { req.setValue(v, forHTTPHeaderField: k) }

        let sem = DispatchSemaphore(value: 0)
        let delegate = StreamingDownloadDelegate(
            fileHandle: handle,
            maxBytes: maxBytes,
            expectedSize: expectedSize,
            cancelToken: cancelToken,
            onProgress: onProgress,
            sem: sem
        )
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = timeout
        config.timeoutIntervalForResource = 1800
        let session = URLSession(configuration: config, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }

        let task = session.dataTask(with: req)
        cancelToken?.attach(task)
        if cancelToken?.isCancelled == true {
            task.cancel()
            closeHandle = false
            handle.closeFile()
            try? fm.removeItem(at: destURL)
            throw UpdateCanceledError()
        }
        task.resume()
        sem.wait()

        closeHandle = false
        handle.closeFile()

        if let err = delegate.streamError {
            try? fm.removeItem(at: destURL)
            throw err
        }
        guard isTrustedGitHubURL(delegate.finalURL) else {
            try? fm.removeItem(at: destURL)
            throw ManifestError("Blocked untrusted final URL: \(delegate.finalURL)")
        }
        if expectedSize > 0 && delegate.bytesWritten != expectedSize {
            try? fm.removeItem(at: destURL)
            throw ManifestError("Asset size mismatch: expected \(expectedSize), got \(delegate.bytesWritten).")
        }
        let digest = delegate.hasher.finalize().map { String(format: "%02x", $0) }.joined()
        return (digest, delegate.bytesWritten, delegate.finalURL)
    }

    public static func verifyAndDownloadAsset(
        update: ReleaseUpdate,
        asset: ReleaseAsset,
        destURL: URL,
        expectedSha256: String? = nil,
        maxBytes: Int64 = defaultMaxAssetBytes,
        timeout: TimeInterval = defaultStreamTimeout,
        cancelToken: UpdateCancelToken? = nil,
        onProgress: ((Int64, Int64) -> Void)? = nil,
        fetcher: ((String, [String: String]) throws -> (Data, String))? = nil
    ) throws -> String {
        _ = try validateSafeAssetName(asset.name)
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
            let result = try streamTrustedFile(
                url: asset.url,
                destURL: partURL,
                expectedSize: asset.size,
                maxBytes: maxBytes,
                timeout: timeout,
                cancelToken: cancelToken,
                onProgress: onProgress,
                fetcher: fetcher
            )
            guard result.sha256 == expected else {
                throw ManifestError("SHA-256 mismatch for \(asset.name): expected \(expected), got \(result.sha256)")
            }
            if fm.fileExists(atPath: destURL.path) { try fm.removeItem(at: destURL) }
            try fm.moveItem(at: partURL, to: destURL)
            return result.sha256
        } catch {
            try? fm.removeItem(at: partURL)
            throw error
        }
    }

    private static func isReadOnlyMount(at path: String) -> Bool {
        #if canImport(Darwin)
        var fs = statfs()
        if statfs(path, &fs) == 0 {
            return (fs.f_flags & UInt32(MNT_RDONLY)) != 0
        }
        #endif
        return false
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
        let fm = FileManager.default
        let parentURL = installURL.deletingLastPathComponent()
        if isReadOnlyMount(at: parentURL.path) || (fm.fileExists(atPath: path) && isReadOnlyMount(at: path)) {
            return InstallMode(canSelfInstall: false, mode: "open_release_page", reason: "Install volume is read-only.")
        }
        if !fm.isWritableFile(atPath: parentURL.path) {
            return InstallMode(canSelfInstall: false, mode: "open_release_page", reason: "Application directory is not writable.")
        }
        if fm.fileExists(atPath: path) && !fm.isWritableFile(atPath: path) {
            return InstallMode(canSelfInstall: false, mode: "open_release_page", reason: "Application bundle is not writable.")
        }
        return InstallMode(canSelfInstall: true, mode: "app_swap", reason: "")
    }

    public static func clearQuarantine(at url: URL) {
        #if canImport(Darwin)
        let fm = FileManager.default
        _ = removexattr(url.path, "com.apple.quarantine", XATTR_NOFOLLOW)
        if let enumerator = fm.enumerator(at: url, includingPropertiesForKeys: nil) {
            for case let child as URL in enumerator {
                _ = removexattr(child.path, "com.apple.quarantine", XATTR_NOFOLLOW)
            }
        }
        #endif
    }

    public static func atomicSwap(newURL: URL, targetURL: URL, backupURL: URL) throws {
        let fm = FileManager.default
        if fm.fileExists(atPath: backupURL.path) {
            try? fm.removeItem(at: backupURL)
        }
        #if os(macOS)
        if fm.fileExists(atPath: targetURL.path) {
            let swapRC = renamex_np(targetURL.path, newURL.path, UInt32(RENAME_SWAP))
            if swapRC == 0 {
                do {
                    try fm.moveItem(at: newURL, to: backupURL)
                    return
                } catch {
                    let undoRC = renamex_np(targetURL.path, newURL.path, UInt32(RENAME_SWAP))
                    throw AtomicSwapError(underlying: error, rollbackSucceeded: undoRC == 0)
                }
            }
        }
        #endif
        var movedExisting = false
        do {
            if fm.fileExists(atPath: targetURL.path) {
                try fm.moveItem(at: targetURL, to: backupURL)
                movedExisting = true
            }
            try fm.moveItem(at: newURL, to: targetURL)
        } catch {
            if !movedExisting {
                throw AtomicSwapError(underlying: error, rollbackSucceeded: true)
            }
            var rollbackOk = false
            if fm.fileExists(atPath: backupURL.path) && !fm.fileExists(atPath: targetURL.path) {
                do {
                    try fm.moveItem(at: backupURL, to: targetURL)
                    rollbackOk = true
                } catch {
                    rollbackOk = false
                }
            }
            throw AtomicSwapError(underlying: error, rollbackSucceeded: rollbackOk)
        }
    }

    public static func verifyStagedAppBundle(
        stagedAppURL: URL,
        expectedBundleId: String = "",
        expectedVersion: String = "",
        codesignRunner: ((URL) -> (Int32, String))? = nil
    ) throws {
        let plistURL = stagedAppURL.appendingPathComponent("Contents/Info.plist")
        guard FileManager.default.fileExists(atPath: plistURL.path) else {
            throw ManifestError("Staged app bundle is missing Contents/Info.plist: \(stagedAppURL.lastPathComponent)")
        }
        let plistData = try Data(contentsOf: plistURL)
        guard let plist = (try PropertyListSerialization.propertyList(from: plistData, options: [], format: nil)) as? [String: Any] else {
            throw ManifestError("Staged app bundle has an invalid Info.plist.")
        }
        if !expectedBundleId.isEmpty {
            let actualId = (plist["CFBundleIdentifier"] as? String) ?? ""
            guard actualId == expectedBundleId else {
                throw ManifestError("Bundle identifier mismatch: expected \(expectedBundleId), got \(actualId).")
            }
        }
        if !expectedVersion.isEmpty {
            let normExpected = expectedVersion.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
            let actualRaw = ((plist["CFBundleShortVersionString"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let normActual = actualRaw.replacingOccurrences(of: "^[vV]", with: "", options: .regularExpression)
            guard !normActual.isEmpty && normActual == normExpected else {
                throw ManifestError("Bundle version mismatch: expected \(normExpected), got \(actualRaw).")
            }
        }
        let verifyFn: (URL) -> (Int32, String) = codesignRunner ?? { bundle in
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/codesign")
            proc.arguments = ["--verify", "--deep", "--strict", bundle.path]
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
        let (rc, errText) = verifyFn(stagedAppURL)
        guard rc == 0 else {
            throw ManifestError("Code signature verification failed (\(rc)): \(errText.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        clearQuarantine(at: stagedAppURL)
    }
}

public final class UpdateTransactionManager {
    public let dataDir: URL
    public let stateURL: URL
    public var failedNoteURL: URL {
        dataDir.appendingPathComponent("updates/last-failed-update.txt")
    }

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
    public func applyAppBundleSwap(
        stagedAppURL: URL,
        targetAppURL: URL,
        newVersion: String,
        expectedBundleId: String = "",
        expectedVersion: String = "",
        verifyBundle: Bool = false,
        dittoRunner: ((URL, URL) -> (Int32, String))? = nil,
        codesignRunner: ((URL) -> (Int32, String))? = nil
    ) throws -> URL {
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

        let copyFn: (URL, URL) -> (Int32, String) = dittoRunner ?? { src, dst in
            let proc = Process()
            let dittoPath = "/usr/bin/ditto"
            if fm.isExecutableFile(atPath: dittoPath) {
                proc.executableURL = URL(fileURLWithPath: dittoPath)
                proc.arguments = [src.path, dst.path]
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
            do {
                try fm.copyItem(at: src, to: dst)
                return (0, "")
            } catch {
                return (1, error.localizedDescription)
            }
        }
        let (copyRC, copyErr) = copyFn(stagedAppURL, newURL)
        guard copyRC == 0 else {
            try? fm.removeItem(at: newURL)
            throw ManifestError("Failed to stage app bundle (\(copyRC)): \(copyErr)")
        }

        if verifyBundle || !expectedBundleId.isEmpty || !expectedVersion.isEmpty || codesignRunner != nil {
            do {
                try SelfUpdater.verifyStagedAppBundle(
                    stagedAppURL: newURL,
                    expectedBundleId: expectedBundleId,
                    expectedVersion: expectedVersion,
                    codesignRunner: codesignRunner
                )
            } catch {
                try? fm.removeItem(at: newURL)
                throw error
            }
        } else {
            SelfUpdater.clearQuarantine(at: newURL)
        }

        do {
            try recordPendingBootVerify(version: newVersion, installPath: targetAppURL, backupPath: bakURL)
        } catch {
            try? fm.removeItem(at: newURL)
            throw error
        }
        do {
            try SelfUpdater.atomicSwap(newURL: newURL, targetURL: targetAppURL, backupURL: bakURL)
        } catch {
            let rollbackOk = (error as? AtomicSwapError)?.rollbackSucceeded ?? false
            if rollbackOk {
                try? fm.removeItem(at: newURL)
            }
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
        expectedBundleId: String = "",
        expectedVersion: String = "",
        mountRunner: ((URL, URL) -> (Int32, String))? = nil,
        detachRunner: ((URL) -> Void)? = nil,
        dittoRunner: ((URL, URL) -> (Int32, String))? = nil,
        codesignRunner: ((URL) -> (Int32, String))? = nil
    ) throws -> URL {
        let mode = SelfUpdater.detectInstallMode(installURL: targetAppURL)
        guard mode.canSelfInstall else {
            throw ManifestError(mode.reason.isEmpty ? "Install location is read-only; open the release page to update." : mode.reason)
        }
        let fm = FileManager.default
        let mountPoint = fm.temporaryDirectory.appendingPathComponent("psylaunch-dmg-\(UUID().uuidString.prefix(8))", isDirectory: true)
        try fm.createDirectory(at: mountPoint, withIntermediateDirectories: true)
        let attachFn: (URL, URL) -> (Int32, String) = mountRunner ?? { dmg, mp in
            var lastRC: Int32 = 1
            var lastErr = ""
            for attempt in 0..<3 {
                let proc = Process()
                proc.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
                proc.arguments = ["attach", "-nobrowse", "-readonly", "-noautoopen", "-noverify", "-mountpoint", mp.path, dmg.path]
                let errPipe = Pipe()
                proc.standardOutput = Pipe()
                proc.standardError = errPipe
                do {
                    try proc.run()
                    lastErr = String(decoding: errPipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                    proc.waitUntilExit()
                    lastRC = proc.terminationStatus
                    if lastRC == 0 { return (0, "") }
                } catch {
                    lastErr = error.localizedDescription
                }
                if attempt < 2 {
                    Thread.sleep(forTimeInterval: 0.4)
                }
            }
            return (lastRC, lastErr)
        }
        let detachFn: (URL) -> Void = detachRunner ?? { mp in
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
            proc.arguments = ["detach", "-quiet", mp.path]
            proc.standardOutput = Pipe()
            proc.standardError = Pipe()
            try? proc.run()
            proc.waitUntilExit()
            if proc.terminationStatus != 0 {
                let forceProc = Process()
                forceProc.executableURL = URL(fileURLWithPath: "/usr/bin/hdiutil")
                forceProc.arguments = ["detach", "-force", "-quiet", mp.path]
                forceProc.standardOutput = Pipe()
                forceProc.standardError = Pipe()
                try? forceProc.run()
                forceProc.waitUntilExit()
            }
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
        return try applyAppBundleSwap(
            stagedAppURL: stagedApp,
            targetAppURL: targetAppURL,
            newVersion: newVersion,
            expectedBundleId: expectedBundleId,
            expectedVersion: expectedVersion.isEmpty ? newVersion : expectedVersion,
            verifyBundle: true,
            dittoRunner: dittoRunner,
            codesignRunner: codesignRunner
        )
    }

    private static let watchdogScript = """
    pid="$1"; started="$2"; inst="$3"; bak="$4"; note="$5"; oldver="$6"; wait_tenths="$7"; app="$8"; state="$9"
    shift 9
    i=0
    while [ "$pid" -gt 0 ] 2>/dev/null && kill -0 "$pid" 2>/dev/null && [ "$i" -lt 600 ]; do
      i=$((i + 1)); sleep 0.1
    done
    if [ "$#" -gt 0 ]; then
      /usr/bin/open --env "PSYLAUNCH_UPDATE_STARTED=$started" "$app" --args "$@" >/dev/null 2>&1 || true
    else
      /usr/bin/open --env "PSYLAUNCH_UPDATE_STARTED=$started" "$app" >/dev/null 2>&1 || true
    fi
    i=0
    while [ ! -e "$started" ] && [ "$i" -lt "$wait_tenths" ]; do
      i=$((i + 1)); sleep 0.1
    done
    if [ -e "$started" ]; then
      rm -f "$started"
      if [ -n "$bak" ] && [ -e "$bak" ]; then rm -rf "$bak"; fi
      exit 0
    fi
    failed="${inst}.failed"
    rm -rf "$failed" 2>/dev/null || true
    rb_ok=0
    if [ -e "$bak" ]; then
      mv_ok=1
      if [ -e "$inst" ]; then mv "$inst" "$failed" || mv_ok=0; fi
      if [ "$mv_ok" -eq 1 ]; then
        if mv "$bak" "$inst"; then
          rb_ok=1
        elif [ -e "$failed" ] && [ ! -e "$inst" ]; then
          mv "$failed" "$inst" 2>/dev/null || true
        fi
      fi
    fi
    if [ "$rb_ok" -eq 1 ]; then
      rm -rf "$failed" 2>/dev/null || true
      mkdir -p "$(dirname "$state")"
      printf '{"status": "rolled_back"}\\n' > "${state}.tmp" && mv "${state}.tmp" "$state"
      mkdir -p "$(dirname "$note")"
      printf "%s" "$oldver" > "$note"
      if [ "$#" -gt 0 ]; then
        /usr/bin/open "$app" --args "$@" >/dev/null 2>&1 || true
      else
        /usr/bin/open "$app" >/dev/null 2>&1 || true
      fi
    else
      mkdir -p "$(dirname "$state")"
      printf '{"status": "rollback_failed", "lastError": "Watchdog failed to restore backup bundle."}\\n' > "${state}.tmp" && mv "${state}.tmp" "$state"
      if [ -e "$inst" ]; then
        if [ "$#" -gt 0 ]; then
          /usr/bin/open "$app" --args "$@" >/dev/null 2>&1 || true
        else
          /usr/bin/open "$app" >/dev/null 2>&1 || true
        fi
      fi
      exit 1
    fi
    """

    @discardableResult
    public func launchWatchdogRelaunch(
        pid: Int32,
        appURL: URL,
        backupURL: URL,
        oldVersion: String,
        waitSeconds: Int = 120,
        launchArgs: [String] = [],
        launcher: ((URL, [String]) throws -> Void)? = nil
    ) throws -> URL {
        let updatesDir = dataDir.appendingPathComponent("updates", isDirectory: true)
        try FileManager.default.createDirectory(at: updatesDir, withIntermediateDirectories: true)
        let startedURL = updatesDir.appendingPathComponent("watchdog-started-\(UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased())")
        let waitTenths = max(1, waitSeconds * 10)
        let shURL = URL(fileURLWithPath: "/bin/sh")
        let args = [
            "-c",
            Self.watchdogScript,
            "sh",
            String(max(0, Int(pid))),
            startedURL.path,
            appURL.path,
            backupURL.path,
            failedNoteURL.path,
            oldVersion,
            String(waitTenths),
            appURL.path,
            stateURL.path,
        ] + launchArgs
        if let launcher {
            try launcher(shURL, args)
        } else {
            let proc = Process()
            proc.executableURL = shURL
            proc.arguments = args
            proc.standardInput = FileHandle.nullDevice
            proc.standardOutput = FileHandle.nullDevice
            proc.standardError = FileHandle.nullDevice
            try proc.run()
        }
        return startedURL
    }

    @discardableResult
    public func confirmWatchdogStarted(env: [String: String]? = nil) -> Bool {
        let raw = (env ?? ProcessInfo.processInfo.environment)[SelfUpdater.watchdogStartedEnv] ?? ""
        if env == nil {
            #if canImport(Darwin)
            unsetenv(SelfUpdater.watchdogStartedEnv)
            #endif
        }
        guard !raw.isEmpty else { return false }
        let updatesDir = dataDir.appendingPathComponent("updates", isDirectory: true).resolvingSymlinksInPath()
        let candidate = URL(fileURLWithPath: raw)
        let fm = FileManager.default
        if let attrs = try? fm.attributesOfItem(atPath: candidate.path),
           (attrs[.type] as? FileAttributeType) == .typeSymbolicLink {
            return false
        }
        let resolvedParent = candidate.deletingLastPathComponent().resolvingSymlinksInPath()
        guard resolvedParent.path == updatesDir.path,
              candidate.lastPathComponent.hasPrefix("watchdog-started-") else {
            return false
        }
        do {
            try fm.createDirectory(at: updatesDir, withIntermediateDirectories: true)
            try Data().write(to: candidate, options: .atomic)
        } catch {
            return false
        }
        markStartupHealthy()
        return true
    }

    public func takeFailedUpdateNote() -> String? {
        let fm = FileManager.default
        guard fm.fileExists(atPath: failedNoteURL.path) else { return nil }
        guard let text = try? String(contentsOf: failedNoteURL, encoding: .utf8) else { return nil }
        try? fm.removeItem(at: failedNoteURL)
        var state = load()
        if (state["status"] as? String) == "pending_boot_verify" {
            state["status"] = "rolled_back"
            state.removeValue(forKey: "lastError")
            try? save(state)
        }
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : String(trimmed.prefix(32))
    }
}
