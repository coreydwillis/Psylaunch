import Foundation

public struct HostingImportResult {
    public let ok: Bool
    public let mode: String?
    public let world: String?
    public let roomName: String?
    public let visibility: String?
    public let port: Int?
    public let saveSlot: String?
    public let roomCode: String?
    public let password: String?
    public let rules: [String: Any]
    public let skippedFields: [String]
    public let error: String?

    public init(
        ok: Bool,
        mode: String? = nil,
        world: String? = nil,
        roomName: String? = nil,
        visibility: String? = nil,
        port: Int? = nil,
        saveSlot: String? = nil,
        roomCode: String? = nil,
        password: String? = nil,
        rules: [String: Any] = [:],
        skippedFields: [String] = [],
        error: String? = nil
    ) {
        self.ok = ok
        self.mode = mode
        self.world = world
        self.roomName = roomName
        self.visibility = visibility
        self.port = port
        self.saveSlot = saveSlot
        self.roomCode = roomCode
        self.password = password
        self.rules = rules
        self.skippedFields = skippedFields
        self.error = error
    }
}

public enum HostingIO {
    public static let maxBytes = 65536
    public static let validVisibilities: Set<String> = ["anyone", "friends", "local"]

    private static func isSecretKey(_ key: String) -> Bool {
        let lower = key.lowercased()
        return lower.contains("password") || lower.contains("passcode") || lower.contains("secret") || lower.contains("token")
    }

    public static func computePlayersOnline(_ lobbies: [PsyNetLobby]) -> Int {
        return lobbies.reduce(0) { $0 + max(0, $1.players) }
    }

    public static func formatPlayersOnline(manifest: ResolvedManifest, count: Int) -> String {
        let key = count == 1 ? "ui.psynet.players_online_one" : "ui.psynet.players_online_other"
        return ManifestLoader.uiText(manifest.uiStrings, key, ["count": String(count)])
    }

    private static func exportMeta(manifest: ResolvedManifest) -> (String, Int) {
        let ho = manifest.hostingOptions ?? [:]
        let rawFmt = (ho["exportFormat"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let fmt = rawFmt.isEmpty ? "psylaunch-hosting" : rawFmt
        let ver = JsonValues.asInt(ho["exportVersion"]) ?? 1
        return (fmt, max(1, ver))
    }

    public static func exportSetup(
        manifest: ResolvedManifest,
        hostingState: [String: Any],
        includeSecrets: Bool = false,
        roomCode: String = "",
        password: String = ""
    ) -> [String: Any] {
        let (fmt, version) = exportMeta(manifest: manifest)
        let allowedKeys = Set((manifest.hosting?.rules ?? []).map { $0.key })
        let rulesIn = (hostingState["rules"] as? [String: Any]) ?? [:]
        var cleanRules: [String: Any] = [:]
        for (k, v) in rulesIn {
            if allowedKeys.contains(k) && !isSecretKey(k) {
                cleanRules[k] = v
            }
        }
        var doc: [String: Any] = [
            "format": fmt,
            "version": version,
            "mode": hostingState["mode"] as? String ?? "",
            "world": hostingState["world"] as? String ?? "",
            "roomName": String((hostingState["roomName"] as? String ?? "").prefix(64)),
            "visibility": hostingState["visibility"] as? String ?? "anyone",
            "port": JsonValues.asInt(hostingState["port"]) ?? 27777,
            "saveSlot": String((hostingState["saveSlot"] as? String ?? "").prefix(32)),
            "rules": cleanRules
        ]
        if includeSecrets {
            if !roomCode.isEmpty { doc["roomCode"] = String(roomCode.prefix(32)) }
            if !password.isEmpty { doc["password"] = String(password.prefix(64)) }
        }
        return doc
    }

    public static func exportSetupData(
        manifest: ResolvedManifest,
        hostingState: [String: Any],
        includeSecrets: Bool = false,
        roomCode: String = "",
        password: String = ""
    ) throws -> Data {
        let doc = exportSetup(
            manifest: manifest,
            hostingState: hostingState,
            includeSecrets: includeSecrets,
            roomCode: roomCode,
            password: password
        )
        let data = try JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted, .sortedKeys])
        if data.count > maxBytes {
            throw NSError(domain: "HostingIO", code: 1, userInfo: [NSLocalizedDescriptionKey: "exceeds_64kb"])
        }
        return data
    }

    private static func isExactInt(_ val: Any?) -> Int? {
        guard let d = JsonValues.asNumber(val), d.isFinite, floor(d) == d else { return nil }
        return Int(exactly: d)
    }

    public static func importSetup(manifest: ResolvedManifest, rawData: Data) -> HostingImportResult {
        if rawData.count > maxBytes {
            return HostingImportResult(ok: false, error: "exceeds_64kb")
        }
        guard let doc = (try? JSONSerialization.jsonObject(with: rawData)) as? [String: Any] else {
            return HostingImportResult(ok: false, error: "invalid_json")
        }
        let (expectedFmt, expectedVer) = exportMeta(manifest: manifest)
        guard (doc["format"] as? String) == expectedFmt, isExactInt(doc["version"]) == expectedVer else {
            return HostingImportResult(ok: false, error: "format_mismatch")
        }

        var skipped: [String] = []
        let validModes = Set((manifest.hosting?.modes ?? []).map { $0.id })
        let validWorlds = Set((manifest.hosting?.worlds ?? []).map { $0.id })
        var rulesByKey: [String: HostingRuleSpec] = [:]
        for r in (manifest.hosting?.rules ?? []) { rulesByKey[r.key] = r }

        var mode: String? = nil
        if let mv = doc["mode"] {
            if let s = mv as? String, (validModes.isEmpty || validModes.contains(s)) { mode = s }
            else { skipped.append("mode") }
        }

        var world: String? = nil
        if let wv = doc["world"] {
            if let s = wv as? String, (validWorlds.isEmpty || validWorlds.contains(s)) { world = s }
            else { skipped.append("world") }
        }

        var roomName: String? = nil
        if let rn = doc["roomName"] {
            if let s = rn as? String, s.count <= 64 { roomName = s }
            else { skipped.append("roomName") }
        }

        var visibility: String? = nil
        if let vis = doc["visibility"] {
            if let s = vis as? String, validVisibilities.contains(s) { visibility = s }
            else { skipped.append("visibility") }
        }

        var port: Int? = nil
        if let pv = doc["port"] {
            if let p = isExactInt(pv), p >= 1 && p <= 65535 { port = p }
            else { skipped.append("port") }
        }

        var saveSlot: String? = nil
        if let sv = doc["saveSlot"] {
            if let s = sv as? String, s.count <= 32 { saveSlot = s }
            else { skipped.append("saveSlot") }
        }

        var roomCode: String? = nil
        if let rc = doc["roomCode"] {
            if let s = rc as? String, s.count <= 32 { roomCode = s }
            else { skipped.append("roomCode") }
        }

        var password: String? = nil
        if let pw = doc["password"] {
            if let s = pw as? String, s.count <= 64 { password = s }
            else { skipped.append("password") }
        }

        var rulesOut: [String: Any] = [:]
        if let rawRulesObj = doc["rules"] {
            if let rawRules = rawRulesObj as? [String: Any] {
                for (k, v) in rawRules {
                    guard let spec = rulesByKey[k], !isSecretKey(k) else {
                        skipped.append("rules.\(k)")
                        continue
                    }
                    switch spec.type {
                    case "toggle":
                        if let b = JsonValues.asBool(v) { rulesOut[k] = b }
                        else { skipped.append("rules.\(k)") }
                    case "choice":
                        let isScalar = (v is String) || (JsonValues.asNumber(v) != nil)
                        let ok = isScalar && (spec.choices.isEmpty || spec.choices.contains { JsonValues.equals($0.value, v) })
                        if ok { rulesOut[k] = v }
                        else { skipped.append("rules.\(k)") }
                    case "number":
                        if let d = JsonValues.asNumber(v) {
                            var ok = d.isFinite
                            if spec.whole && floor(d) != d { ok = false }
                            if let minV = spec.minValue, d < minV { ok = false }
                            if let maxV = spec.maxValue, d > maxV { ok = false }
                            if ok && spec.whole {
                                if let iv = Int(exactly: d) { rulesOut[k] = iv }
                                else { skipped.append("rules.\(k)") }
                            } else if ok {
                                rulesOut[k] = d
                            } else {
                                skipped.append("rules.\(k)")
                            }
                        } else {
                            skipped.append("rules.\(k)")
                        }
                    case "text":
                        if let s = v as? String, s.count <= 128 { rulesOut[k] = s }
                        else { skipped.append("rules.\(k)") }
                    default:
                        skipped.append("rules.\(k)")
                    }
                }
            } else {
                skipped.append("rules")
            }
        }

        return HostingImportResult(
            ok: true,
            mode: mode,
            world: world,
            roomName: roomName,
            visibility: visibility,
            port: port,
            saveSlot: saveSlot,
            roomCode: roomCode,
            password: password,
            rules: rulesOut,
            skippedFields: skipped
        )
    }

    private static func cleanText(_ val: Any?, maxLen: Int = 64) -> String {
        guard let s = val as? String else { return "" }
        let scalars = s.unicodeScalars.filter { $0.value >= 0x20 && $0.value != 0x7F }
        return String(String(String.UnicodeScalarView(scalars)).trimmingCharacters(in: .whitespacesAndNewlines).prefix(maxLen))
    }

    public static func parseLocalRooms(_ rawRooms: Any?, protocolVersion: Int = 1) -> [PsyNetLobby] {
        guard let list = rawRooms as? [[String: Any]] else { return [] }
        var out: [PsyNetLobby] = []
        for item in list.prefix(64) {
            let code = cleanText(item["code"], maxLen: 32)
            let hostIp = cleanText(item["hostIp"], maxLen: 64)
            guard !code.isEmpty, !hostIp.isEmpty,
                  let port = JsonValues.asInt(item["port"]), port >= 1 && port <= 65535 else {
                continue
            }
            let pInt = max(0, min(999, JsonValues.asInt(item["players"]) ?? 0))
            let mpInt = max(1, min(999, JsonValues.asInt(item["maxPlayers"]) ?? 4))
            let rawVer = JsonValues.asInt(item["version"]) ?? JsonValues.asInt(item["protocolVersion"])
            let ver = max(1, rawVer ?? protocolVersion)
            let ping = max(0, JsonValues.asInt(item["pingMs"]) ?? 0)
            let hasPw = JsonValues.asBool(item["hasPassword"]) ?? false
            let serverName = cleanText(item["serverName"], maxLen: 64)
            out.append(PsyNetLobby(
                code: code,
                hostIp: hostIp,
                port: port,
                players: pInt,
                maxPlayers: mpInt,
                mode: cleanText(item["mode"], maxLen: 32),
                level: cleanText(item["level"], maxLen: 64),
                hostName: cleanText(item["hostName"], maxLen: 64),
                hasPassword: hasPw,
                serverName: serverName.isEmpty ? "LAN" : serverName,
                version: ver,
                pingMs: ping,
                isCompatible: ver == protocolVersion,
                isLan: true
            ))
        }
        return out
    }

    public static func mergeLobbies(_ relay: [PsyNetLobby], _ local: [PsyNetLobby]) -> [PsyNetLobby] {
        var seen = Set<String>()
        var merged: [PsyNetLobby] = []
        for lobby in relay + local {
            let key = "\(lobby.code)|\(lobby.hostIp)|\(lobby.port)"
            if seen.contains(key) { continue }
            seen.insert(key)
            merged.append(lobby)
            if merged.count >= 64 { break }
        }
        return merged
    }

    public static func filterBrowserLobbies(_ lobbies: [PsyNetLobby], mode: String = "all") -> [PsyNetLobby] {
        let norm = mode.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if norm == "online" {
            return lobbies.filter { !$0.isLan }
        }
        if norm == "local" {
            return lobbies.filter { $0.isLan }
        }
        return lobbies
    }

    public static func sampleBrowserLobbies(protocolVersion: Int = 1) -> [PsyNetLobby] {
        return [
            PsyNetLobby(
                code: "DEMO1", hostIp: "198.51.100.10", port: 27777,
                players: 2, maxPlayers: 4, mode: "coop", level: "harbor",
                hostName: "Sample Host", hasPassword: false, serverName: "Demo Relay",
                version: protocolVersion, pingMs: 28, isCompatible: true, isLan: false
            ),
            PsyNetLobby(
                code: "DEMO2", hostIp: "198.51.100.11", port: 27778,
                players: 4, maxPlayers: 4, mode: "versus", level: "citadel",
                hostName: "Locked Room", hasPassword: true, serverName: "LAN",
                version: protocolVersion, pingMs: 2, isCompatible: true, isLan: true
            )
        ]
    }
}
