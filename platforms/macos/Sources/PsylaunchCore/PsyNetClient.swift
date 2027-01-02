import Foundation
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif

public struct PsyNetEndpoint: Equatable {
    public let host: String
    public let port: Int
    public let source: String
    public let isCustom: Bool

    public var formatted: String {
        return PsyNetClient.formatHostPort(host: host, port: port)
    }

    public init(host: String, port: Int, source: String, isCustom: Bool) {
        self.host = host
        self.port = port
        self.source = source
        self.isCustom = isCustom
    }
}

public struct PsyNetLobby: Equatable {
    public let code: String
    public let hostIp: String
    public let port: Int
    public let players: Int
    public let maxPlayers: Int
    public let mode: String
    public let level: String
    public let hostName: String
    public let hasPassword: Bool
    public let serverName: String
    public let version: Int
    public let pingMs: Int?
    public let isCompatible: Bool
    public let isLan: Bool

    public init(
        code: String,
        hostIp: String,
        port: Int,
        players: Int,
        maxPlayers: Int,
        mode: String,
        level: String,
        hostName: String,
        hasPassword: Bool,
        serverName: String,
        version: Int,
        pingMs: Int? = nil,
        isCompatible: Bool = true,
        isLan: Bool = false
    ) {
        self.code = code
        self.hostIp = hostIp
        self.port = port
        self.players = players
        self.maxPlayers = maxPlayers
        self.mode = mode
        self.level = level
        self.hostName = hostName
        self.hasPassword = hasPassword
        self.serverName = serverName
        self.version = version
        self.pingMs = pingMs
        self.isCompatible = isCompatible
        self.isLan = isLan
    }
}

public struct PsyNetListResult: Equatable {
    public let ok: Bool
    public let lobbies: [PsyNetLobby]
    public let expectedCount: Int
    public let errorCode: String?
    public let errorStringKey: String?
    public let minVersion: String?
    public let retried: Bool

    public init(
        ok: Bool,
        lobbies: [PsyNetLobby] = [],
        expectedCount: Int = 0,
        errorCode: String? = nil,
        errorStringKey: String? = nil,
        minVersion: String? = nil,
        retried: Bool = false
    ) {
        self.ok = ok
        self.lobbies = lobbies
        self.expectedCount = expectedCount
        self.errorCode = errorCode
        self.errorStringKey = errorStringKey
        self.minVersion = minVersion
        self.retried = retried
    }
}

public struct PsyNetPingResult: Equatable {
    public let ok: Bool
    public let latencyMs: Int
    public let publicRooms: Int
    public let totalRooms: Int
    public let serverName: String
    public let motd: String
    public let errorCode: String?
    public let errorStringKey: String?

    public init(
        ok: Bool,
        latencyMs: Int = 0,
        publicRooms: Int = 0,
        totalRooms: Int = 0,
        serverName: String = "",
        motd: String = "",
        errorCode: String? = nil,
        errorStringKey: String? = nil
    ) {
        self.ok = ok
        self.latencyMs = latencyMs
        self.publicRooms = publicRooms
        self.totalRooms = totalRooms
        self.serverName = serverName
        self.motd = motd
        self.errorCode = errorCode
        self.errorStringKey = errorStringKey
    }
}

public struct PsyNetLookupResult: Equatable {
    public let ok: Bool
    public let lobby: PsyNetLobby?
    public let roomGame: String
    public let latencyMs: Int
    public let errorCode: String?
    public let errorStringKey: String?
    public let minVersion: String?

    public init(
        ok: Bool,
        lobby: PsyNetLobby? = nil,
        roomGame: String = "",
        latencyMs: Int = 0,
        errorCode: String? = nil,
        errorStringKey: String? = nil,
        minVersion: String? = nil
    ) {
        self.ok = ok
        self.lobby = lobby
        self.roomGame = roomGame
        self.latencyMs = latencyMs
        self.errorCode = errorCode
        self.errorStringKey = errorStringKey
        self.minVersion = minVersion
    }
}

public struct UdpPortCheckResult: Equatable {
    public let available: Bool
    public let port: Int
    public let errorCode: String?
    public let detail: String

    public init(available: Bool, port: Int, errorCode: String? = nil, detail: String = "") {
        self.available = available
        self.port = port
        self.errorCode = errorCode
        self.detail = detail
    }
}

public struct HostProbeResult: Equatable {
    public let reachable: Bool
    public let statusCode: String
    public let latencyMs: Int
    public let responseHex: String
    public let detail: String

    public init(reachable: Bool, statusCode: String, latencyMs: Int = 0, responseHex: String = "", detail: String = "") {
        self.reachable = reachable
        self.statusCode = statusCode
        self.latencyMs = latencyMs
        self.responseHex = responseHex
        self.detail = detail
    }
}

public struct PsyNetInvite: Equatable {
    public let code: String
    public let host: String
    public let port: Int
    public let fingerprint: String?
    public let scheme: String?

    public var server: String {
        return PsyNetClient.formatHostPort(host: host, port: port)
    }

    public init(code: String, host: String, port: Int, fingerprint: String? = nil, scheme: String? = nil) {
        self.code = code
        self.host = host
        self.port = port
        self.fingerprint = fingerprint
        self.scheme = scheme
    }
}

public enum PsyNetPacket: Equatable {
    case listChallenge(token: String)
    case lobby(PsyNetLobby)
    case room(game: String, lobby: PsyNetLobby)
    case notFound(code: String)
    case pong(publicRooms: Int, totalRooms: Int, serverName: String, motd: String)
    case listEnd(count: Int)
    case unsupportedGame(game: String)
    case updateRequired(game: String, minVersion: String)
    case rateLimit
    case roomClosed
    case invalidRoom
    case blockedName
    case unknown(kind: String)
    case invalid
}

public enum PsyNetClient {
    public static let protocolPrefix = "PSYRELAY1"
    public static let defaultPort = 27779
    public static let maxPacketBytes = 512
    public static let maxInviteLength = 512
    public static let maxRooms = 64
    public static let serverFilename = "psynet.txt"

    private static let bidiScalars: Set<UInt32> = [
        0x061C, 0x200E, 0x200F,
        0x202A, 0x202B, 0x202C, 0x202D, 0x202E,
        0x2066, 0x2067, 0x2068, 0x2069
    ]

    public static func sanitizeText(_ value: String, maxLen: Int = 64) -> String {
        var out = ""
        out.reserveCapacity(min(value.count, maxLen))
        var count = 0
        for scalar in value.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F || bidiScalars.contains(scalar.value) {
                continue
            }
            out.unicodeScalars.append(scalar)
            count += 1
            if count >= maxLen {
                break
            }
        }
        return out.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func sanitizeUtf8Exact(_ value: String, maxBytes: Int) -> String? {
        let cleaned = sanitizeText(value, maxLen: maxBytes * 2)
        if cleaned.utf8.count > maxBytes {
            return nil
        }
        return cleaned
    }

    public static func formatHostPort(host: String, port: Int) -> String {
        if host.contains(":") && !host.hasPrefix("[") {
            return "[\(host)]:\(port)"
        }
        return "\(host):\(port)"
    }

    private static func matchesPattern(_ value: String, _ pattern: String) -> Bool {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return false }
        let range = NSRange(location: 0, length: value.utf16.count)
        return regex.firstMatch(in: value, options: [], range: range) != nil
    }

    private static func isValidHost(_ host: String) -> Bool {
        if host.isEmpty { return false }
        for scalar in host.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F { return false }
            if "/\\?#@ \t".unicodeScalars.contains(scalar) { return false }
        }
        if host.contains(":") {
            return matchesPattern(host, "^[0-9A-Fa-f:]{2,45}$")
        }
        return matchesPattern(host, "^[A-Za-z0-9.-]{1,253}$")
    }

    public static func parseHostPort(_ raw: String, defaultPort: Int = defaultPort) -> (String, Int)? {
        if raw.isEmpty || raw.count > 300 { return nil }
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return nil }
        for scalar in text.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F || CharacterSet.whitespacesAndNewlines.contains(scalar) {
                return nil
            }
        }

        var host = ""
        var port = defaultPort
        if text.hasPrefix("[") {
            guard let endIdx = text.firstIndex(of: "]"), endIdx > text.index(after: text.startIndex) else {
                return nil
            }
            host = String(text[text.index(after: text.startIndex)..<endIdx])
            let rest = String(text[text.index(after: endIdx)...])
            if !rest.isEmpty {
                guard rest.hasPrefix(":") else { return nil }
                let portStr = String(rest.dropFirst())
                guard !portStr.isEmpty, portStr.allSatisfy({ $0.isNumber }), let p = Int(portStr) else {
                    return nil
                }
                port = p
            }
        } else {
            let colonCount = text.filter { $0 == ":" }.count
            if colonCount == 1, let idx = text.firstIndex(of: ":") {
                host = String(text[..<idx])
                let portStr = String(text[text.index(after: idx)...])
                guard !portStr.isEmpty, portStr.allSatisfy({ $0.isNumber }), let p = Int(portStr) else {
                    return nil
                }
                port = p
            } else {
                host = text
                port = defaultPort
            }
        }

        guard isValidHost(host), port >= 1, port <= 65535 else { return nil }
        return (host, port)
    }

    private final class BoundedHttpsDelegate: NSObject, URLSessionDataDelegate {
        private let maxBytes = 4096
        private let sem = DispatchSemaphore(value: 0)
        private var buffer = Data()
        private var ok = false

        func waitResult(task: URLSessionDataTask, timeout: DispatchTime) -> String? {
            if sem.wait(timeout: timeout) == .timedOut {
                task.cancel()
                return nil
            }
            return ok ? String(data: buffer, encoding: .utf8) : nil
        }

        func urlSession(
            _ session: URLSession,
            task: URLSessionTask,
            willPerformHTTPRedirection response: HTTPURLResponse,
            newRequest request: URLRequest,
            completionHandler: @escaping (URLRequest?) -> Void
        ) {
            completionHandler(nil)
        }

        func urlSession(
            _ session: URLSession,
            dataTask: URLSessionDataTask,
            didReceive response: URLResponse,
            completionHandler: @escaping (URLSession.ResponseDisposition) -> Void
        ) {
            guard let http = response as? HTTPURLResponse,
                  (200..<300).contains(http.statusCode),
                  let finalUrl = http.url?.absoluteString,
                  finalUrl.hasPrefix("https://") else {
                completionHandler(.cancel)
                return
            }
            ok = true
            completionHandler(.allow)
        }

        func urlSession(_ session: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
            guard ok else { return }
            let remaining = maxBytes - buffer.count
            if remaining > 0 {
                buffer.append(data.prefix(remaining))
            }
            if buffer.count >= maxBytes {
                dataTask.cancel()
            }
        }

        func urlSession(_ session: URLSession, task: URLSessionTask, didCompleteWithError error: Error?) {
            if let nsErr = error as NSError?, nsErr.domain == NSURLErrorDomain, nsErr.code == NSURLErrorCancelled, ok, buffer.count >= maxBytes {
                // Deliberately cancelled after reaching the 4096-byte cap.
            } else if error != nil {
                ok = false
            }
            sem.signal()
        }
    }

    private static func defaultHttpsFetch(_ urlStr: String) -> String? {
        guard urlStr.hasPrefix("https://"), let url = URL(string: urlStr) else { return nil }
        var req = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 2.0)
        req.setValue("Psylaunch", forHTTPHeaderField: "User-Agent")
        let delegate = BoundedHttpsDelegate()
        let session = URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        let task = session.dataTask(with: req)
        task.resume()
        return delegate.waitResult(task: task, timeout: .now() + 2.5)
    }

    private static func parseServerListText(_ text: String) -> (String, Int)? {
        for line in text.components(separatedBy: .newlines) {
            let stripped = line.trimmingCharacters(in: .whitespacesAndNewlines)
            if stripped.isEmpty || stripped.hasPrefix("#") { continue }
            return parseHostPort(stripped)
        }
        return nil
    }

    public static func discoverServer(
        capabilities: [String: Any]?,
        dataDir: URL? = nil,
        env: [String: String]? = nil,
        fetchUrl: ((String) -> String?)? = nil,
        serverOverride: String? = nil
    ) -> PsyNetEndpoint? {
        guard let mp = capabilities?["multiplayer"] as? [String: Any],
              (mp["enabled"] as? Bool) == true else {
            return nil
        }
        let defaultRaw = (mp["defaultServer"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let defaultParsed = defaultRaw.isEmpty ? nil : parseHostPort(defaultRaw)

        let envMap = env ?? ProcessInfo.processInfo.environment
        let envVar = (mp["serverEnvVar"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if !envVar.isEmpty, let envVal = envMap[envVar]?.trimmingCharacters(in: .whitespacesAndNewlines), !envVal.isEmpty {
            if let parsed = parseHostPort(envVal) {
                let isCustom = defaultParsed == nil || parsed.0 != defaultParsed!.0 || parsed.1 != defaultParsed!.1
                return PsyNetEndpoint(host: parsed.0, port: parsed.1, source: "env", isCustom: isCustom)
            }
        }

        let overrideRaw = (serverOverride ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if !overrideRaw.isEmpty, let parsed = parseHostPort(overrideRaw) {
            let isCustom = defaultParsed == nil || parsed.0 != defaultParsed!.0 || parsed.1 != defaultParsed!.1
            return PsyNetEndpoint(host: parsed.0, port: parsed.1, source: "override", isCustom: isCustom)
        }

        if let dir = dataDir {
            let fileURL = dir.appendingPathComponent(serverFilename)
            if let attrs = try? FileManager.default.attributesOfItem(atPath: fileURL.path),
               let size = attrs[.size] as? NSNumber, size.intValue <= 4096,
               let content = try? String(contentsOf: fileURL, encoding: .utf8),
               let parsed = parseServerListText(content) {
                let isCustom = defaultParsed == nil || parsed.0 != defaultParsed!.0 || parsed.1 != defaultParsed!.1
                return PsyNetEndpoint(host: parsed.0, port: parsed.1, source: "file", isCustom: isCustom)
            }
        }

        let listUrl = (mp["serverListUrl"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if listUrl.hasPrefix("https://") {
            let fetcher = fetchUrl ?? defaultHttpsFetch
            if let body = fetcher(listUrl), let parsed = parseServerListText(body) {
                let isCustom = defaultParsed == nil || parsed.0 != defaultParsed!.0 || parsed.1 != defaultParsed!.1
                return PsyNetEndpoint(host: parsed.0, port: parsed.1, source: "url", isCustom: isCustom)
            }
        }

        if let dp = defaultParsed {
            return PsyNetEndpoint(host: dp.0, port: dp.1, source: "default", isCustom: false)
        }
        return nil
    }

    public static func parseInvite(
        _ raw: String,
        defaultPort: Int = defaultPort,
        allowedSchemes: [String]? = nil
    ) -> PsyNetInvite? {
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty || text.count > maxInviteLength { return nil }
        for scalar in text.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F { return nil }
        }

        if let schemeRange = text.range(of: "://") {
            let scheme = String(text[..<schemeRange.lowerBound]).lowercased()
            guard matchesPattern(scheme, "^[a-z][a-z0-9+.-]{0,31}$") else { return nil }
            if let allowed = allowedSchemes {
                let lowerAllowed = Set(allowed.map { $0.lowercased() })
                if !lowerAllowed.contains(scheme) { return nil }
            }
            var rest = String(text[schemeRange.upperBound...])
            var fingerprint: String? = nil
            if let hashIdx = rest.firstIndex(of: "#") {
                let fp = String(rest[rest.index(after: hashIdx)...])
                guard !fp.isEmpty, matchesPattern(fp, "^[A-Za-z0-9:_-]{1,128}$") else { return nil }
                fingerprint = fp
                rest = String(rest[..<hashIdx])
            }
            guard let slashIdx = rest.firstIndex(of: "/") else { return nil }
            let authority = String(rest[..<slashIdx])
            let code = String(rest[rest.index(after: slashIdx)...]).trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            guard !code.isEmpty, !code.contains("/"), matchesPattern(code, "^[A-Za-z0-9_-]{1,32}$") else {
                return nil
            }
            guard let hp = parseHostPort(authority, defaultPort: defaultPort) else { return nil }
            return PsyNetInvite(code: code, host: hp.0, port: hp.1, fingerprint: fingerprint, scheme: scheme)
        }

        if let atIdx = text.firstIndex(of: "@") {
            let code = String(text[..<atIdx])
            var authority = String(text[text.index(after: atIdx)...])
            var fingerprint: String? = nil
            if let hashIdx = authority.firstIndex(of: "#") {
                let fp = String(authority[authority.index(after: hashIdx)...])
                guard !fp.isEmpty, matchesPattern(fp, "^[A-Za-z0-9:_-]{1,128}$") else { return nil }
                fingerprint = fp
                authority = String(authority[..<hashIdx])
            }
            guard matchesPattern(code, "^[A-Za-z0-9_-]{1,32}$") else { return nil }
            guard let hp = parseHostPort(authority, defaultPort: defaultPort) else { return nil }
            return PsyNetInvite(code: code, host: hp.0, port: hp.1, fingerprint: fingerprint, scheme: nil)
        }

        return nil
    }

    public static func errorKeyForCode(_ errorCode: String) -> String {
        switch errorCode {
        case "unsupported_game": return "ui.psynet.unsupported_game"
        case "update_required": return "ui.psynet.update_required"
        case "rate_limit": return "ui.psynet.rate_limit"
        case "room_closed": return "ui.psynet.room_closed"
        case "invalid_room": return "ui.psynet.invalid_room"
        case "blocked_name": return "ui.psynet.blocked_name"
        case "not_found": return "ui.psynet.room_not_found"
        case "wrong_game": return "ui.psynet.wrong_game"
        default: return "ui.psynet.offline"
        }
    }

    private static func parseStrictUInt(_ raw: String, maxLen: Int = 10) -> Int? {
        let s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty, s.count <= maxLen else { return nil }
        for scalar in s.unicodeScalars {
            if scalar.value < 0x30 || scalar.value > 0x39 {
                return nil
            }
        }
        return Int(s)
    }

    public static func parseLobbyPacket(_ packet: String) -> PsyNetLobby? {
        guard !packet.isEmpty, packet.utf8.count <= maxPacketBytes else { return nil }
        let trimmed = packet.trimmingCharacters(in: CharacterSet(charactersIn: "\r\n"))
        let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        guard parts.count >= 13, parts[0] == protocolPrefix, parts[1] == "LOBBY" else { return nil }

        let code = sanitizeText(parts[2], maxLen: 32)
        guard !code.isEmpty, matchesPattern(code, "^[A-Za-z0-9_-]{1,32}$") else { return nil }

        let hostIp = sanitizeText(parts[3], maxLen: 64)
        guard isValidHost(hostIp) else { return nil }

        guard let port = Int(parts[4]), port >= 1, port <= 65535 else { return nil }
        guard let players = Int(parts[5]), players >= 0 else { return nil }
        guard let maxPlayers = Int(parts[6]), maxPlayers >= 1, maxPlayers <= 16, players <= maxPlayers else { return nil }
        guard let version = Int(parts[12].trimmingCharacters(in: .whitespacesAndNewlines)), version >= 1, version <= 4_294_967_295 else {
            return nil
        }

        guard let mode = sanitizeUtf8Exact(parts[7], maxBytes: 24),
              let level = sanitizeUtf8Exact(parts[8], maxBytes: 32),
              let hostName = sanitizeUtf8Exact(parts[9], maxBytes: 32),
              let serverName = sanitizeUtf8Exact(parts[11], maxBytes: 48) else {
            return nil
        }
        if (!mode.isEmpty && !matchesPattern(mode, "^[A-Za-z0-9_-]{1,24}$")) ||
           (!level.isEmpty && !matchesPattern(level, "^[A-Za-z0-9_-]{1,32}$")) {
            return nil
        }

        let pwRaw = parts[10].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let hasPassword: Bool
        if pwRaw == "1" || pwRaw == "true" {
            hasPassword = true
        } else if pwRaw == "0" || pwRaw == "false" || pwRaw.isEmpty {
            hasPassword = false
        } else {
            return nil
        }

        var pingMs: Int? = nil
        if parts.count >= 14 {
            let pRaw = parts[13].trimmingCharacters(in: .whitespacesAndNewlines)
            if !pRaw.isEmpty {
                guard let p = Int(pRaw), p >= 1, p <= 5000 else { return nil }
                pingMs = p
            }
        }

        return PsyNetLobby(
            code: code,
            hostIp: hostIp,
            port: port,
            players: players,
            maxPlayers: maxPlayers,
            mode: mode,
            level: level,
            hostName: hostName,
            hasPassword: hasPassword,
            serverName: serverName,
            version: version,
            pingMs: pingMs
        )
    }

    public static func parseRoomPacket(_ packet: String) -> (game: String, lobby: PsyNetLobby)? {
        guard !packet.isEmpty, packet.utf8.count <= maxPacketBytes else { return nil }
        let trimmed = packet.trimmingCharacters(in: CharacterSet(charactersIn: "\r\n"))
        let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        guard parts.count >= 12, parts[0] == protocolPrefix, parts[1] == "ROOM" else { return nil }

        let code = sanitizeText(parts[2], maxLen: 32)
        guard !code.isEmpty, matchesPattern(code, "^[A-Za-z0-9_-]{1,32}$") else { return nil }

        let roomGame = sanitizeText(parts[3], maxLen: 16)
        guard !roomGame.isEmpty, matchesPattern(roomGame, "^[a-z0-9_-]{1,16}$") else { return nil }

        guard let version = parseStrictUInt(parts[4], maxLen: 10), version >= 1, version <= 4_294_967_295,
              let players = parseStrictUInt(parts[5], maxLen: 5), players >= 0,
              let maxPlayers = parseStrictUInt(parts[6], maxLen: 5), maxPlayers >= 1, maxPlayers <= 16, players <= maxPlayers else {
            return nil
        }

        let pwRaw = parts[7].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let hasPassword: Bool
        if pwRaw == "1" || pwRaw == "true" {
            hasPassword = true
        } else if pwRaw == "0" || pwRaw == "false" || pwRaw.isEmpty {
            hasPassword = false
        } else {
            return nil
        }

        guard let mode = sanitizeUtf8Exact(parts[8], maxBytes: 24),
              let level = sanitizeUtf8Exact(parts[9], maxBytes: 32),
              let hostName = sanitizeUtf8Exact(parts[10], maxBytes: 32),
              let serverName = sanitizeUtf8Exact(parts[11], maxBytes: 48) else {
            return nil
        }
        if (!mode.isEmpty && !matchesPattern(mode, "^[A-Za-z0-9_-]{1,24}$")) ||
           (!level.isEmpty && !matchesPattern(level, "^[A-Za-z0-9_-]{1,32}$")) {
            return nil
        }

        var pingMs: Int? = nil
        if parts.count >= 13 {
            let pRaw = parts[12].trimmingCharacters(in: .whitespacesAndNewlines)
            if !pRaw.isEmpty {
                guard let p = parseStrictUInt(pRaw, maxLen: 5), p >= 1, p <= 5000 else { return nil }
                pingMs = p
            }
        }

        let lobby = PsyNetLobby(
            code: code,
            hostIp: "",
            port: 0,
            players: players,
            maxPlayers: maxPlayers,
            mode: mode,
            level: level,
            hostName: hostName,
            hasPassword: hasPassword,
            serverName: serverName,
            version: version,
            pingMs: pingMs
        )
        return (roomGame, lobby)
    }

    public static func parseServerPacket(_ packet: String) -> PsyNetPacket {
        guard !packet.isEmpty, packet.utf8.count <= maxPacketBytes else { return .invalid }
        let trimmed = packet.trimmingCharacters(in: CharacterSet(charactersIn: "\r\n"))
        let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        guard parts.count >= 2, parts[0] == protocolPrefix else { return .invalid }

        switch parts[1] {
        case "LIST_CHALLENGE":
            guard parts.count >= 3 else { return .invalid }
            let token = parts[2].trimmingCharacters(in: .whitespacesAndNewlines)
            guard matchesPattern(token, "^[0-9]{1,20}-[0-9]{1,20}$") else { return .invalid }
            return .listChallenge(token: token)
        case "LOBBY":
            guard let lobby = parseLobbyPacket(packet) else { return .invalid }
            return .lobby(lobby)
        case "ROOM":
            guard let parsed = parseRoomPacket(packet) else { return .invalid }
            return .room(game: parsed.game, lobby: parsed.lobby)
        case "NOTFOUND":
            guard parts.count >= 3 else { return .invalid }
            return .notFound(code: sanitizeText(parts[2], maxLen: 32))
        case "PONG":
            guard parts.count >= 4,
                  let pubCount = parseStrictUInt(parts[2], maxLen: 8), pubCount <= 100_000,
                  let totalCount = parseStrictUInt(parts[3], maxLen: 8), totalCount <= 100_000 else {
                return .invalid
            }
            let serverName = parts.count >= 5 ? sanitizeText(parts[4], maxLen: 64) : ""
            let motd = parts.count >= 6 ? sanitizeText(parts[5], maxLen: 128) : ""
            return .pong(publicRooms: pubCount, totalRooms: totalCount, serverName: serverName, motd: motd)
        case "LIST_END":
            guard parts.count >= 3, let count = Int(parts[2].trimmingCharacters(in: .whitespacesAndNewlines)), count >= 0, count <= maxRooms else {
                return .invalid
            }
            return .listEnd(count: count)
        case "UNSUPPORTED_GAME":
            let game = parts.count >= 3 ? sanitizeText(parts[2], maxLen: 32) : ""
            return .unsupportedGame(game: game)
        case "UPDATE_REQUIRED":
            guard parts.count >= 4 else { return .invalid }
            return .updateRequired(game: sanitizeText(parts[2], maxLen: 32), minVersion: sanitizeText(parts[3], maxLen: 32))
        case "RATE_LIMIT":
            return .rateLimit
        case "ROOM_CLOSED":
            return .roomClosed
        case "INVALID_ROOM":
            return .invalidRoom
        case "BLOCKED_NAME":
            return .blockedName
        default:
            return .unknown(kind: sanitizeText(parts[1], maxLen: 32))
        }
    }

    public static func listLobbies(
        host: String,
        port: Int,
        gameId: String,
        timeoutSeconds: Double = 2.0,
        protocolVersion: Int? = nil
    ) -> PsyNetListResult {
        guard matchesPattern(gameId, "^[a-z0-9_-]{1,16}$"), isValidHost(host), port >= 1, port <= 65535 else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }

        var hints = addrinfo()
        hints.ai_family = AF_UNSPEC
        #if canImport(Darwin)
        hints.ai_socktype = SOCK_DGRAM
        #else
        hints.ai_socktype = Int32(SOCK_DGRAM.rawValue)
        #endif

        var res: UnsafeMutablePointer<addrinfo>?
        let status = getaddrinfo(host, String(port), &hints, &res)
        guard status == 0, res != nil else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        defer { freeaddrinfo(res) }

        var lastResult = PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        var cursor = res
        while let node = cursor {
            var retried = false
            for attempt in 0..<2 {
                if attempt == 1 { retried = true }
                lastResult = singleListAttempt(addr: node.pointee, gameId: gameId, timeoutSeconds: timeoutSeconds, retried: retried, protocolVersion: protocolVersion)
                if lastResult.ok {
                    if lastResult.lobbies.count >= lastResult.expectedCount || lastResult.lobbies.count >= maxRooms || attempt == 1 {
                        return lastResult
                    }
                } else if lastResult.errorCode != "offline" {
                    return lastResult
                }
            }
            if lastResult.ok {
                return lastResult
            }
            cursor = node.pointee.ai_next
        }
        return lastResult
    }

    private static func setSocketTimeout(_ fd: Int32, seconds: Double) {
        let clamped = max(0.05, seconds)
        let whole = Int(clamped)
        let usec = Int32((clamped - Double(whole)) * 1_000_000.0)
        #if canImport(Darwin)
        var tv = timeval(tv_sec: whole, tv_usec: suseconds_t(usec))
        #else
        var tv = timeval(tv_sec: whole, tv_usec: usec)
        #endif
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
    }

    private static func singleListAttempt(
        addr: addrinfo,
        gameId: String,
        timeoutSeconds: Double,
        retried: Bool,
        protocolVersion: Int? = nil
    ) -> PsyNetListResult {
        let fd = socket(addr.ai_family, addr.ai_socktype, addr.ai_protocol)
        guard fd >= 0 else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }
        defer { close(fd) }

        guard connect(fd, addr.ai_addr, addr.ai_addrlen) == 0 else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }

        let initialMsg = "\(protocolPrefix)|LIST3|\(gameId)"
        let initialData = Array(initialMsg.utf8)
        let sentInitial = initialData.withUnsafeBytes { ptr -> Int in
            guard let base = ptr.baseAddress else { return -1 }
            return send(fd, base, initialData.count, 0)
        }
        if sentInitial < 0 {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }

        var buffer = [UInt8](repeating: 0, count: maxPacketBytes + 64)
        var token: String? = nil
        var deadline = Date().addingTimeInterval(timeoutSeconds)

        while token == nil {
            let remaining = deadline.timeIntervalSinceNow
            if remaining <= 0 {
                return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
            }
            setSocketTimeout(fd, seconds: remaining)
            let received = recv(fd, &buffer, buffer.count, 0)
            if received <= 0 {
                return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
            }
            let packet = String(decoding: buffer[0..<received], as: UTF8.self)
            switch parseServerPacket(packet) {
            case .listChallenge(let tok):
                token = tok
            case .unsupportedGame:
                return PsyNetListResult(ok: false, errorCode: "unsupported_game", errorStringKey: errorKeyForCode("unsupported_game"), retried: retried)
            case .updateRequired(_, let minVer):
                return PsyNetListResult(ok: false, errorCode: "update_required", errorStringKey: errorKeyForCode("update_required"), minVersion: minVer, retried: retried)
            case .rateLimit:
                return PsyNetListResult(ok: false, errorCode: "rate_limit", errorStringKey: errorKeyForCode("rate_limit"), retried: retried)
            case .roomClosed:
                return PsyNetListResult(ok: false, errorCode: "room_closed", errorStringKey: errorKeyForCode("room_closed"), retried: retried)
            case .invalidRoom:
                return PsyNetListResult(ok: false, errorCode: "invalid_room", errorStringKey: errorKeyForCode("invalid_room"), retried: retried)
            case .blockedName:
                return PsyNetListResult(ok: false, errorCode: "blocked_name", errorStringKey: errorKeyForCode("blocked_name"), retried: retried)
            default:
                continue
            }
        }

        guard let tok = token else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }
        let challengedMsg = "\(protocolPrefix)|LIST3|\(gameId)|\(tok)"
        let challengedData = Array(challengedMsg.utf8)
        guard challengedData.count <= maxPacketBytes else {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }
        let sentChallenged = challengedData.withUnsafeBytes { ptr -> Int in
            guard let base = ptr.baseAddress else { return -1 }
            return send(fd, base, challengedData.count, 0)
        }
        if sentChallenged < 0 {
            return PsyNetListResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
        }

        var lobbies: [PsyNetLobby] = []
        var seenCodes = Set<String>()
        var listEndCount: Int? = nil
        deadline = Date().addingTimeInterval(timeoutSeconds)

        while true {
            let remaining = deadline.timeIntervalSinceNow
            if remaining <= 0 {
                if let expected = listEndCount {
                    return PsyNetListResult(ok: true, lobbies: lobbies, expectedCount: expected, retried: retried)
                }
                return PsyNetListResult(ok: false, lobbies: lobbies, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
            }
            setSocketTimeout(fd, seconds: remaining)
            let received = recv(fd, &buffer, buffer.count, 0)
            if received <= 0 {
                if let expected = listEndCount {
                    return PsyNetListResult(ok: true, lobbies: lobbies, expectedCount: expected, retried: retried)
                }
                return PsyNetListResult(ok: false, lobbies: lobbies, errorCode: "offline", errorStringKey: errorKeyForCode("offline"), retried: retried)
            }
            let packet = String(decoding: buffer[0..<received], as: UTF8.self)
            switch parseServerPacket(packet) {
            case .lobby(let parsedLobby):
                let lobby = (protocolVersion != nil && parsedLobby.version != protocolVersion!)
                    ? PsyNetLobby(
                        code: parsedLobby.code,
                        hostIp: parsedLobby.hostIp,
                        port: parsedLobby.port,
                        players: parsedLobby.players,
                        maxPlayers: parsedLobby.maxPlayers,
                        mode: parsedLobby.mode,
                        level: parsedLobby.level,
                        hostName: parsedLobby.hostName,
                        hasPassword: parsedLobby.hasPassword,
                        serverName: parsedLobby.serverName,
                        version: parsedLobby.version,
                        pingMs: parsedLobby.pingMs,
                        isCompatible: false
                    )
                    : parsedLobby
                if !seenCodes.contains(lobby.code) && lobbies.count < maxRooms {
                    seenCodes.insert(lobby.code)
                    lobbies.append(lobby)
                }
                if let expected = listEndCount, lobbies.count >= expected {
                    return PsyNetListResult(ok: true, lobbies: lobbies, expectedCount: expected, retried: retried)
                }
            case .listEnd(let count):
                listEndCount = count
                if lobbies.count >= count {
                    return PsyNetListResult(ok: true, lobbies: lobbies, expectedCount: count, retried: retried)
                }
                let tailDeadline = Date().addingTimeInterval(0.25)
                if tailDeadline < deadline { deadline = tailDeadline }
            case .unsupportedGame:
                return PsyNetListResult(ok: false, errorCode: "unsupported_game", errorStringKey: errorKeyForCode("unsupported_game"), retried: retried)
            case .updateRequired(_, let minVer):
                return PsyNetListResult(ok: false, errorCode: "update_required", errorStringKey: errorKeyForCode("update_required"), minVersion: minVer, retried: retried)
            case .rateLimit:
                return PsyNetListResult(ok: false, errorCode: "rate_limit", errorStringKey: errorKeyForCode("rate_limit"), retried: retried)
            case .roomClosed:
                return PsyNetListResult(ok: false, errorCode: "room_closed", errorStringKey: errorKeyForCode("room_closed"), retried: retried)
            case .invalidRoom:
                return PsyNetListResult(ok: false, errorCode: "invalid_room", errorStringKey: errorKeyForCode("invalid_room"), retried: retried)
            case .blockedName:
                return PsyNetListResult(ok: false, errorCode: "blocked_name", errorStringKey: errorKeyForCode("blocked_name"), retried: retried)
            default:
                continue
            }
        }
    }

    public static func pingServer(
        host: String,
        port: Int,
        gameId: String,
        timeoutSeconds: Double = 2.0
    ) -> PsyNetPingResult {
        guard matchesPattern(gameId, "^[a-z0-9_-]{1,16}$"), isValidHost(host), port >= 1, port <= 65535 else {
            return PsyNetPingResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        var hints = addrinfo()
        hints.ai_family = AF_UNSPEC
        #if canImport(Darwin)
        hints.ai_socktype = SOCK_DGRAM
        #else
        hints.ai_socktype = Int32(SOCK_DGRAM.rawValue)
        #endif

        var res: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(host, String(port), &hints, &res) == 0, res != nil else {
            return PsyNetPingResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        defer { freeaddrinfo(res) }

        let reqData = Array("\(protocolPrefix)|PING|\(gameId)".utf8)
        var buffer = [UInt8](repeating: 0, count: maxPacketBytes + 64)
        var cursor = res
        while let node = cursor {
            let addr = node.pointee
            let fd = socket(addr.ai_family, addr.ai_socktype, addr.ai_protocol)
            if fd >= 0 {
                if connect(fd, addr.ai_addr, addr.ai_addrlen) == 0 {
                    let start = Date()
                    let deadline = start.addingTimeInterval(max(0.05, timeoutSeconds))
                    let sent = reqData.withUnsafeBytes { ptr -> Int in
                        guard let base = ptr.baseAddress else { return -1 }
                        return send(fd, base, reqData.count, 0)
                    }
                    if sent >= 0 {
                        while true {
                            let remaining = deadline.timeIntervalSinceNow
                            if remaining <= 0 { break }
                            setSocketTimeout(fd, seconds: remaining)
                            let received = recv(fd, &buffer, buffer.count, 0)
                            if received <= 0 { break }
                            let elapsedMs = max(0, Int(Date().timeIntervalSince(start) * 1000.0))
                            let packet = String(decoding: buffer[0..<received], as: UTF8.self)
                            switch parseServerPacket(packet) {
                            case .pong(let pubCount, let totalCount, let serverName, let motd):
                                close(fd)
                                return PsyNetPingResult(
                                    ok: true,
                                    latencyMs: elapsedMs,
                                    publicRooms: pubCount,
                                    totalRooms: totalCount,
                                    serverName: serverName,
                                    motd: motd
                                )
                            case .unsupportedGame:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "unsupported_game", errorStringKey: errorKeyForCode("unsupported_game"))
                            case .updateRequired:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "update_required", errorStringKey: errorKeyForCode("update_required"))
                            case .rateLimit:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "rate_limit", errorStringKey: errorKeyForCode("rate_limit"))
                            case .roomClosed:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "room_closed", errorStringKey: errorKeyForCode("room_closed"))
                            case .invalidRoom:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "invalid_room", errorStringKey: errorKeyForCode("invalid_room"))
                            case .blockedName:
                                close(fd)
                                return PsyNetPingResult(ok: false, latencyMs: elapsedMs, errorCode: "blocked_name", errorStringKey: errorKeyForCode("blocked_name"))
                            default:
                                continue
                            }
                        }
                    }
                }
                close(fd)
            }
            cursor = node.pointee.ai_next
        }
        return PsyNetPingResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
    }

    public static func lookupRoom(
        host: String,
        port: Int,
        gameId: String,
        roomCode: String,
        timeoutSeconds: Double = 2.0,
        protocolVersion: Int? = nil
    ) -> PsyNetLookupResult {
        let code = roomCode.trimmingCharacters(in: .whitespacesAndNewlines)
        guard matchesPattern(gameId, "^[a-z0-9_-]{1,16}$"),
              matchesPattern(code, "^[A-Za-z0-9_-]{1,32}$"),
              isValidHost(host), port >= 1, port <= 65535 else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        var hints = addrinfo()
        hints.ai_family = AF_UNSPEC
        #if canImport(Darwin)
        hints.ai_socktype = SOCK_DGRAM
        #else
        hints.ai_socktype = Int32(SOCK_DGRAM.rawValue)
        #endif

        var res: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(host, String(port), &hints, &res) == 0, res != nil else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        defer { freeaddrinfo(res) }

        var lastResult = PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        var cursor = res
        while let node = cursor {
            for _ in 0..<2 {
                lastResult = singleLookupAttempt(addr: node.pointee, gameId: gameId, roomCode: code, timeoutSeconds: timeoutSeconds, protocolVersion: protocolVersion)
                if lastResult.ok || lastResult.errorCode != "offline" {
                    return lastResult
                }
            }
            cursor = node.pointee.ai_next
        }
        return lastResult
    }

    private static func singleLookupAttempt(
        addr: addrinfo,
        gameId: String,
        roomCode: String,
        timeoutSeconds: Double,
        protocolVersion: Int?
    ) -> PsyNetLookupResult {
        let fd = socket(addr.ai_family, addr.ai_socktype, addr.ai_protocol)
        guard fd >= 0 else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        defer { close(fd) }
        guard connect(fd, addr.ai_addr, addr.ai_addrlen) == 0 else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        let start = Date()
        let initialData = Array("\(protocolPrefix)|LOOKUP3|\(gameId)|\(roomCode)".utf8)
        let sentInitial = initialData.withUnsafeBytes { ptr -> Int in
            guard let base = ptr.baseAddress else { return -1 }
            return send(fd, base, initialData.count, 0)
        }
        if sentInitial < 0 {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }

        var buffer = [UInt8](repeating: 0, count: maxPacketBytes + 64)
        var token: String? = nil
        var deadline = start.addingTimeInterval(max(0.05, timeoutSeconds))
        while token == nil {
            let remaining = deadline.timeIntervalSinceNow
            if remaining <= 0 {
                return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
            }
            setSocketTimeout(fd, seconds: remaining)
            let received = recv(fd, &buffer, buffer.count, 0)
            if received <= 0 {
                return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
            }
            let elapsedMs = max(0, Int(Date().timeIntervalSince(start) * 1000.0))
            let packet = String(decoding: buffer[0..<received], as: UTF8.self)
            switch parseServerPacket(packet) {
            case .listChallenge(let tok):
                token = tok
            case .unsupportedGame:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "unsupported_game", errorStringKey: errorKeyForCode("unsupported_game"))
            case .updateRequired(_, let minVer):
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "update_required", errorStringKey: errorKeyForCode("update_required"), minVersion: minVer)
            case .rateLimit:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "rate_limit", errorStringKey: errorKeyForCode("rate_limit"))
            case .roomClosed:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "room_closed", errorStringKey: errorKeyForCode("room_closed"))
            case .invalidRoom:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "invalid_room", errorStringKey: errorKeyForCode("invalid_room"))
            case .blockedName:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "blocked_name", errorStringKey: errorKeyForCode("blocked_name"))
            default:
                continue
            }
        }

        guard let tok = token else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        let challengedData = Array("\(protocolPrefix)|LOOKUP3|\(gameId)|\(roomCode)|\(tok)".utf8)
        guard challengedData.count <= maxPacketBytes else {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }
        let sentChallenged = challengedData.withUnsafeBytes { ptr -> Int in
            guard let base = ptr.baseAddress else { return -1 }
            return send(fd, base, challengedData.count, 0)
        }
        if sentChallenged < 0 {
            return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
        }

        deadline = Date().addingTimeInterval(max(0.05, timeoutSeconds))
        while true {
            let remaining = deadline.timeIntervalSinceNow
            if remaining <= 0 {
                return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
            }
            setSocketTimeout(fd, seconds: remaining)
            let received = recv(fd, &buffer, buffer.count, 0)
            if received <= 0 {
                return PsyNetLookupResult(ok: false, errorCode: "offline", errorStringKey: errorKeyForCode("offline"))
            }
            let elapsedMs = max(0, Int(Date().timeIntervalSince(start) * 1000.0))
            let packet = String(decoding: buffer[0..<received], as: UTF8.self)
            switch parseServerPacket(packet) {
            case .room(let roomGame, let parsedLobby):
                if roomGame != gameId {
                    return PsyNetLookupResult(
                        ok: false,
                        roomGame: roomGame,
                        latencyMs: elapsedMs,
                        errorCode: "wrong_game",
                        errorStringKey: errorKeyForCode("wrong_game")
                    )
                }
                let lobby = (protocolVersion != nil && parsedLobby.version != protocolVersion!)
                    ? PsyNetLobby(
                        code: parsedLobby.code,
                        hostIp: parsedLobby.hostIp,
                        port: parsedLobby.port,
                        players: parsedLobby.players,
                        maxPlayers: parsedLobby.maxPlayers,
                        mode: parsedLobby.mode,
                        level: parsedLobby.level,
                        hostName: parsedLobby.hostName,
                        hasPassword: parsedLobby.hasPassword,
                        serverName: parsedLobby.serverName,
                        version: parsedLobby.version,
                        pingMs: parsedLobby.pingMs,
                        isCompatible: false,
                        isLan: parsedLobby.isLan
                    )
                    : parsedLobby
                return PsyNetLookupResult(ok: true, lobby: lobby, roomGame: roomGame, latencyMs: elapsedMs)
            case .notFound:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "not_found", errorStringKey: errorKeyForCode("not_found"))
            case .unsupportedGame:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "unsupported_game", errorStringKey: errorKeyForCode("unsupported_game"))
            case .updateRequired(_, let minVer):
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "update_required", errorStringKey: errorKeyForCode("update_required"), minVersion: minVer)
            case .rateLimit:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "rate_limit", errorStringKey: errorKeyForCode("rate_limit"))
            case .roomClosed:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "room_closed", errorStringKey: errorKeyForCode("room_closed"))
            case .invalidRoom:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "invalid_room", errorStringKey: errorKeyForCode("invalid_room"))
            case .blockedName:
                return PsyNetLookupResult(ok: false, latencyMs: elapsedMs, errorCode: "blocked_name", errorStringKey: errorKeyForCode("blocked_name"))
            default:
                continue
            }
        }
    }

    static func subnet24(_ ip: String) -> String {
        let parts = ip.split(separator: ".", omittingEmptySubsequences: false)
        guard parts.count == 4 else { return "" }
        for p in parts {
            guard let v = Int(p), v >= 0, v <= 255 else { return "" }
        }
        return "\(parts[0]).\(parts[1]).\(parts[2])"
    }

    public static func detectLocalIPv4Addresses() -> [String] {
        var result: [String] = []
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0, let first = ifaddr else {
            return result
        }
        defer { freeifaddrs(ifaddr) }
        #if canImport(Darwin)
        let flagUp = UInt32(IFF_UP)
        let flagLoop = UInt32(IFF_LOOPBACK)
        #else
        let flagUp = UInt32(IFF_UP.rawValue)
        let flagLoop = UInt32(IFF_LOOPBACK.rawValue)
        #endif
        var ptr: UnsafeMutablePointer<ifaddrs>? = first
        while let cur = ptr {
            let iface = cur.pointee
            let flags = iface.ifa_flags
            if (flags & flagUp) != 0 && (flags & flagLoop) == 0,
               let addrPtr = iface.ifa_addr,
               addrPtr.pointee.sa_family == sa_family_t(AF_INET) {
                var sin = addrPtr.withMemoryRebound(to: sockaddr_in.self, capacity: 1) { $0.pointee.sin_addr }
                var buf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                if inet_ntop(AF_INET, &sin, &buf, socklen_t(INET_ADDRSTRLEN)) != nil {
                    let ip = String(cString: buf)
                    if !ip.hasPrefix("127.") && ip != "0.0.0.0" && !result.contains(ip) {
                        result.append(ip)
                    }
                }
            }
            ptr = iface.ifa_next
        }
        return result
    }

    public static func detectLanIp() -> String {
        #if canImport(Darwin)
        let sockType = SOCK_DGRAM
        #else
        let sockType = Int32(SOCK_DGRAM.rawValue)
        #endif
        let fd = socket(AF_INET, sockType, 0)
        if fd >= 0 {
            defer { close(fd) }
            var remote = sockaddr_in()
            remote.sin_family = sa_family_t(AF_INET)
            remote.sin_port = UInt16(80).bigEndian
            "192.0.2.1".withCString { cstr in
                _ = inet_pton(AF_INET, cstr, &remote.sin_addr)
            }
            let connected = withUnsafePointer(to: &remote) { ptr -> Int32 in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                    connect(fd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
            if connected == 0 {
                var local = sockaddr_in()
                var len = socklen_t(MemoryLayout<sockaddr_in>.size)
                let ok = withUnsafeMutablePointer(to: &local) { ptr -> Int32 in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        getsockname(fd, sa, &len)
                    }
                }
                if ok == 0 {
                    var buf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                    if inet_ntop(AF_INET, &local.sin_addr, &buf, socklen_t(INET_ADDRSTRLEN)) != nil {
                        let ip = String(cString: buf)
                        if !ip.isEmpty && !ip.hasPrefix("127.") && ip != "0.0.0.0" {
                            return ip
                        }
                    }
                }
            }
        }
        return detectLocalIPv4Addresses().first ?? "127.0.0.1"
    }

    public static func checkUdpPortAvailable(port: Int, host: String = "") -> UdpPortCheckResult {
        guard port >= 1 && port <= 65535 else {
            return UdpPortCheckResult(available: false, port: port, errorCode: "invalid_port", detail: "Port must be between 1 and 65535")
        }
        #if canImport(Darwin)
        let sockType = SOCK_DGRAM
        #else
        let sockType = Int32(SOCK_DGRAM.rawValue)
        #endif
        let bindHost = host.trimmingCharacters(in: .whitespacesAndNewlines)
        if bindHost.contains(":") {
            let fd = socket(AF_INET6, sockType, 0)
            guard fd >= 0 else {
                return UdpPortCheckResult(available: false, port: port, errorCode: "bind_error", detail: "socket failed")
            }
            defer { close(fd) }
            var addr = sockaddr_in6()
            addr.sin6_family = sa_family_t(AF_INET6)
            addr.sin6_port = UInt16(port).bigEndian
            _ = bindHost.withCString { inet_pton(AF_INET6, $0, &addr.sin6_addr) }
            let rc = withUnsafePointer(to: &addr) { ptr -> Int32 in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                    bind(fd, sa, socklen_t(MemoryLayout<sockaddr_in6>.size))
                }
            }
            if rc == 0 {
                return UdpPortCheckResult(available: true, port: port)
            }
            let err = errno
            return UdpPortCheckResult(available: false, port: port, errorCode: err == EADDRINUSE ? "port_in_use" : "bind_error", detail: String(cString: strerror(err)))
        }
        let fd = socket(AF_INET, sockType, 0)
        guard fd >= 0 else {
            return UdpPortCheckResult(available: false, port: port, errorCode: "bind_error", detail: "socket failed")
        }
        defer { close(fd) }
        var addr = sockaddr_in()
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = UInt16(port).bigEndian
        if bindHost.isEmpty || bindHost == "0.0.0.0" {
            addr.sin_addr = in_addr(s_addr: INADDR_ANY)
        } else {
            _ = bindHost.withCString { inet_pton(AF_INET, $0, &addr.sin_addr) }
        }
        let rc = withUnsafePointer(to: &addr) { ptr -> Int32 in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                bind(fd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        if rc == 0 {
            return UdpPortCheckResult(available: true, port: port)
        }
        let err = errno
        return UdpPortCheckResult(available: false, port: port, errorCode: err == EADDRINUSE ? "port_in_use" : "bind_error", detail: String(cString: strerror(err)))
    }

    public static func parseLanBeacon(
        _ payload: String,
        senderIp: String,
        prefix: String,
        format: String = "version_last",
        protocolVersion: Int? = nil
    ) -> PsyNetLobby? {
        guard !payload.isEmpty, payload.utf8.count <= maxPacketBytes else { return nil }
        guard matchesPattern(prefix, "^[A-Z0-9_-]{2,32}$") else { return nil }
        let ipText = senderIp.trimmingCharacters(in: .whitespacesAndNewlines)
        guard isValidHost(ipText) else { return nil }
        let trimmed = payload.trimmingCharacters(in: CharacterSet(charactersIn: "\r\n"))
        let parts = trimmed.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
        guard !parts.isEmpty, parts[0] == prefix else { return nil }

        let port: Int
        let players: Int
        let maxPlayers: Int
        let mode: String
        let level: String
        let hostName: String
        let hasPassword: Bool
        let serverName: String
        let version: Int

        if format == "version_first" {
            guard parts.count == 9 || parts.count == 10 else { return nil }
            guard let v = parseStrictUInt(parts[1], maxLen: 5), v <= 65535,
                  let p = parseStrictUInt(parts[2], maxLen: 5), p >= 1, p <= 65535,
                  let pl = parseStrictUInt(parts[3], maxLen: 5),
                  let mp = parseStrictUInt(parts[4], maxLen: 5), mp >= 1, mp <= 255, pl <= mp else {
                return nil
            }
            for fld in parts[5...] {
                for sc in fld.unicodeScalars {
                    if sc.value < 0x20 || sc.value == 0x7F { return nil }
                }
            }
            guard parts[5].count < 24, parts[6].count < 24, parts[7].count < 24 else { return nil }
            let pwRaw = parts[8]
            guard pwRaw == "0" || pwRaw == "1" else { return nil }
            if parts.count == 10 && parts[9].count >= 49 { return nil }
            mode = sanitizeText(parts[5], maxLen: 24)
            level = sanitizeText(parts[6], maxLen: 24)
            hostName = sanitizeText(parts[7], maxLen: 24)
            guard !hostName.isEmpty else { return nil }
            hasPassword = pwRaw == "1"
            serverName = parts.count == 10 ? sanitizeText(parts[9], maxLen: 48) : ""
            port = p
            players = pl
            maxPlayers = mp
            version = v
        } else if format == "version_last" {
            guard parts.count >= 7 && parts.count <= 10 else { return nil }
            guard let p = parseStrictUInt(parts[1], maxLen: 6), p >= 1, p <= 65535,
                  let pl = parseStrictUInt(parts[2], maxLen: 6), pl <= 255,
                  let mp = parseStrictUInt(parts[3], maxLen: 6), mp >= 1, mp <= 255, pl <= mp else {
                return nil
            }
            mode = sanitizeText(parts[4], maxLen: 32)
            level = sanitizeText(parts[5], maxLen: 32)
            hostName = sanitizeText(parts[6], maxLen: 32)
            guard !hostName.isEmpty else { return nil }
            var pwBool = false
            if parts.count >= 8 {
                let pwRaw = parts[7].trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                if pwRaw == "1" || pwRaw == "true" {
                    pwBool = true
                } else if pwRaw == "0" || pwRaw == "false" || pwRaw.isEmpty {
                    pwBool = false
                } else {
                    return nil
                }
            }
            hasPassword = pwBool
            serverName = parts.count >= 9 ? sanitizeText(parts[8], maxLen: 48) : ""
            if parts.count >= 10 {
                let verRaw = parts[9].trimmingCharacters(in: .whitespacesAndNewlines)
                if !verRaw.isEmpty {
                    guard let v = parseStrictUInt(verRaw, maxLen: 6), v <= 65535 else { return nil }
                    version = v
                } else {
                    version = 1
                }
            } else {
                version = 1
            }
            port = p
            players = pl
            maxPlayers = mp
        } else {
            return nil
        }

        return PsyNetLobby(
            code: "lan:\(ipText):\(port)",
            hostIp: ipText,
            port: port,
            players: players,
            maxPlayers: maxPlayers,
            mode: mode,
            level: level,
            hostName: hostName,
            hasPassword: hasPassword,
            serverName: serverName,
            version: version,
            pingMs: 0,
            isCompatible: protocolVersion == nil || version == protocolVersion!,
            isLan: true
        )
    }

    private static func decodeHexBytes(_ hex: String) -> [UInt8]? {
        let trimmed = hex.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, trimmed.count % 2 == 0 else { return nil }
        var out: [UInt8] = []
        out.reserveCapacity(trimmed.count / 2)
        var idx = trimmed.startIndex
        while idx < trimmed.endIndex {
            let next = trimmed.index(idx, offsetBy: 2)
            guard let byte = UInt8(trimmed[idx..<next], radix: 16) else { return nil }
            out.append(byte)
            idx = next
        }
        return out
    }

    public static func probeUdpHost(
        host: String,
        port: Int,
        requestHex: String,
        responsePrefixHex: String = "",
        timeoutMs: Int = 1500
    ) -> HostProbeResult {
        let hostText = host.trimmingCharacters(in: .whitespacesAndNewlines)
        guard isValidHost(hostText), port >= 1, port <= 65535 else {
            return HostProbeResult(reachable: false, statusCode: "invalid_address", detail: "Invalid host or port")
        }
        let reqHex = requestHex.trimmingCharacters(in: .whitespacesAndNewlines)
        guard reqHex.count <= 256, let reqBytes = decodeHexBytes(reqHex) else {
            return HostProbeResult(reachable: false, statusCode: "invalid_address", detail: "Invalid requestHex")
        }
        let prefHex = responsePrefixHex.trimmingCharacters(in: .whitespacesAndNewlines)
        let prefixBytes: [UInt8]
        if prefHex.isEmpty {
            prefixBytes = []
        } else {
            guard prefHex.count <= 64, let decoded = decodeHexBytes(prefHex) else {
                return HostProbeResult(reachable: false, statusCode: "invalid_address", detail: "Invalid responsePrefixHex")
            }
            prefixBytes = decoded
        }
        let clampedMs = max(100, min(10_000, timeoutMs))

        var hints = addrinfo()
        hints.ai_family = AF_UNSPEC
        #if canImport(Darwin)
        hints.ai_socktype = SOCK_DGRAM
        #else
        hints.ai_socktype = Int32(SOCK_DGRAM.rawValue)
        #endif
        var res: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(hostText, String(port), &hints, &res) == 0, res != nil else {
            return HostProbeResult(reachable: false, statusCode: "unreachable", detail: "DNS resolution failed")
        }
        defer { freeaddrinfo(res) }

        var sawMismatch = false
        var buffer = [UInt8](repeating: 0, count: maxPacketBytes + 64)
        var cursor = res
        while let node = cursor {
            let addr = node.pointee
            let fd = socket(addr.ai_family, addr.ai_socktype, addr.ai_protocol)
            if fd >= 0 {
                if connect(fd, addr.ai_addr, addr.ai_addrlen) == 0 {
                    let start = Date()
                    let deadline = start.addingTimeInterval(Double(clampedMs) / 1000.0)
                    var nextSend = start
                    while true {
                        let now = Date()
                        if now >= deadline { break }
                        if now >= nextSend {
                            let sent = reqBytes.withUnsafeBytes { ptr -> Int in
                                guard let base = ptr.baseAddress else { return -1 }
                                return send(fd, base, reqBytes.count, 0)
                            }
                            if sent < 0 { break }
                            nextSend = now.addingTimeInterval(0.25)
                        }
                        let waitSlice = min(deadline.timeIntervalSince(now), max(0.02, nextSend.timeIntervalSince(now)))
                        setSocketTimeout(fd, seconds: max(0.02, waitSlice))
                        let received = recv(fd, &buffer, buffer.count, 0)
                        if received <= 0 {
                            let err = errno
                            if err == EAGAIN || err == EWOULDBLOCK { continue }
                            break
                        }
                        let elapsedMs = max(0, Int(Date().timeIntervalSince(start) * 1000.0))
                        let reply = Array(buffer[0..<received])
                        if prefixBytes.isEmpty || (reply.count >= prefixBytes.count && Array(reply[0..<prefixBytes.count]) == prefixBytes) {
                            close(fd)
                            let hex = reply.prefix(64).map { String(format: "%02x", $0) }.joined()
                            return HostProbeResult(reachable: true, statusCode: "ok", latencyMs: elapsedMs, responseHex: hex)
                        }
                        sawMismatch = true
                    }
                }
                close(fd)
            }
            cursor = node.pointee.ai_next
        }
        if sawMismatch {
            return HostProbeResult(reachable: true, statusCode: "refused", detail: "Unexpected probe response")
        }
        return HostProbeResult(reachable: false, statusCode: "unreachable", detail: "No response before timeout")
    }
}

public final class LanBeaconScanner {
    public let port: Int
    public let prefix: String
    public let format: String
    public let ttlSeconds: Double
    public let protocolVersion: Int?
    private let localSub24: String
    private var fd: Int32 = -1
    private var entries: [String: (lastSeen: Double, lobby: PsyNetLobby)] = [:]

    public init(
        port: Int,
        prefix: String,
        format: String = "version_last",
        ttlSeconds: Double = 6.0,
        protocolVersion: Int? = nil,
        localSubnet24: String? = nil
    ) {
        self.port = port
        self.prefix = prefix
        self.format = format
        self.ttlSeconds = max(1.0, ttlSeconds)
        self.protocolVersion = protocolVersion
        self.localSub24 = localSubnet24 ?? PsyNetClient.subnet24(PsyNetClient.detectLanIp())
    }

    deinit {
        stop()
    }

    public func start() -> Bool {
        stop()
        #if canImport(Darwin)
        let sockType = SOCK_DGRAM
        #else
        let sockType = Int32(SOCK_DGRAM.rawValue)
        #endif
        let sock = socket(AF_INET, sockType, 0)
        guard sock >= 0 else { return false }
        var yes: Int32 = 1
        setsockopt(sock, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        #if os(macOS) || os(Linux)
        setsockopt(sock, SOL_SOCKET, SO_REUSEPORT, &yes, socklen_t(MemoryLayout<Int32>.size))
        #endif
        let flags = fcntl(sock, F_GETFL, 0)
        if flags >= 0 {
            _ = fcntl(sock, F_SETFL, flags | O_NONBLOCK)
        }
        var addr = sockaddr_in()
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_addr = in_addr(s_addr: INADDR_ANY)
        addr.sin_port = UInt16(port).bigEndian
        let rc = withUnsafePointer(to: &addr) { ptr -> Int32 in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                bind(sock, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        if rc != 0 {
            close(sock)
            return false
        }
        fd = sock
        return true
    }

    public func stop() {
        if fd >= 0 {
            close(fd)
            fd = -1
        }
    }

    @discardableResult
    public func feedPacket(_ data: Data, senderIp: String, now: Double? = nil) -> PsyNetLobby? {
        let text = String(decoding: data, as: UTF8.self)
        return feedPacket(text, senderIp: senderIp, now: now)
    }

    @discardableResult
    public func feedPacket(_ payload: String, senderIp: String, now: Double? = nil) -> PsyNetLobby? {
        let stamp = now ?? ProcessInfo.processInfo.systemUptime
        guard let parsed = PsyNetClient.parseLanBeacon(
            payload,
            senderIp: senderIp,
            prefix: prefix,
            format: format,
            protocolVersion: protocolVersion
        ) else {
            return nil
        }
        let key = "\(parsed.hostName.lowercased())|\(parsed.port)"
        let existing = entries[key]
        if existing == nil && entries.count >= PsyNetClient.maxRooms {
            if let oldest = entries.min(by: { $0.value.lastSeen < $1.value.lastSeen })?.key {
                entries.removeValue(forKey: oldest)
            }
        }
        var chosenIp = parsed.hostIp
        if let prev = existing, prev.lobby.hostIp != parsed.hostIp {
            let exSame = !localSub24.isEmpty && PsyNetClient.subnet24(prev.lobby.hostIp) == localSub24
            let newSame = !localSub24.isEmpty && PsyNetClient.subnet24(parsed.hostIp) == localSub24
            if exSame && !newSame {
                chosenIp = prev.lobby.hostIp
            } else if !newSame && (stamp - prev.lastSeen) < 3.0 {
                chosenIp = prev.lobby.hostIp
            }
        }
        let finalLobby: PsyNetLobby
        if chosenIp == parsed.hostIp {
            finalLobby = parsed
        } else {
            finalLobby = PsyNetLobby(
                code: "lan:\(chosenIp):\(parsed.port)",
                hostIp: chosenIp,
                port: parsed.port,
                players: parsed.players,
                maxPlayers: parsed.maxPlayers,
                mode: parsed.mode,
                level: parsed.level,
                hostName: parsed.hostName,
                hasPassword: parsed.hasPassword,
                serverName: parsed.serverName,
                version: parsed.version,
                pingMs: 0,
                isCompatible: parsed.isCompatible,
                isLan: true
            )
        }
        entries[key] = (lastSeen: stamp, lobby: finalLobby)
        return finalLobby
    }

    public func poll(now: Double? = nil) -> [PsyNetLobby] {
        let stamp = now ?? ProcessInfo.processInfo.systemUptime
        if fd >= 0 {
            var buffer = [UInt8](repeating: 0, count: PsyNetClient.maxPacketBytes)
            for _ in 0..<64 {
                var src = sockaddr_in()
                var srcLen = socklen_t(MemoryLayout<sockaddr_in>.size)
                let received = withUnsafeMutablePointer(to: &src) { ptr -> Int in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        recvfrom(fd, &buffer, buffer.count, 0, sa, &srcLen)
                    }
                }
                if received <= 0 { break }
                var ipBuf = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                if inet_ntop(AF_INET, &src.sin_addr, &ipBuf, socklen_t(INET_ADDRSTRLEN)) != nil {
                    let ip = String(cString: ipBuf)
                    feedPacket(Data(buffer[0..<received]), senderIp: ip, now: stamp)
                }
            }
        }
        entries = entries.filter { (stamp - $0.value.lastSeen) <= ttlSeconds }
        return entries.values
            .sorted { a, b in
                if a.lastSeen != b.lastSeen { return a.lastSeen > b.lastSeen }
                if a.lobby.hostIp != b.lobby.hostIp { return a.lobby.hostIp < b.lobby.hostIp }
                return a.lobby.port < b.lobby.port
            }
            .map { $0.lobby }
    }
}

