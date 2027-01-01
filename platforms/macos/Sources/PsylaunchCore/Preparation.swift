import Foundation

public struct PreparationResult {
    public let ok: Bool
    public let canceled: Bool
    public let errorMessage: String
    public let result: [String: Any]
    public let logText: String
}

public final class PreparationCoordinator {
    public let dataDir: URL
    public let gameDir: URL?
    public let homeDir: URL
    public let customPatterns: [String]
    private let cancelHandle = PrepareCancelHandle()
    private let lock = NSLock()
    private var logLines: [String] = []

    public init(
        dataDir: URL,
        gameDir: URL?,
        homeDir: URL = FileManager.default.homeDirectoryForCurrentUser,
        customPatterns: [String] = []
    ) {
        self.dataDir = dataDir
        self.gameDir = gameDir
        self.homeDir = homeDir
        self.customPatterns = customPatterns
    }

    public func cancel() {
        cancelHandle.cancel()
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
}
