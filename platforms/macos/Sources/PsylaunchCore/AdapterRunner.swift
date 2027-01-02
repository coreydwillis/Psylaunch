import Foundation
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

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
    public let secretEnv: [String: String]

    public init(
        executable: String,
        args: [String],
        cwd: String,
        env: [String: String],
        preflightWarnings: [String],
        secretEnv: [String: String] = [:]
    ) {
        self.executable = executable
        self.args = args
        self.cwd = cwd
        self.env = env
        self.preflightWarnings = preflightWarnings
        self.secretEnv = secretEnv
    }
}

public final class PrepareCancelHandle {
    private let lock = NSLock()
    private var cancelled = false
    private var activeProcess: Process? = nil

    public init() {}

    public var isCancelled: Bool {
        lock.lock()
        defer { lock.unlock() }
        return cancelled
    }

    public func attach(process: Process?) {
        let shouldKill: Bool
        lock.lock()
        activeProcess = process
        shouldKill = cancelled
        lock.unlock()
        if shouldKill, let proc = process, proc.isRunning {
            proc.terminate()
        }
    }

    public func cancel() {
        let proc: Process?
        lock.lock()
        cancelled = true
        proc = activeProcess
        lock.unlock()
        if let proc, proc.isRunning {
            let pid = proc.processIdentifier
            proc.terminate()
            DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(250)) {
                if proc.isRunning && pid > 0 {
                    _ = kill(pid, SIGKILL)
                }
            }
        }
    }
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
            if first.hasPrefix("/") {
                proc.executableURL = URL(fileURLWithPath: first)
            } else {
                proc.executableURL = manifestDir.appendingPathComponent(first).standardizedFileURL
            }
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

        let lock = NSLock()
        let group = DispatchGroup()
        var stdoutData = Data()
        var stderrData = Data()
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            let data = stdoutPipe.fileHandleForReading.readDataToEndOfFile()
            lock.lock()
            stdoutData = data
            lock.unlock()
            group.leave()
        }
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            let data = stderrPipe.fileHandleForReading.readDataToEndOfFile()
            lock.lock()
            stderrData = data
            lock.unlock()
            group.leave()
        }

        try? stdinPipe.fileHandleForWriting.write(contentsOf: reqData)
        try? stdinPipe.fileHandleForWriting.close()

        var timedOut = false
        var forceKill: DispatchWorkItem? = nil
        let killer = DispatchWorkItem {
            let pid = proc.processIdentifier
            lock.lock()
            timedOut = true
            lock.unlock()
            if proc.isRunning {
                proc.terminate()
                let item = DispatchWorkItem {
                    if proc.isRunning && pid > 0 {
                        _ = kill(pid, SIGKILL)
                    }
                }
                lock.lock()
                forceKill = item
                lock.unlock()
                DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(200), execute: item)
            }
        }
        DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(limitMs), execute: killer)
        proc.waitUntilExit()
        killer.cancel()

        lock.lock()
        let didTimeout = timedOut
        let pendingKill = forceKill
        lock.unlock()
        pendingKill?.cancel()

        if didTimeout {
            _ = group.wait(timeout: .now() + .milliseconds(500))
            throw AdapterError("Game adapter hook '\(hook)' timed out after \(limitMs)ms")
        }
        group.wait()

        lock.lock()
        let finalStdout = stdoutData
        let finalStderr = stderrData
        lock.unlock()

        let stderr = Self.redactText(String(decoding: finalStderr, as: UTF8.self), secrets: secrets)
        guard proc.terminationStatus == 0 else {
            throw AdapterError("Game adapter hook '\(hook)' exited with code \(proc.terminationStatus): \(stderr.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        guard let envelope = (try? JSONSerialization.jsonObject(with: finalStdout)) as? [String: Any] else {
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
        cancelHandle: PrepareCancelHandle? = nil,
        onProgress: ((Double, String, String) -> Void)? = nil
    ) throws -> AdapterResult {
        if cancelHandle?.isCancelled == true {
            return AdapterResult(ok: false, result: nil, errorCode: "canceled", errorMessage: "Preparation canceled", recoverable: true, stderr: "")
        }
        let limitMs = overrideTimeoutMs ?? timeoutMs
        let reqData = try buildRequestData(hook: "prepare_install", gameDir: gameDir, dataDir: dataDir, settings: settings, payload: payload)
        let (proc, stdinPipe, stdoutPipe, stderrPipe) = buildProcess(hook: "prepare_install")

        do {
            try proc.run()
        } catch {
            throw AdapterError("Failed to start game adapter for 'prepare_install': \(Self.redactText(error.localizedDescription, secrets: secrets))")
        }
        cancelHandle?.attach(process: proc)
        defer { cancelHandle?.attach(process: nil) }

        let lock = NSLock()
        let group = DispatchGroup()
        var stderrData = Data()
        group.enter()
        DispatchQueue.global(qos: .userInitiated).async {
            let data = stderrPipe.fileHandleForReading.readDataToEndOfFile()
            lock.lock()
            stderrData = data
            lock.unlock()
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
                if cancelHandle?.isCancelled == true {
                    if proc.isRunning { proc.terminate() }
                    return
                }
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
                            let step = Self.redactText((ev["step"] as? String) ?? "", secrets: secrets)
                            onProgress(frac, msg, step)
                        } else if kind == "done" {
                            lock.lock()
                            doneEvent = ev
                            lock.unlock()
                        }
                    } catch {
                        if cancelHandle?.isCancelled == true {
                            return
                        }
                        lock.lock()
                        parseError = error
                        lock.unlock()
                        if proc.isRunning { proc.terminate() }
                        return
                    }
                }
            }
        }

        try? stdinPipe.fileHandleForWriting.write(contentsOf: reqData)
        try? stdinPipe.fileHandleForWriting.close()

        var timedOut = false
        var forceKill: DispatchWorkItem? = nil
        let killer = DispatchWorkItem {
            let pid = proc.processIdentifier
            lock.lock()
            timedOut = true
            lock.unlock()
            if proc.isRunning {
                proc.terminate()
                let item = DispatchWorkItem {
                    if proc.isRunning && pid > 0 {
                        _ = kill(pid, SIGKILL)
                    }
                }
                lock.lock()
                forceKill = item
                lock.unlock()
                DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(200), execute: item)
            }
        }
        DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + .milliseconds(limitMs), execute: killer)
        proc.waitUntilExit()
        killer.cancel()

        lock.lock()
        let didTimeout = timedOut
        let pendingKill = forceKill
        lock.unlock()
        pendingKill?.cancel()

        if didTimeout {
            _ = group.wait(timeout: .now() + .milliseconds(500))
            throw AdapterError("Game adapter hook 'prepare_install' timed out after \(limitMs)ms")
        }
        group.wait()

        lock.lock()
        let finalParseError = parseError
        let finalDoneEvent = doneEvent
        let finalStderr = stderrData
        lock.unlock()

        let stderr = Self.redactText(String(decoding: finalStderr, as: UTF8.self), secrets: secrets)
        if cancelHandle?.isCancelled == true {
            return AdapterResult(ok: false, result: nil, errorCode: "canceled", errorMessage: "Preparation canceled", recoverable: true, stderr: stderr)
        }
        if let finalParseError {
            throw AdapterError("prepare_install emitted invalid NDJSON: \(Self.redactText(finalParseError.localizedDescription, secrets: secrets))")
        }
        guard proc.terminationStatus == 0 else {
            throw AdapterError("prepare_install exited with code \(proc.terminationStatus): \(stderr.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        guard let finalDoneEvent else {
            throw AdapterError("prepare_install ended without a terminal 'done' event")
        }
        return try Self.parseEnvelope(finalDoneEvent, secrets: secrets, stderr: stderr)
    }

    private static func parseEnvelope(_ envelope: [String: Any], secrets: [String], stderr: String) throws -> AdapterResult {
        guard JsonValues.asInt(envelope["protocolVersion"]) == protocolVersion else {
            throw AdapterError("Unsupported adapter protocolVersion")
        }
        guard let ok = JsonValues.asBool(envelope["ok"]) else {
            throw AdapterError("Adapter response 'ok' field must be a boolean")
        }
        if ok {
            var res = (envelope["result"] as? [String: Any]) ?? [:]
            if let warns = res["preflightWarnings"] as? [Any] {
                res["preflightWarnings"] = warns.map { redactText(String(describing: $0), secrets: secrets) }
            }
            return AdapterResult(
                ok: true,
                result: res,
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
