import Foundation

public struct AdapterError: Error, LocalizedError, Equatable {
    public let message: String
    public init(_ message: String) { self.message = message }
    public var errorDescription: String? { message }
}

public struct AdapterResult {
    public let ok: Bool
    public let result: [String: Any]?
    public let errorCode: String?
    public let errorMessage: String?
    public let recoverable: Bool
    public let stderr: String
}

public struct LaunchPlan: Equatable {
    public let executable: String
    public let args: [String]
    public let cwd: String
    public let env: [String: String]
    public let preflightWarnings: [String]
}

public final class GameAdapterRunner {
    public static let protocolVersion = 1
    public let command: [String]
    public let manifestDir: URL
    public let platform: String
    public let environment: String
    public let timeoutMs: Int

    public init(command: [String], manifestDir: URL, platform: String = "macos", environment: String = "native", timeoutMs: Int = 15000) throws {
        guard !command.isEmpty else {
            throw AdapterError("Adapter command must be non-empty")
        }
        self.command = command
        self.manifestDir = manifestDir.standardizedFileURL.resolvingSymlinksInPath()
        self.platform = platform
        self.environment = environment
        self.timeoutMs = timeoutMs
    }

    public static func redactText(_ text: String, secrets: [String]) -> String {
        var out = text
        for secret in secrets where !secret.isEmpty {
            out = out.replacingOccurrences(of: secret, with: "[REDACTED]")
        }
        return out
    }

    private func buildProcess(hook: String) -> (Process, Pipe, Pipe, Pipe) {
        let proc = Process()
        let first = command[0]
        if first.contains("/") {
            proc.executableURL = URL(fileURLWithPath: first)
            proc.arguments = Array(command.dropFirst()) + ["--json", hook]
        } else {
            proc.executableURL = URL(fileURLWithPath: "/usr/bin/env")
            proc.arguments = command + ["--json", hook]
        }
        proc.currentDirectoryURL = manifestDir
        let stdinPipe = Pipe()
        let stdoutPipe = Pipe()
        let stderrPipe = Pipe()
        proc.standardInput = stdinPipe
        proc.standardOutput = stdoutPipe
        proc.standardError = stderrPipe
        return (proc, stdinPipe, stdoutPipe, stderrPipe)
    }

    private func buildRequestData(hook: String, gameDir: String?, dataDir: String, settings: [String: Any], payload: [String: Any]) throws -> Data {
        let req: [String: Any] = [
            "protocolVersion": Self.protocolVersion,
            "hook": hook,
            "platform": platform,
            "environment": environment,
            "gameDir": gameDir ?? NSNull(),
            "dataDir": dataDir,
            "settings": settings,
            "payload": payload,
        ]
        return try JSONSerialization.data(withJSONObject: req)
    }

    public func invoke(
        hook: String,
        gameDir: String? = nil,
        dataDir: String = "",
        settings: [String: Any] = [:],
        payload: [String: Any] = [:],
        secrets: [String] = [],
        timeoutMs overrideTimeoutMs: Int? = nil
    ) throws -> AdapterResult {
        let limitMs = overrideTimeoutMs ?? timeoutMs
        let reqData = try buildRequestData(hook: hook, gameDir: gameDir, dataDir: dataDir, settings: settings, payload: payload)
        let (proc, stdinPipe, stdoutPipe, stderrPipe) = buildProcess(hook: hook)

        do {
            try proc.run()
        } catch {
            throw AdapterError("Failed to start game adapter for '\(hook)': \(Self.redactText(error.localizedDescription, secrets: secrets))")
        }

        let group = DispatchGroup()
        var stdoutData = Data()
        var stderrData = Data()
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            stdoutData = stdoutPipe.fileHandleForReading.readDataToEndOfFile()
            group.leave()
        }
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            stderrData = stderrPipe.fileHandleForReading.readDataToEndOfFile()
            group.leave()
        }

        try? stdinPipe.fileHandleForWriting.write(contentsOf: reqData)
        try? stdinPipe.fileHandleForWriting.close()

        let lock = NSLock()
        var timedOut = false
        let killer = DispatchWorkItem {
            lock.lock()
            timedOut = true
            lock.unlock()
            if proc.isRunning { proc.terminate() }
        }
        DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(limitMs), execute: killer)
        proc.waitUntilExit()
        killer.cancel()
        group.wait()

        lock.lock()
        let didTimeout = timedOut
        lock.unlock()
        if didTimeout {
            throw AdapterError("Game adapter hook '\(hook)' timed out after \(limitMs)ms")
        }

        let stderr = Self.redactText(String(decoding: stderrData, as: UTF8.self), secrets: secrets)
        guard proc.terminationStatus == 0 else {
            throw AdapterError("Game adapter hook '\(hook)' exited with code \(proc.terminationStatus): \(stderr.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        guard let envelope = (try? JSONSerialization.jsonObject(with: stdoutData)) as? [String: Any] else {
            throw AdapterError("Game adapter hook '\(hook)' returned invalid JSON")
        }
        return try Self.parseEnvelope(envelope, secrets: secrets, stderr: stderr)
    }

    public func streamPrepareInstall(
        gameDir: String? = nil,
        dataDir: String = "",
        settings: [String: Any] = [:],
        payload: [String: Any] = [:],
        secrets: [String] = [],
        timeoutMs overrideTimeoutMs: Int? = nil,
        onProgress: ((Double, String, String) -> Void)? = nil
    ) throws -> AdapterResult {
        let limitMs = overrideTimeoutMs ?? timeoutMs
        let reqData = try buildRequestData(hook: "prepare_install", gameDir: gameDir, dataDir: dataDir, settings: settings, payload: payload)
        let (proc, stdinPipe, stdoutPipe, stderrPipe) = buildProcess(hook: "prepare_install")

        do {
            try proc.run()
        } catch {
            throw AdapterError("Failed to start game adapter for 'prepare_install': \(Self.redactText(error.localizedDescription, secrets: secrets))")
        }

        let group = DispatchGroup()
        var stderrData = Data()
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            stderrData = stderrPipe.fileHandleForReading.readDataToEndOfFile()
            group.leave()
        }

        var doneEvent: [String: Any]? = nil
        var parseError: Error? = nil
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            defer { group.leave() }
            var buffer = Data()
            let reader = stdoutPipe.fileHandleForReading
            while true {
                let chunk = reader.availableData
                if chunk.isEmpty { break }
                buffer.append(chunk)
                while let nl = buffer.firstIndex(of: 0x0A) {
                    let lineData = buffer[..<nl]
                    buffer.removeSubrange(...nl)
                    let line = String(decoding: lineData, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                    if line.isEmpty { continue }
                    do {
                        guard let ev = try JSONSerialization.jsonObject(with: Data(line.utf8)) as? [String: Any] else {
                            throw AdapterError("prepare_install emitted non-object NDJSON")
                        }
                        let kind = ev["event"] as? String
                        if kind == "progress", let onProgress {
                            let frac = JsonValues.asNumber(ev["fraction"]) ?? 0.0
                            let msg = Self.redactText((ev["message"] as? String) ?? "", secrets: secrets)
                            let step = (ev["step"] as? String) ?? ""
                            onProgress(frac, msg, step)
                        } else if kind == "done" {
                            doneEvent = ev
                        }
                    } catch {
                        parseError = error
                        if proc.isRunning { proc.terminate() }
                        return
                    }
                }
            }
        }

        try? stdinPipe.fileHandleForWriting.write(contentsOf: reqData)
        try? stdinPipe.fileHandleForWriting.close()

        let lock = NSLock()
        var timedOut = false
        let killer = DispatchWorkItem {
            lock.lock()
            timedOut = true
            lock.unlock()
            if proc.isRunning { proc.terminate() }
        }
        DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(limitMs), execute: killer)
        proc.waitUntilExit()
        killer.cancel()
        group.wait()

        lock.lock()
        let didTimeout = timedOut
        lock.unlock()
        if didTimeout {
            throw AdapterError("Game adapter hook 'prepare_install' timed out after \(limitMs)ms")
        }
        if let parseError {
            throw AdapterError("prepare_install emitted invalid NDJSON: \(parseError.localizedDescription)")
        }
        let stderr = Self.redactText(String(decoding: stderrData, as: UTF8.self), secrets: secrets)
        guard proc.terminationStatus == 0 else {
            throw AdapterError("prepare_install exited with code \(proc.terminationStatus): \(stderr.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        guard let doneEvent else {
            throw AdapterError("prepare_install ended without a terminal 'done' event")
        }
        return try Self.parseEnvelope(doneEvent, secrets: secrets, stderr: stderr)
    }

    private static func parseEnvelope(_ envelope: [String: Any], secrets: [String], stderr: String) throws -> AdapterResult {
        guard JsonValues.asInt(envelope["protocolVersion"]) == protocolVersion else {
            throw AdapterError("Unsupported adapter protocolVersion")
        }
        if JsonValues.asBool(envelope["ok"]) == true {
            return AdapterResult(
                ok: true,
                result: (envelope["result"] as? [String: Any]) ?? [:],
                errorCode: nil,
                errorMessage: nil,
                recoverable: true,
                stderr: stderr
            )
        }
        let err = envelope["error"] as? [String: Any]
        return AdapterResult(
            ok: false,
            result: nil,
            errorCode: (err?["code"] as? String) ?? "adapter_error",
            errorMessage: redactText((err?["fallbackMessage"] as? String) ?? "Adapter error", secrets: secrets),
            recoverable: JsonValues.asBool(err?["recoverable"]) ?? true,
            stderr: stderr
        )
    }
}
