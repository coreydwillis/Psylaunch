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

    public func reset() {
        prevButtons.removeAll()
        repeatDir = nil
        repeatAtMs = 0
    }

    public func poll(
        state: ControllerState,
        nowMs: Int64,
        isFocused: Bool = true,
        isGameRunning: Bool = false,
        isCapturingBinding: Bool = false,
        nintendoConfirmEast: Bool = true
    ) -> [ControllerNavAction] {
        var cur = state.buttons
        let ax = abs(state.lx)
        let ay = abs(state.ly)
        if ay >= ax && ay > stickThreshold {
            cur.insert(state.ly < 0 ? "up" : "down")
        } else if ax > ay && ax > stickThreshold {
            cur.insert(state.lx < 0 ? "left" : "right")
        }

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
        if navPress == "up" { actions.append(.moveUp) }
        else if navPress == "down" { actions.append(.moveDown) }
        else if navPress == "left" { actions.append(.moveLeft) }
        else if navPress == "right" { actions.append(.moveRight) }
        return actions
    }
}
