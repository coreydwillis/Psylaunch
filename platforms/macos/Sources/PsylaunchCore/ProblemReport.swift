import Foundation

public enum ProblemReportGenerator {
    private static let sensitiveKeyParts = ["password", "passwd", "token", "secret", "api_key", "apikey", "authorization", "room_code", "roomcode", "invite"]
    private static let maxLogBytes = 2 * 1024 * 1024

    private static let defaultRules: [(NSRegularExpression, String)] = [
        (try! NSRegularExpression(pattern: "([\\\\/]+(?:Users|home|run[\\\\/]+media|media)[\\\\/]+)[^\\\\/]+", options: [.caseInsensitive]), "(user)"),
        (try! NSRegularExpression(pattern: "()\\b[a-z][a-z0-9+.-]*://(?:join|invite|room)/\\S+", options: [.caseInsensitive]), "<INVITE>"),
        (try! NSRegularExpression(pattern: "()\\b(?!https?://)[a-z][a-z0-9+.-]*://[^\\s/]+/[A-Za-z0-9_-]{1,32}(?:#\\S+)?", options: [.caseInsensitive]), "<INVITE>"),
        (try! NSRegularExpression(pattern: "()(?<![\\w-])[\\w-]{2,32}@[\\w.-]+:\\d{1,5}(?:#\\S+)?", options: [.caseInsensitive]), "<INVITE>"),
        (try! NSRegularExpression(pattern: "()\\bPSY(?:-[0-9A-F]{4}){3}\\b", options: [.caseInsensitive]), "<INVITE>"),
        (try! NSRegularExpression(pattern: "()\\b(?:https?://)?(?:discord\\.gg|discord(?:app)?\\.com/invite|discord-\\d+:/)/\\S+", options: [.caseInsensitive]), "<INVITE>"),
        (try! NSRegularExpression(pattern: "((?:password|passwd|token|secret|api[_-]?key|room[_-]?code|authorization)\\w*\\s*[=:]\\s*)[^\\s(](?:[^\\r\\n()]*[^\\s()])?", options: [.caseInsensitive]), "(password)"),
        (try! NSRegularExpression(pattern: "()[\\w.+-]+@[\\w-]+(?:\\.[\\w-]+)+", options: [.caseInsensitive]), "<EMAIL>"),
        (try! NSRegularExpression(pattern: "()(?<![\\d.])(?:(?:25[0-5]|2[0-4]\\d|1?\\d?\\d)\\.){3}(?:25[0-5]|2[0-4]\\d|1?\\d?\\d)(?::\\d{1,5})?(?!\\d|\\.\\d)"), "<IP>"),
        (try! NSRegularExpression(pattern: "()(?<![\\w:])(?=[0-9a-f:]*\\d)(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?::(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4})*)?(?![\\w:])", options: [.caseInsensitive]), "<IP>"),
        (try! NSRegularExpression(pattern: "()(?<![\\w:])(?:[0-9a-f]{1,4}:){4,7}[0-9a-f]{1,4}(?![\\w:])", options: [.caseInsensitive]), "<IP>"),
        (try! NSRegularExpression(pattern: "()\\b7656119\\d{10}\\b"), "<STEAM_ID>"),
    ]

    private static func replaceExactPath(_ text: String, rawPath: String, token: String) -> String {
        let clean = rawPath.trimmingCharacters(in: CharacterSet(charactersIn: "/\\"))
        guard rawPath.count > 3, !clean.isEmpty else { return text }
        var trimmed = rawPath
        while trimmed.hasSuffix("/") || trimmed.hasSuffix("\\") {
            trimmed.removeLast()
        }
        guard trimmed.count > 3 else { return text }
        let escaped = NSRegularExpression.escapedPattern(for: trimmed)
        guard let re = try? NSRegularExpression(pattern: escaped + "(?=[\\\\/\\s'\":;,)]|$)", options: [.caseInsensitive]) else {
            return text
        }
        let range = NSRange(location: 0, length: text.utf16.count)
        return re.stringByReplacingMatches(in: text, range: range, withTemplate: NSRegularExpression.escapedTemplate(for: token))
    }

    public static func redact(
        _ text: String,
        home: String = "",
        gameDir: String = "",
        dataDir: String = "",
        extraSecrets: [String] = [],
        customPatterns: [String] = []
    ) -> String {
        var out = text.replacingOccurrences(of: "\r", with: "")
        if !dataDir.isEmpty { out = replaceExactPath(out, rawPath: dataDir, token: "<DATA_DIR>") }
        if !gameDir.isEmpty { out = replaceExactPath(out, rawPath: gameDir, token: "<GAME_DIR>") }
        if !home.isEmpty { out = replaceExactPath(out, rawPath: home, token: "<HOME>") }
        for secret in extraSecrets where !secret.isEmpty {
            out = out.replacingOccurrences(of: secret, with: "[REDACTED]")
        }
        let customRegexes = customPatterns.compactMap { try? NSRegularExpression(pattern: $0, options: [.caseInsensitive]) }
        let lines = out.split(separator: "\n", omittingEmptySubsequences: false).map { rawLine -> String in
            var line = String(rawLine)
            for re in customRegexes {
                let r = NSRange(location: 0, length: line.utf16.count)
                line = re.stringByReplacingMatches(in: line, range: r, withTemplate: "[REDACTED]")
            }
            for (re, rep) in defaultRules {
                let r = NSRange(location: 0, length: line.utf16.count)
                line = re.stringByReplacingMatches(in: line, range: r, withTemplate: "$1" + NSRegularExpression.escapedTemplate(for: rep))
            }
            return line
        }
        return lines.joined(separator: "\n")
    }

    private static func tailFile(_ url: URL, maxLines: Int) -> String? {
        guard let fh = try? FileHandle(forReadingFrom: url) else { return nil }
        defer { try? fh.close() }
        let end = fh.seekToEndOfFile()
        let start = end > UInt64(maxLogBytes) ? end - UInt64(maxLogBytes) : 0
        fh.seek(toFileOffset: start)
        let raw = String(decoding: fh.readDataToEndOfFile(), as: UTF8.self).replacingOccurrences(of: "\r", with: "")
        let trimmed = raw.trimmingCharacters(in: CharacterSet(charactersIn: "\n"))
        let lines = trimmed.isEmpty ? [] : trimmed.split(separator: "\n", omittingEmptySubsequences: false).map(String.init)
        if lines.count > maxLines {
            return (["(\(lines.count - maxLines) earlier lines left out)"] + lines.suffix(maxLines)).joined(separator: "\n")
        }
        return lines.joined(separator: "\n")
    }

    public static func collectEnvSecrets() -> [String] {
        var out: [String] = []
        for (k, v) in ProcessInfo.processInfo.environment {
            let low = k.lowercased()
            if sensitiveKeyParts.contains(where: { low.contains($0) }) && v.count >= 4 {
                out.append(v)
            }
        }
        return out
    }

    public static func generate(
        manifest: ResolvedManifest,
        dataDir: URL,
        gameDir: URL?,
        editionStatus: String = "unknown",
        editionLabel: String = "",
        settings: [String: Any] = [:],
        extraSecrets: [String] = [],
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        adapterRunner: GameAdapterRunner? = nil
    ) -> String {
        let prCap = manifest.capabilities["problemReport"] as? [String: Any]
        let customPatterns = (prCap?["redactPatterns"] as? [String]) ?? []
        let maxLines = JsonValues.asInt(prCap?["maxLogLines"]) ?? 500
        let logFiles = (prCap?["logFiles"] as? [String]) ?? []

        let allSecrets = collectEnvSecrets() + extraSecrets

        var lines: [String] = [
            "\(manifest.productName) Problem Report",
            "",
            "Local paths, usernames, IP addresses, invites, passwords, and secrets were removed.",
            "Review this file before sharing it.",
            "",
            "Product: \(manifest.productName) v\(manifest.productVersion)",
            "Platform: \(manifest.platform) (\(manifest.environment))",
            "System: \(ProcessInfo.processInfo.operatingSystemVersionString)",
            "Edition: \(editionStatus)" + (editionLabel.isEmpty ? "" : " (\(editionLabel))"),
            "",
            "== Settings ==",
        ]
        var shown = 0
        for key in settings.keys.sorted() {
            let low = key.lowercased()
            if manifest.controlsById[key]?.type == "secret" || sensitiveKeyParts.contains(where: { low.contains($0) }) {
                continue
            }
            let val = settings[key]
            if let b = JsonValues.asBool(val) {
                lines.append("\(key): \(b ? "on" : "off")")
                shown += 1
            } else if let n = JsonValues.asNumber(val) {
                lines.append("\(key): \(n)")
                shown += 1
            } else if let s = val as? String, s.count <= 64, !s.contains("/"), !s.contains("\\") {
                lines.append("\(key): \(s)")
                shown += 1
            }
        }
        if shown == 0 { lines.append("None") }

        if let adapterRunner,
           let diagRes = adapterRunner.invokeOptional(
               hook: "diagnose",
               gameDir: gameDir?.path,
               dataDir: dataDir.path,
               settings: settings,
               secrets: allSecrets
           ),
           diagRes.ok,
           let diagBody = diagRes.result {
            var diagLines: [String] = []
            if let diagMap = diagBody["diagnostics"] as? [String: Any] {
                for dk in diagMap.keys.sorted() {
                    let lowDk = dk.lowercased()
                    if sensitiveKeyParts.contains(where: { lowDk.contains($0) }) { continue }
                    diagLines.append("\(dk): \(diagMap[dk] ?? "")")
                }
            }
            if let diagWarnings = diagBody["warnings"] as? [Any] {
                for w in diagWarnings {
                    let wt = String(describing: w).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !wt.isEmpty { diagLines.append("WARNING: \(wt)") }
                }
            }
            if let diagSections = diagBody["sections"] as? [[String: Any]] {
                for sec in diagSections {
                    if let title = sec["title"] as? String, !title.isEmpty {
                        diagLines.append("--- \(title) ---")
                        diagLines.append(String(describing: sec["body"] ?? ""))
                    }
                }
            }
            if !diagLines.isEmpty {
                lines.append("")
                lines.append("== Adapter Diagnostics ==")
                lines.append(contentsOf: diagLines)
            }
        }

        var seenLogs = Set(logFiles.map { $0.lowercased() })
        var effectiveLogs = logFiles
        for builtinLog in ["launcher.log", "crash.log"] {
            if !seenLogs.contains(builtinLog) && FileManager.default.fileExists(atPath: dataDir.appendingPathComponent(builtinLog).path) {
                seenLogs.insert(builtinLog)
                effectiveLogs.append(builtinLog)
            }
        }

        for rel in effectiveLogs {
            guard let url = try? ManifestLoader.resolveSafePath(baseDir: dataDir, relPath: rel, fieldName: "problemReport.logFiles"),
                  let content = tailFile(url, maxLines: maxLines) else { continue }
            lines.append("")
            lines.append("== \(rel) ==")
            lines.append(content.isEmpty ? "Empty" : content)
        }

        let raw = lines.joined(separator: "\n") + "\n"
        return redact(
            raw,
            home: homeDir.path,
            gameDir: gameDir?.path ?? "",
            dataDir: dataDir.path,
            extraSecrets: allSecrets,
            customPatterns: customPatterns
        )
    }

    public static func write(_ text: String, to destURL: URL) throws {
        try FileManager.default.createDirectory(at: destURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try text.write(to: destURL, atomically: true, encoding: .utf8)
    }
}

public final class LauncherLogger {
    public static let defaultMaxBytes: UInt64 = 512 * 1024
    private let lock = NSLock()
    public let dataDir: URL
    private let homeDir: URL
    private let maxBytes: UInt64
    private let customPatterns: [String]
    private var gameDir: URL?
    private var extraSecrets: [String]

    public var logURL: URL { dataDir.appendingPathComponent("launcher.log") }
    public var crashLogURL: URL { dataDir.appendingPathComponent("crash.log") }

    public init(
        dataDir: URL,
        gameDir: URL? = nil,
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        extraSecrets: [String] = [],
        customPatterns: [String] = [],
        maxBytes: UInt64 = defaultMaxBytes
    ) {
        self.dataDir = dataDir.standardizedFileURL.resolvingSymlinksInPath()
        self.gameDir = gameDir
        self.homeDir = homeDir
        self.extraSecrets = extraSecrets
        self.customPatterns = customPatterns
        self.maxBytes = max(1024, maxBytes)
    }

    public func setContext(gameDir: URL?, extraSecrets: [String]? = nil) {
        lock.lock()
        self.gameDir = gameDir
        if let extraSecrets { self.extraSecrets = extraSecrets }
        lock.unlock()
    }

    public func info(_ message: String) { log("INFO", message) }
    public func warn(_ message: String) { log("WARN", message) }
    public func error(_ message: String) { log("ERROR", message) }

    public func log(_ level: String, _ message: String) {
        writeEntry(to: logURL, level: level, message: message)
    }

    public func logCrash(context: String, detail: String) {
        let body = context.isEmpty ? detail : "\(context)\n\(detail)"
        writeEntry(to: crashLogURL, level: "FATAL", message: body)
        let first = detail.split(whereSeparator: { $0 == "\r" || $0 == "\n" }).first.map(String.init) ?? ""
        writeEntry(to: logURL, level: "ERROR", message: "Unhandled crash (\(context.isEmpty ? "unknown" : context)): \(first)")
    }

    private func writeEntry(to url: URL, level: String, message: String) {
        lock.lock()
        defer { lock.unlock() }
        let fm = FileManager.default
        try? fm.createDirectory(at: dataDir, withIntermediateDirectories: true)
        rotateIfNeeded(url)
        let mergedSecrets = extraSecrets + ProblemReportGenerator.collectEnvSecrets()
        let redacted = ProblemReportGenerator.redact(
            message,
            home: homeDir.path,
            gameDir: gameDir?.path ?? "",
            dataDir: dataDir.path,
            extraSecrets: mergedSecrets,
            customPatterns: customPatterns
        )
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        let ts = fmt.string(from: Date())
        let trimmed = redacted.trimmingCharacters(in: .newlines)
        let line = "\(ts) [\(level.uppercased())] \(trimmed)\n"
        guard let data = line.data(using: .utf8) else { return }
        if fm.fileExists(atPath: url.path), let fh = try? FileHandle(forWritingTo: url) {
            defer { try? fh.close() }
            _ = try? fh.seekToEnd()
            try? fh.write(contentsOf: data)
        } else {
            try? data.write(to: url, options: .atomic)
        }
    }

    private func rotateIfNeeded(_ url: URL) {
        let fm = FileManager.default
        guard let attrs = try? fm.attributesOfItem(atPath: url.path),
              let size = (attrs[.size] as? NSNumber)?.uint64Value,
              size >= maxBytes else {
            return
        }
        let backup = URL(fileURLWithPath: url.path + ".1")
        if fm.fileExists(atPath: backup.path) { try? fm.removeItem(at: backup) }
        try? fm.moveItem(at: url, to: backup)
    }
}
