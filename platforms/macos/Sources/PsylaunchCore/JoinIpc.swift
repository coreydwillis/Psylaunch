import Foundation
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

public enum JoinIpc {
    public static let discordOpHandshake: UInt32 = 0
    public static let discordOpFrame: UInt32 = 1
    public static let discordOpClose: UInt32 = 2
    public static let discordOpPing: UInt32 = 3
    public static let discordOpPong: UInt32 = 4
    public static let discordMaxFrameBytes = 65536

    public static func buildJoinSessionPayload(
        invite: PsyNetInvite,
        gameId: String = "demo",
        protocolVersion: Int = 1,
        now: Date = Date()
    ) -> [String: Any] {
        let pv = max(1, protocolVersion)
        var room: [String: Any] = ["code": invite.code]
        if let fp = invite.fingerprint, !fp.isEmpty {
            room["fingerprint"] = fp
        }
        let fmt = ISO8601DateFormatter()
        fmt.timeZone = TimeZone(secondsFromGMT: 0)
        fmt.formatOptions = [.withInternetDateTime]
        return [
            "schemaVersion": 1,
            "gameId": gameId,
            "protocolVersion": pv,
            "role": "join",
            "server": [
                "host": invite.host,
                "port": invite.port
            ],
            "room": room,
            "createdAtUtc": fmt.string(from: now)
        ]
    }

    public static func buildJoinLaunchInvite(_ invite: PsyNetInvite) -> [String: Any] {
        var out: [String: Any] = [
            "code": invite.code,
            "host": invite.host,
            "port": invite.port,
            "server": invite.server
        ]
        if let fp = invite.fingerprint, !fp.isEmpty {
            out["fingerprint"] = fp
        }
        if let scheme = invite.scheme, !scheme.isEmpty {
            out["scheme"] = scheme
        }
        return out
    }

    public static func inviteUsesCustomServer(_ invite: PsyNetInvite, configured: PsyNetEndpoint?) -> Bool {
        guard let ep = configured else { return true }
        return invite.host.lowercased() != ep.host.lowercased() || invite.port != ep.port
    }

    public static func extractInviteArg(_ argv: [String], allowedSchemes: [String]? = nil) -> PsyNetInvite? {
        var i = 0
        while i < argv.count {
            let arg = argv[i]
            if arg == "--join", i + 1 < argv.count {
                return PsyNetClient.parseInvite(argv[i + 1], allowedSchemes: allowedSchemes)
            }
            if arg.hasPrefix("--join=") {
                let val = String(arg.dropFirst("--join=".count))
                return PsyNetClient.parseInvite(val, allowedSchemes: allowedSchemes)
            }
            if arg.contains("://"), let parsed = PsyNetClient.parseInvite(arg, allowedSchemes: allowedSchemes) {
                return parsed
            }
            i += 1
        }
        return nil
    }

    public static func encodeDiscordFrame(opcode: UInt32, payload: [String: Any]) throws -> Data {
        let body = try JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys])
        if body.count > discordMaxFrameBytes {
            throw NSError(domain: "JoinIpc", code: 1, userInfo: [NSLocalizedDescriptionKey: "Discord IPC frame exceeds 65536 bytes"])
        }
        var out = Data(capacity: 8 + body.count)
        var opLE = opcode.littleEndian
        var lenLE = UInt32(body.count).littleEndian
        withUnsafeBytes(of: &opLE) { out.append(contentsOf: $0) }
        withUnsafeBytes(of: &lenLE) { out.append(contentsOf: $0) }
        out.append(body)
        return out
    }

    public static func decodeDiscordFrame(_ data: Data) -> (opcode: UInt32, payload: [String: Any], consumed: Int)? {
        guard data.count >= 8 else { return nil }
        let opcode = data.withUnsafeBytes { ptr -> UInt32 in
            UInt32(littleEndian: ptr.loadUnaligned(fromByteOffset: 0, as: UInt32.self))
        }
        let length = Int(data.withUnsafeBytes { ptr -> UInt32 in
            UInt32(littleEndian: ptr.loadUnaligned(fromByteOffset: 4, as: UInt32.self))
        })
        guard length <= discordMaxFrameBytes, data.count >= 8 + length else { return nil }
        let body = data.subdata(in: 8..<(8 + length))
        guard let obj = try? JSONSerialization.jsonObject(with: body) as? [String: Any] else { return nil }
        return (opcode, obj, 8 + length)
    }

    public static func parseDiscordActivityJoin(_ payload: [String: Any], allowedSchemes: [String]? = nil) -> PsyNetInvite? {
        guard (payload["cmd"] as? String) == "DISPATCH",
              (payload["evt"] as? String) == "ACTIVITY_JOIN",
              let data = payload["data"] as? [String: Any],
              let secret = data["secret"] as? String else {
            return nil
        }
        return PsyNetClient.parseInvite(secret, allowedSchemes: allowedSchemes)
    }

    public static func candidateDiscordIpcPaths(env: [String: String]? = nil) -> [String] {
        let envMap = env ?? ProcessInfo.processInfo.environment
        var dirs: [String] = []
        for key in ["XDG_RUNTIME_DIR", "TMPDIR", "TMP", "TEMP"] {
            if let val = envMap[key]?.trimmingCharacters(in: .whitespacesAndNewlines), !val.isEmpty, !dirs.contains(val) {
                dirs.append(val)
            }
        }
        if !dirs.contains("/tmp") {
            dirs.append("/tmp")
        }
        var paths: [String] = []
        for d in dirs {
            let base = URL(fileURLWithPath: d)
            for idx in 0..<10 {
                paths.append(base.appendingPathComponent("discord-ipc-\(idx)").path)
            }
        }
        return paths
    }
}

public final class DiscordJoinListener {
    private let appId: String
    private let allowedSchemes: [String]?
    private let ipcPaths: [String]?
    private let onInvite: (PsyNetInvite) -> Void
    private let lock = NSLock()
    private var stopRequested = false
    private var running = false

    public init(
        appId: String,
        allowedSchemes: [String]? = nil,
        ipcPaths: [String]? = nil,
        onInvite: @escaping (PsyNetInvite) -> Void
    ) {
        self.appId = appId.trimmingCharacters(in: .whitespacesAndNewlines)
        self.allowedSchemes = allowedSchemes
        self.ipcPaths = ipcPaths
        self.onInvite = onInvite
    }

    public func start() {
        guard !appId.isEmpty, appId.allSatisfy({ $0.isNumber }) else { return }
        lock.lock()
        if running {
            lock.unlock()
            return
        }
        stopRequested = false
        running = true
        lock.unlock()

        DispatchQueue.global(qos: .utility).async { [weak self] in
            self?.runLoop()
        }
    }

    public func stop() {
        lock.lock()
        stopRequested = true
        running = false
        lock.unlock()
    }

    private func isStopped() -> Bool {
        lock.lock()
        let val = stopRequested
        lock.unlock()
        return val
    }

    private func runLoop() {
        while !isStopped() {
            let paths = ipcPaths ?? JoinIpc.candidateDiscordIpcPaths()
            var connected = false
            for path in paths {
                if isStopped() { return }
                if !FileManager.default.fileExists(atPath: path) { continue }
                if serveSocket(path: path) {
                    connected = true
                    break
                }
            }
            Thread.sleep(forTimeInterval: connected ? 1.0 : 2.0)
        }
    }

    private func serveSocket(path: String) -> Bool {
        #if canImport(Darwin)
        let sockType = SOCK_STREAM
        #else
        let sockType = Int32(SOCK_STREAM.rawValue)
        #endif
        let fd = socket(AF_UNIX, sockType, 0)
        guard fd >= 0 else { return false }
        defer { close(fd) }

        var tv = timeval(tv_sec: 1, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

        var addr = sockaddr_un()
        #if canImport(Darwin)
        addr.sun_len = UInt8(MemoryLayout<sockaddr_un>.size)
        #endif
        addr.sun_family = sa_family_t(AF_UNIX)
        let pathBytes = Array(path.utf8)
        let maxSunPath = MemoryLayout.size(ofValue: addr.sun_path)
        guard pathBytes.count < maxSunPath else { return false }
        withUnsafeMutableBytes(of: &addr.sun_path) { rawPtr in
            for i in 0..<pathBytes.count {
                rawPtr[i] = pathBytes[i]
            }
            rawPtr[pathBytes.count] = 0
        }

        let connRes = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                connect(fd, sa, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard connRes == 0 else { return false }

        guard let handshake = try? JoinIpc.encodeDiscordFrame(opcode: JoinIpc.discordOpHandshake, payload: ["v": 1, "client_id": appId]) else {
            return false
        }
        guard sendAll(fd: fd, data: handshake) else { return false }

        var buf = Data()
        var chunk = [UInt8](repeating: 0, count: 4096)
        var subscribed = false

        while !isStopped() {
            let n = recv(fd, &chunk, chunk.count, 0)
            if n < 0 {
                if errno == EAGAIN || errno == EWOULDBLOCK || errno == EINTR {
                    continue
                }
                return true
            }
            if n == 0 {
                return true
            }
            buf.append(chunk, count: n)
            while let decoded = JoinIpc.decodeDiscordFrame(buf) {
                buf.removeFirst(decoded.consumed)
                if decoded.opcode == JoinIpc.discordOpClose {
                    return true
                }
                if decoded.opcode == JoinIpc.discordOpPing {
                    if let pong = try? JoinIpc.encodeDiscordFrame(opcode: JoinIpc.discordOpPong, payload: decoded.payload) {
                        if !sendAll(fd: fd, data: pong) { return true }
                    }
                    continue
                }
                if decoded.opcode == JoinIpc.discordOpFrame {
                    if !subscribed,
                       (decoded.payload["cmd"] as? String) == "DISPATCH",
                       (decoded.payload["evt"] as? String) == "READY" {
                        subscribed = true
                        if let sub = try? JoinIpc.encodeDiscordFrame(
                            opcode: JoinIpc.discordOpFrame,
                            payload: ["cmd": "SUBSCRIBE", "evt": "ACTIVITY_JOIN", "args": [String: Any](), "nonce": UUID().uuidString]
                        ) {
                            if !sendAll(fd: fd, data: sub) { return true }
                        }
                    }
                    if let invite = JoinIpc.parseDiscordActivityJoin(decoded.payload, allowedSchemes: allowedSchemes) {
                        onInvite(invite)
                    }
                }
            }
        }
        return true
    }

    private func sendAll(fd: Int32, data: Data) -> Bool {
        return data.withUnsafeBytes { ptr -> Bool in
            guard let base = ptr.baseAddress else { return false }
            var sent = 0
            while sent < data.count {
                let n = send(fd, base.advanced(by: sent), data.count - sent, 0)
                if n > 0 {
                    sent += n
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    return false
                }
            }
            return true
        }
    }
}
