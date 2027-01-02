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
        default: return "ui.psynet.offline"
        }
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
        case "LIST_END":
            guard parts.count >= 3, let count = Int(parts[2].trimmingCharacters(in: .whitespacesAndNewlines)), count >= 0, count <= maxRooms else {
                return .invalid
            }
            return .listEnd(count: count)
        case "UNSUPPORTED_GAME":
            guard parts.count >= 3 else { return .invalid }
            return .unsupportedGame(game: sanitizeText(parts[2], maxLen: 32))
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
}
