import Foundation

public struct ControllerState: Equatable {
    public var connected: Bool
    public var buttons: Set<String>
    public var lx: Double
    public var ly: Double
    public var style: String
    public var deviceName: String

    public init(
        connected: Bool = false,
        buttons: Set<String> = [],
        lx: Double = 0.0,
        ly: Double = 0.0,
        style: String = "none",
        deviceName: String = ""
    ) {
        self.connected = connected
        self.buttons = buttons
        self.lx = lx
        self.ly = ly
        self.style = style
        self.deviceName = deviceName
    }
}

public enum ControllerNavAction: String, Equatable {
    case moveUp = "move_up"
    case moveDown = "move_down"
    case moveLeft = "move_left"
    case moveRight = "move_right"
    case select = "select"
    case back = "back"
    case pagePrev = "page_prev"
    case pageNext = "page_next"
    case launch = "launch"
}

public final class ControllerNavProcessor {
    public static let steamKeyboardURI = "steam://open/keyboard"

    private let repeatDelayMs: Int64
    private let repeatIntervalMs: Int64
    private let stickThreshold: Double
    private var prevButtons: Set<String> = []
    private var repeatDir: String? = nil
    private var repeatAtMs: Int64 = 0

    public init(repeatDelayMs: Int64 = 380, repeatIntervalMs: Int64 = 140, stickThreshold: Double = 0.55) {
        self.repeatDelayMs = repeatDelayMs
        self.repeatIntervalMs = repeatIntervalMs
        self.stickThreshold = stickThreshold
    }

    public static func detectControllerStyle(name: String = "", vendorId: Int = 0) -> String {
        if vendorId == 0x057E { return "nintendo" }
        if vendorId == 0x054C { return "playstation" }
        let low = name.lowercased()
        if !low.contains("xbox") && (low.contains("nintendo") || low.contains("switch pro")
            || low.contains("pro controller") || low.contains("joy-con")
            || low.contains("joycon") || low.contains("horipad s")) {
            return "nintendo"
        }
        if !low.contains("xbox") && !low.contains("microsoft") && (low.contains("dualsense") || low.contains("dualshock")
            || low.contains("playstation") || low.contains("sony") || low.contains("ps4") || low.contains("ps5")
            || low.hasPrefix("wireless controller")) {
            return "playstation"
        }
        return "xbox"
    }

    public static func isSteamGamepadUI(env: [String: String] = ProcessInfo.processInfo.environment) -> Bool {
        return env["SteamDeck"] == "1" || env["SteamGamepadUI"] == "1" || env["SteamTenfoot"] == "1"
    }

    public static func isSteamVirtualPad(name: String = "", vendorId: Int = 0) -> Bool {
        if vendorId == 0x28DE { return true }
        let low = name.lowercased()
        return low.contains("steam virtual") || low.contains("steam deck")
            || low.contains("valve") || low.contains("neptune") || low.contains("virtual gamepad")
    }

    public static func choosePreferredController(_ devices: [(name: String, vendorId: Int)]) -> (style: String, deviceName: String) {
        guard !devices.isEmpty else { return ("none", "") }
        var bestPrio = -1
        var bestStyle = "xbox"
        var bestName = ""
        for dev in devices {
            let virt = isSteamVirtualPad(name: dev.name, vendorId: dev.vendorId)
            let st = virt ? "xbox" : detectControllerStyle(name: dev.name, vendorId: dev.vendorId)
            let prio: Int
            if !virt && (st == "playstation" || st == "nintendo") {
                prio = 3
            } else if !virt {
                prio = 2
            } else {
                prio = 1
            }
            if prio > bestPrio {
                bestPrio = prio
                bestStyle = st
                bestName = dev.name
            }
        }
        return (bestStyle, bestName)
    }

    public static func buildSdlGamecontrollerConfig(swapAbxy: Bool = false) -> String {
        let swAb = swapAbxy ? "b:b1,a:b0" : "a:b1,b:b0"
        let swXy = swapAbxy ? "y:b3,x:b2" : "x:b3,y:b2"
        return [
            "030000004c050000c405000011010000,PS4 Controller,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
            "030000004c050000cc09000011010000,PS4 Controller v2,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
            "030000004c050000e60c000011010000,PS5 DualSense,a:b0,b:b1,back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b10,leftshoulder:b4,leftstick:b11,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b12,righttrigger:a5,rightx:a3,righty:a4,start:b9,x:b3,y:b2,",
            "030000007e0500000920000011010000,Nintendo Switch Pro Controller,\(swAb),\(swXy),back:b8,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b12,leftshoulder:b4,leftstick:b10,lefttrigger:b6,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b11,righttrigger:b7,rightx:a2,righty:a3,start:b9,",
            "030000005e040000120b000005050000,Xbox Series Controller,a:b0,b:b1,back:b6,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b8,leftshoulder:b4,leftstick:b9,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b10,righttrigger:a5,rightx:a3,righty:a4,start:b7,x:b2,y:b3,"
        ].joined(separator: "\n")
    }

    public static func mergeSdlGamecontrollerConfig(existing: String?, extra: String) -> String {
        var out: [String] = []
        var seen: Set<String> = []
        for block in [existing ?? "", extra] {
            for raw in block.replacingOccurrences(of: "\r\n", with: "\n").split(separator: "\n") {
                let line = raw.trimmingCharacters(in: .whitespacesAndNewlines)
                if line.isEmpty { continue }
                let guid = line.split(separator: ",", maxSplits: 1).first.map { $0.trimmingCharacters(in: .whitespaces).lowercased() } ?? ""
                if !guid.isEmpty && seen.contains(guid) { continue }
                if !guid.isEmpty { seen.insert(guid) }
                out.append(line)
            }
        }
        return out.joined(separator: "\n")
    }

    public func reset() {
        prevButtons.removeAll()
        repeatDir = nil
        repeatAtMs = 0
    }

    private func currentSet(_ state: ControllerState) -> Set<String> {
        var cur = state.buttons
        let ax = abs(state.lx)
        let ay = abs(state.ly)
        if ay >= ax && ay > stickThreshold {
            cur.insert(state.ly < 0 ? "up" : "down")
        } else if ax > ay && ax > stickThreshold {
            cur.insert(state.lx < 0 ? "left" : "right")
        }
        return cur
    }

    public func syncHeldButtons(state: ControllerState) {
        prevButtons = currentSet(state)
        repeatDir = nil
    }

    public static func isCancelInput(_ canonical: String, style: String = "xbox", nintendoConfirmEast: Bool = true) -> Bool {
        if canonical == "GamepadSelect" { return true }
        if style.lowercased() == "nintendo" && nintendoConfirmEast {
            return canonical == "GamepadSouth"
        }
        return canonical == "GamepadEast"
    }

    public func poll(
        state: ControllerState,
        nowMs: Int64,
        isFocused: Bool = true,
        isGameRunning: Bool = false,
        isCapturingBinding: Bool = false,
        nintendoConfirmEast: Bool = true
    ) -> [ControllerNavAction] {
        let cur = currentSet(state)

        if !state.connected || !isFocused || isGameRunning || isCapturingBinding {
            prevButtons = cur
            repeatDir = nil
            return []
        }

        let pressed = cur.subtracting(prevButtons)
        prevButtons = cur

        let dirs = ["up", "down", "left", "right"]
        let curDirs = dirs.filter { cur.contains($0) }
        var navPress = dirs.first { pressed.contains($0) }

        if let np = navPress {
            repeatDir = np
            repeatAtMs = nowMs + repeatDelayMs
        } else if let rd = repeatDir, curDirs.contains(rd), nowMs >= repeatAtMs {
            navPress = rd
            repeatAtMs = nowMs + repeatIntervalMs
        } else if curDirs.isEmpty {
            repeatDir = nil
        }

        var actions: [ControllerNavAction] = []
        if pressed.contains("lb") { actions.append(.pagePrev) }
        if pressed.contains("rb") { actions.append(.pageNext) }
        if pressed.contains("start") { actions.append(.launch) }
        if state.style.lowercased() == "nintendo" && nintendoConfirmEast {
            if pressed.contains("b") { actions.append(.select) }
            if pressed.contains("a") { actions.append(.back) }
        } else {
            if pressed.contains("a") { actions.append(.select) }
            if pressed.contains("b") { actions.append(.back) }
        }
        if pressed.contains("select") && !actions.contains(.back) {
            actions.append(.back)
        }
        if navPress == "up" { actions.append(.moveUp) }
        else if navPress == "down" { actions.append(.moveDown) }
        else if navPress == "left" { actions.append(.moveLeft) }
        else if navPress == "right" { actions.append(.moveRight) }
        return actions
    }
}

/// Consumer-callable HID IMU report parsers for games and adapters (not wired into the pre-launch UI loop).
public enum ControllerImuParser {
    private static func readInt16LE(_ bytes: [UInt8], offset: Int) -> Int {
        let lo = UInt16(bytes[offset])
        let hi = UInt16(bytes[offset + 1]) << 8
        return Int(Int16(bitPattern: lo | hi))
    }

    public static func parseSonyImu(
        _ bytes: [UInt8],
        isDualSense: Bool,
        isBluetooth: Bool
    ) -> (gyro: (Int, Int, Int), accel: (Int, Int, Int))? {
        guard !bytes.isEmpty else { return nil }
        let len = bytes.count
        let rep = bytes[0]
        let gOff: Int
        let aOff: Int
        if isDualSense {
            let hdr: Int
            if rep == 0x01 && !isBluetooth && len >= 11 { hdr = 1 }
            else if rep == 0x31 { hdr = 2 }
            else { return nil }
            guard len >= hdr + 27 else { return nil }
            gOff = hdr + 15
            aOff = hdr + 21
        } else {
            let hdr: Int
            if rep == 0x01 && !isBluetooth { hdr = 1 }
            else if rep == 0x11 { hdr = 3 }
            else { return nil }
            guard len >= hdr + 24 else { return nil }
            gOff = hdr + 12
            aOff = hdr + 18
        }
        let gyro = (readInt16LE(bytes, offset: gOff), readInt16LE(bytes, offset: gOff + 2), readInt16LE(bytes, offset: gOff + 4))
        let accel = (readInt16LE(bytes, offset: aOff), readInt16LE(bytes, offset: aOff + 2), readInt16LE(bytes, offset: aOff + 4))
        return (gyro, accel)
    }

    public static func parseNintendoImu(_ bytes: [UInt8]) -> (gyro: (Int, Int, Int), accel: (Int, Int, Int))? {
        guard bytes.count >= 25, bytes[0] == 0x30 else { return nil }
        let accel = (readInt16LE(bytes, offset: 13), readInt16LE(bytes, offset: 15), readInt16LE(bytes, offset: 17))
        let gyro = (readInt16LE(bytes, offset: 19), readInt16LE(bytes, offset: 21), readInt16LE(bytes, offset: 23))
        return (gyro, accel)
    }
}

/// Consumer-callable reference gyro resting-bias re-learner and lean/aim integrator (not wired into the pre-launch UI loop).
public final class GyroMotionProcessor {
    public static let countsPerDps: Double = 16.4
    public static let maxStepSeconds: Double = 0.05
    public static let restDeltaDps: Double = 2.0
    public static let restAbsMaxDps: Double = 6.0
    public static let restNearBiasDps: Double = 3.0
    public static let deadzoneDps: Double = 0.8
    public static let steadyRelearnSamples: Int = 6

    public private(set) var biasDps: [Double] = [0.0, 0.0, 0.0]
    public private(set) var prevRawDps: [Double] = [0.0, 0.0, 0.0]
    public private(set) var hasPrev: Bool = false
    public private(set) var biasReady: Bool = false
    public private(set) var steadySamples: Int = 0
    public private(set) var yawDeg: Double = 0.0
    public private(set) var pitchDeg: Double = 0.0
    public private(set) var rollDeg: Double = 0.0
    public private(set) var hasRoll: Bool = false
    public private(set) var samples: Int = 0

    public init() {}

    public func reset() {
        biasDps = [0.0, 0.0, 0.0]
        prevRawDps = [0.0, 0.0, 0.0]
        hasPrev = false
        biasReady = false
        steadySamples = 0
        yawDeg = 0.0
        pitchDeg = 0.0
        rollDeg = 0.0
        hasRoll = false
        samples = 0
    }

    public func update(gx: Double, gy: Double, gz: Double, ax: Double, ay: Double, az: Double, dt: Double) {
        guard dt > 0.0 else { return }
        let step = min(dt, Self.maxStepSeconds)
        let rawDps = [gx / Self.countsPerDps, gy / Self.countsPerDps, gz / Self.countsPerDps]
        let isSteady = hasPrev && (0..<3).allSatisfy { abs(rawDps[$0] - prevRawDps[$0]) <= Self.restDeltaDps }
        let withinAbsRest = (0..<3).allSatisfy { abs(rawDps[$0]) <= Self.restAbsMaxDps }
        let withinNearBias = biasReady && (0..<3).allSatisfy { abs(rawDps[$0] - biasDps[$0]) <= Self.restNearBiasDps }
        if isSteady && (withinAbsRest || withinNearBias) {
            steadySamples += 1
            if !biasReady {
                for i in 0..<3 { biasDps[i] = 0.5 * (prevRawDps[i] + rawDps[i]) }
                biasReady = true
            } else if withinNearBias {
                for i in 0..<3 { biasDps[i] += (rawDps[i] - biasDps[i]) * 0.02 }
            } else if withinAbsRest && steadySamples >= Self.steadyRelearnSamples {
                for i in 0..<3 { biasDps[i] += (rawDps[i] - biasDps[i]) * 0.35 }
            }
        } else {
            steadySamples = 0
        }

        prevRawDps = rawDps
        hasPrev = true

        var rates = [0.0, 0.0, 0.0]
        for i in 0..<3 {
            let r = rawDps[i] - biasDps[i]
            rates[i] = abs(r) < Self.deadzoneDps ? 0.0 : r
        }
        pitchDeg += rates[0] * step
        yawDeg -= rates[1] * step

        let mag = (ax * ax + ay * ay + az * az).squareRoot()
        if mag > 2048.0 {
            let ratio = max(-1.0, min(1.0, ax / mag))
            let roll = -asin(ratio) * (180.0 / Double.pi)
            if !hasRoll {
                rollDeg = roll
                hasRoll = true
            } else {
                rollDeg += (roll - rollDeg) * 0.2
            }
        }
        samples += 1
    }

    public func takeAimDelta() -> (yawDeg: Double, pitchDeg: Double) {
        let out = (yawDeg, pitchDeg)
        yawDeg = 0.0
        pitchDeg = 0.0
        return out
    }

    public static func leanAmount(rollDeg: Double, sensitivity: Double = 1.0, invert: Bool = false) -> Double {
        let deadzoneDeg = 10.0
        let spanDeg = 30.0
        let sens = max(0.25, min(4.0, sensitivity))
        let mag = abs(rollDeg)
        if mag <= deadzoneDeg { return 0.0 }
        var amt = max(0.0, min(1.0, (mag - deadzoneDeg) / (spanDeg / sens)))
        if rollDeg < 0.0 { amt = -amt }
        return invert ? -amt : amt
    }
}

public final class RadialWheelSelector {
    public let slotCount: Int
    public let deadzone: Double
    public private(set) var isOpen: Bool = false
    public private(set) var selectedSlot: Int = -1

    public init(slotCount: Int = 8, deadzone: Double = 0.5) {
        self.slotCount = max(2, slotCount)
        self.deadzone = deadzone
    }

    public convenience init(theme: RadialWheelTheme) {
        self.init(slotCount: theme.slotCount, deadzone: theme.deadzone)
    }

    public static func slotForStick(rx: Double, ry: Double, slotCount: Int = 8, deadzone: Double = 0.5) -> Int {
        if rx * rx + ry * ry < deadzone * deadzone { return -1 }
        var turns = atan2(rx, ry) / (2.0 * Double.pi)
        if turns < 0.0 { turns += 1.0 }
        return Int(turns * Double(slotCount) + 0.5) % slotCount
    }

    public func update(held: Bool, rx: Double, ry: Double) -> Int {
        if held {
            if !isOpen {
                isOpen = true
                selectedSlot = -1
            }
            let slot = Self.slotForStick(rx: rx, ry: ry, slotCount: slotCount, deadzone: deadzone)
            if slot >= 0 { selectedSlot = slot }
            return -1
        }
        if isOpen {
            let pick = selectedSlot
            isOpen = false
            selectedSlot = -1
            return pick
        }
        return -1
    }
}
