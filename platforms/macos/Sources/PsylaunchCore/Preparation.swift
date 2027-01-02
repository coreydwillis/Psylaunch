import Foundation

public struct PreparationResult {
    public let ok: Bool
    public let canceled: Bool
    public let errorMessage: String
    public let result: [String: Any]
    public let logText: String
}

public struct PreparationCompletion {
    public let message: String
    public let validatedGameDir: URL?
    public let invalidGameDir: Bool
    public let refreshSettings: Bool
}

public final class PreparationCoordinator {
    public let dataDir: URL
    public let gameDir: URL?
    public let homeDir: URL
    public let customPatterns: [String]
    public let allowCancel: Bool
    private let cancelHandle = PrepareCancelHandle()
    private let lock = NSLock()
    private var logLines: [String] = []

    public init(
        dataDir: URL,
        gameDir: URL?,
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        customPatterns: [String] = [],
        allowCancel: Bool = true
    ) {
        self.dataDir = dataDir
        self.gameDir = gameDir
        self.homeDir = homeDir
        self.customPatterns = customPatterns
        self.allowCancel = allowCancel
    }

    public func cancel() {
        guard allowCancel else { return }
        cancelHandle.cancel()
    }

    public static func resolveCompletion(_ res: PreparationResult, manifest: ResolvedManifest) -> PreparationCompletion {
        let message = ((res.result["message"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let refreshSettings = JsonValues.asBool(res.result["refreshSettings"]) == true
        let primaryDir = (res.result["gameDir"] as? String) ?? ""
        let fallbackDir = (res.result["installedGameDir"] as? String) ?? ""
        let rawDir = !primaryDir.isEmpty ? primaryDir : fallbackDir
        var validated: URL? = nil
        var invalid = false
        if !rawDir.isEmpty {
            let hasControl = rawDir.unicodeScalars.contains { $0.value < 0x20 || $0.value == 0x7F }
            if hasControl {
                invalid = true
            } else {
                let cand = rawDir.trimmingCharacters(in: .whitespacesAndNewlines)
                if cand.isEmpty {
                    invalid = true
                } else {
                    var isDir: ObjCBool = false
                    if !FileManager.default.fileExists(atPath: cand, isDirectory: &isDir) || !isDir.boolValue {
                        invalid = true
                    } else if let resolved = GameInstaller.resolveChosenGameDir(URL(fileURLWithPath: cand), manifest: manifest) {
                        validated = resolved
                    } else {
                        invalid = true
                    }
                }
            }
        }
        return PreparationCompletion(
            message: message,
            validatedGameDir: validated,
            invalidGameDir: invalid,
            refreshSettings: refreshSettings
        )
    }

    public static func cleanupPartialOutputs(dataDir: URL) {
        let fm = FileManager.default
        let staging = dataDir.appendingPathComponent("prepare-staging", isDirectory: true)
        if fm.fileExists(atPath: staging.path) {
            try? fm.removeItem(at: staging)
        }
        if let entries = try? fm.contentsOfDirectory(at: dataDir, includingPropertiesForKeys: [.isRegularFileKey]) {
            for e in entries {
                let name = e.lastPathComponent
                if name.hasSuffix(".new") || name.hasSuffix(".tmp") || name.hasSuffix(".part") {
                    try? fm.removeItem(at: e)
                }
            }
        }
    }

    private func appendLog(_ line: String) {
        lock.lock()
        logLines.append(line)
        lock.unlock()
    }

    public func currentLog(extraSecrets: [String] = []) -> String {
        lock.lock()
        let raw = logLines.isEmpty ? "" : (logLines.joined(separator: "\n") + "\n")
        lock.unlock()
        let mergedSecrets = ProblemReportGenerator.collectEnvSecrets() + extraSecrets
        return ProblemReportGenerator.redact(
            raw,
            home: homeDir.path,
            gameDir: gameDir?.path ?? "",
            dataDir: dataDir.path,
            extraSecrets: mergedSecrets,
            customPatterns: customPatterns
        )
    }

    public func exportFailureLog(to destURL: URL, extraSecrets: [String] = []) throws {
        try ProblemReportGenerator.write(currentLog(extraSecrets: extraSecrets), to: destURL)
    }

    public func run(
        runner: GameAdapterRunner,
        settings: [String: Any] = [:],
        payload: [String: Any] = [:],
        secrets: [String] = [],
        timeoutMs: Int? = nil,
        onProgress: ((Double, String, String) -> Void)? = nil
    ) -> PreparationResult {
        lock.lock()
        logLines.removeAll()
        lock.unlock()

        do {
            let res = try runner.streamPrepareInstall(
                gameDir: gameDir?.path,
                dataDir: dataDir.path,
                settings: settings,
                payload: payload,
                secrets: secrets,
                timeoutMs: timeoutMs ?? 600_000,
                cancelHandle: cancelHandle,
                onProgress: { [weak self] frac, msg, step in
                    let pct = max(0, min(100, Int((frac * 100.0).rounded())))
                    self?.appendLog(step.isEmpty ? "[\(pct)%] \(msg)" : "[\(pct)%] \(step): \(msg)")
                    onProgress?(frac, msg, step)
                }
            )
            if !res.stderr.isEmpty {
                appendLog(res.stderr.trimmingCharacters(in: .whitespacesAndNewlines))
            }
            if !res.ok {
                let isCanceled = res.errorCode == "canceled" || cancelHandle.isCancelled
                Self.cleanupPartialOutputs(dataDir: dataDir)
                let msg = res.errorMessage ?? (isCanceled ? "Preparation canceled" : "Preparation failed")
                appendLog("\(isCanceled ? "CANCELED" : "FAILED"): \(msg)")
                return PreparationResult(ok: false, canceled: isCanceled, errorMessage: msg, result: [:], logText: currentLog(extraSecrets: secrets))
            }
            return PreparationResult(ok: true, canceled: false, errorMessage: "", result: res.result ?? [:], logText: currentLog(extraSecrets: secrets))
        } catch {
            Self.cleanupPartialOutputs(dataDir: dataDir)
            appendLog("ERROR: \(error.localizedDescription)")
            return PreparationResult(ok: false, canceled: cancelHandle.isCancelled, errorMessage: error.localizedDescription, result: [:], logText: currentLog(extraSecrets: secrets))
        }
    }

    private static func resolvePreLaunchState(manifest: ResolvedManifest, dataDir: URL, gameDir: URL?) -> (enabled: Bool, stampURL: URL?, fingerprint: String) {
        guard let recomp = manifest.capabilities["recomp"] as? [String: Any],
              JsonValues.asBool(recomp["enabled"]) == true,
              JsonValues.asBool(recomp["prepareBeforeLaunch"]) == true else {
            return (false, nil, "")
        }
        var entries: [[Any]] = []
        if let watch = recomp["watchFiles"] as? [String] {
            for rawRel in watch {
                let rel = rawRel.trimmingCharacters(in: .whitespacesAndNewlines)
                if rel.isEmpty { continue }
                var foundURL: URL? = nil
                for base in [gameDir, manifest.manifestDir].compactMap({ $0 }) {
                    if let cand = try? ManifestLoader.resolveSafePath(baseDir: base, relPath: rel, fieldName: "recomp.watchFiles"),
                       FileManager.default.fileExists(atPath: cand.path) {
                        foundURL = cand
                        break
                    }
                }
                if let foundURL,
                   let attrs = try? FileManager.default.attributesOfItem(atPath: foundURL.path) {
                    let size = (attrs[.size] as? NSNumber)?.int64Value ?? 0
                    let mtime = Int64((attrs[.modificationDate] as? Date)?.timeIntervalSince1970 ?? 0)
                    entries.append([rel, true, size, mtime])
                } else {
                    entries.append([rel, false, Int64(0), Int64(0)])
                }
            }
        }
        let fpObj: [String: Any] = ["version": manifest.productVersion, "watch": entries]
        let fpData = (try? JSONSerialization.data(withJSONObject: fpObj, options: [.sortedKeys])) ?? Data()
        let fpText = String(decoding: fpData, as: UTF8.self)
        var stampURL: URL? = nil
        if let stampRel = (recomp["stampFile"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !stampRel.isEmpty {
            stampURL = try? ManifestLoader.resolveSafePath(baseDir: dataDir, relPath: stampRel, fieldName: "recomp.stampFile")
        }
        return (true, stampURL, fpText)
    }

    public static func needsPreLaunchPrepare(manifest: ResolvedManifest, dataDir: URL, gameDir: URL?) -> Bool {
        let state = resolvePreLaunchState(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
        guard state.enabled else { return false }
        guard let stampURL = state.stampURL else { return true }
        guard let saved = try? String(contentsOf: stampURL, encoding: .utf8) else { return true }
        return saved.trimmingCharacters(in: .whitespacesAndNewlines) != state.fingerprint
    }

    public static func recordPreLaunchStamp(manifest: ResolvedManifest, dataDir: URL, gameDir: URL?) {
        let state = resolvePreLaunchState(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
        guard state.enabled, let stampURL = state.stampURL else { return }
        do {
            try FileManager.default.createDirectory(at: stampURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try (state.fingerprint + "\n").write(to: stampURL, atomically: true, encoding: .utf8)
        } catch {
            // Best-effort stamp update.
        }
    }
}
