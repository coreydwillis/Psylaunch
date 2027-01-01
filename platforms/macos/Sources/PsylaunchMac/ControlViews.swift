import AppKit
import GameController
import PsylaunchCore
import SwiftUI

struct GenericControlDescriptor {
    let id: String
    let type: String
    let title: String
    let subtitle: String
    let choices: [ChoiceOption]
    let unit: String
    let buttonLabel: String
    let placeholder: String
    let pickerMode: String
    let minValue: Double?
    let maxValue: Double?
    let step: Double?
    let builtinAction: String?
    let actionId: String?
    let visible: Bool
    let enabled: Bool
    let getValue: () -> Any?
    let setValue: (Any?) -> Void
    var actions: [RebindActionSpec] = []
    var presets: [RebindPresetSpec] = []
    var callouts: [String: String] = [:]
    var linkKey: String? = nil
    var subtitlePreview: SubtitlePreviewSpec? = nil
    var supportedTypes: [String] = []
    var diagramLayout: (() -> String)? = nil
    var diagramCallouts: (() -> [String: String])? = nil
}

private let subtitlePresetHex: [String: String] = [
    "original": "#E8ECEF",
    "white": "#FFFFFF",
    "yellow": "#FFE14D",
    "green": "#7CFC8A",
    "blue": "#66E0FF",
    "red": "#FF6666",
    "cyan": "#66E0FF",
    "amber": "#F0C040",
]

private func resolveSubtitleHex(session: RuntimeSession, presetId: String, colorId: String) -> String {
    func normHex(_ raw: Any?) -> String? {
        guard let str = raw as? String else { return nil }
        let s = str.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "#"))
        guard s.count == 6, UInt32(s, radix: 16) != nil else { return nil }
        return "#\(s.uppercased())"
    }
    if !presetId.isEmpty {
        let pv = session.getValue(presetId)
        let ps = (pv as? String)?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
        if ps == "custom" {
            if !colorId.isEmpty, let hx = normHex(session.getValue(colorId)) { return hx }
            return "#FFFFFF"
        }
        if let hx = normHex(pv) { return hx }
        if let mapped = subtitlePresetHex[ps] { return mapped }
    }
    if !colorId.isEmpty, let hx = normHex(session.getValue(colorId)) { return hx }
    return "#FFFFFF"
}

private func colorFromHex(_ hex: String) -> Color {
    let clean = hex.trimmingCharacters(in: CharacterSet(charactersIn: "#"))
    guard clean.count == 6, let val = UInt32(clean, radix: 16) else { return .white }
    let r = Double((val >> 16) & 0xFF) / 255.0
    let g = Double((val >> 8) & 0xFF) / 255.0
    let b = Double(val & 0xFF) / 255.0
    return Color(red: r, green: g, blue: b)
}

private func hexFromColor(_ color: Color) -> String {
    let ns = NSColor(color).usingColorSpace(.sRGB) ?? .white
    let r = max(0, min(255, Int((ns.redComponent * 255.0).rounded())))
    let g = max(0, min(255, Int((ns.greenComponent * 255.0).rounded())))
    let b = max(0, min(255, Int((ns.blueComponent * 255.0).rounded())))
    return String(format: "#%02X%02X%02X", r, g, b)
}

struct SubtitlePreviewRow: View {
    let title: String
    let spec: SubtitlePreviewSpec?
    @ObservedObject var vm: LauncherViewModel

    var body: some View {
        let _ = vm.revision
        let enabled: Bool = {
            guard let id = spec?.enabledControlId, !id.isEmpty else { return true }
            return JsonValues.asBool(vm.session.getValue(id)) == true
        }()
        let hex = resolveSubtitleHex(
            session: vm.session,
            presetId: spec?.colorPresetControlId ?? "",
            colorId: spec?.colorControlId ?? ""
        )
        let sizePct: Double = {
            guard let id = spec?.sizeControlId, !id.isEmpty,
                  let n = JsonValues.asNumber(vm.session.getValue(id)) else { return 100.0 }
            return max(50.0, min(200.0, n))
        }()
        let fontPx = max(10.0, min(26.0, 14.0 * sizePct / 100.0))
        let bgPct: Double = {
            guard let id = spec?.backgroundControlId, !id.isEmpty,
                  let n = JsonValues.asNumber(vm.session.getValue(id)) else { return 80.0 }
            return max(0.0, min(100.0, n))
        }()
        let speaker = spec?.speaker ?? ""
        let sample = spec?.sample ?? ""
        VStack(alignment: .leading, spacing: 6) {
            if !title.isEmpty {
                Text(title).font(.headline)
            }
            ZStack {
                LinearGradient(
                    colors: [
                        Color(red: Double(0x1C) / 255.0, green: Double(0x26) / 255.0, blue: Double(0x21) / 255.0),
                        Color(red: Double(0x0F) / 255.0, green: Double(0x15) / 255.0, blue: Double(0x12) / 255.0),
                    ],
                    startPoint: .topLeading,
                    endPoint: .bottomTrailing
                )
                .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                if !enabled {
                    Text(vm.ui("ui.subtitle_preview.off"))
                        .font(.callout)
                        .foregroundStyle(Color.white.opacity(0.72))
                        .multilineTextAlignment(.center)
                        .padding(12)
                } else {
                    Group {
                        if !speaker.isEmpty {
                            (Text("\(speaker): ").bold() + Text(sample))
                        } else {
                            Text(sample)
                        }
                    }
                    .font(.system(size: fontPx))
                    .foregroundStyle(colorFromHex(hex))
                    .multilineTextAlignment(.center)
                    .padding(.horizontal, 12)
                    .padding(.vertical, 6)
                    .background(Color.black.opacity(bgPct / 100.0), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
                    .padding(10)
                }
            }
            .frame(maxWidth: .infinity, minHeight: 100, maxHeight: 120)
        }
        .padding(.vertical, 2)
    }
}

struct GenericControlRow: View {
    let desc: GenericControlDescriptor
    @ObservedObject var vm: LauncherViewModel
    @State private var showRebindSheet = false

    private var formattedValue: String {
        let norm = UITreeBuilder.normalizeControlValue(
            type: desc.type,
            raw: desc.getValue(),
            builtinAction: desc.builtinAction,
            dataDir: vm.session.dataDir,
            gameDir: vm.effectiveGameDir,
            gameReady: vm.editionStatus.ready
        )
        return UITreeBuilder.formatControlValue(
            type: desc.type,
            value: norm,
            choices: desc.choices,
            unit: desc.unit,
            buttonLabel: desc.buttonLabel,
            uiStrings: vm.manifest.uiStrings
        )
    }

    var body: some View {
        let a11yDesc = desc.subtitle.isEmpty ? formattedValue : desc.subtitle
        controlBody
            .disabled(!desc.enabled)
            .opacity(desc.enabled ? 1.0 : 0.48)
            .accessibilityLabel(desc.title)
            .accessibilityHint(a11yDesc)
            .accessibilityIdentifier("ctrl_\(desc.id)")
            .sheet(isPresented: $showRebindSheet) {
                RebindSheetView(desc: desc, vm: vm)
            }
    }

    @ViewBuilder
    private var controlBody: some View {
        switch desc.type {
        case "toggle":
            Toggle(isOn: Binding(
                get: { JsonValues.asBool(desc.getValue()) == true },
                set: { desc.setValue($0) }
            )) {
                labelStack
            }
        case "choice":
            Picker(selection: choiceIndexBinding) {
                ForEach(0..<desc.choices.count, id: \.self) { idx in
                    Text(desc.choices[idx].label).tag(idx)
                }
            } label: {
                labelStack
            }
            .pickerStyle(.menu)
        case "segmented":
            LabeledContent {
                Picker("", selection: choiceIndexBinding) {
                    ForEach(0..<desc.choices.count, id: \.self) { idx in
                        Text(desc.choices[idx].label).tag(idx)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
                .frame(maxWidth: 320)
            } label: {
                labelStack
            }
        case "slider":
            let lo = desc.minValue ?? 0
            let hi = desc.maxValue ?? 100
            let step = (desc.step ?? 1) > 0 ? (desc.step ?? 1) : 1
            LabeledContent {
                HStack(spacing: 10) {
                    Slider(
                        value: Binding(
                            get: { max(lo, min(hi, JsonValues.asNumber(desc.getValue()) ?? lo)) },
                            set: { v in
                                let out: Any = abs(v - v.rounded()) < 1e-9 ? Int(v.rounded()) : v
                                desc.setValue(out)
                            }
                        ),
                        in: lo...hi,
                        step: step
                    )
                    .frame(width: 150)
                    Text(formattedValue)
                        .font(.callout.monospacedDigit())
                        .foregroundStyle(.secondary)
                        .frame(minWidth: 56, alignment: .trailing)
                }
            } label: {
                labelStack
            }
        case "text":
            LabeledContent {
                TextField(desc.placeholder, text: Binding(
                    get: { (desc.getValue() as? String) ?? "" },
                    set: { desc.setValue($0) }
                ))
                .textFieldStyle(.roundedBorder)
                .frame(maxWidth: 260)
            } label: {
                labelStack
            }
        case "secret":
            LabeledContent {
                SecureField(desc.placeholder, text: Binding(
                    get: { (desc.getValue() as? String) ?? "" },
                    set: { desc.setValue($0) }
                ))
                .textFieldStyle(.roundedBorder)
                .frame(maxWidth: 260)
            } label: {
                labelStack
            }
        case "number":
            let lo = desc.minValue ?? 0
            let hi = desc.maxValue ?? 2147483647
            LabeledContent {
                NumberControlField(
                    placeholder: desc.placeholder,
                    minValue: lo,
                    maxValue: hi,
                    value: desc.getValue(),
                    onCommit: { desc.setValue($0) }
                )
            } label: {
                labelStack
            }
        case "color":
            let hex = ((desc.getValue() as? String) ?? "#FFFFFF").uppercased()
            LabeledContent {
                HStack(spacing: 8) {
                    Text(hex)
                        .font(.callout.monospaced())
                        .foregroundStyle(.secondary)
                    ColorPicker("", selection: Binding(
                        get: { colorFromHex(hex) },
                        set: { desc.setValue(hexFromColor($0)) }
                    ), supportsOpacity: false)
                    .labelsHidden()
                }
            } label: {
                labelStack
            }
        case "path_picker":
            let currentPath = (desc.getValue() as? String) ?? (desc.builtinAction == "choose_game_folder" && vm.editionStatus.ready ? vm.effectiveGameDir.path : "")
            LabeledContent {
                HStack(spacing: 8) {
                    Button(vm.ui("ui.path.browse")) {
                        let panel = NSOpenPanel()
                        panel.canChooseDirectories = desc.pickerMode == "directory"
                        panel.canChooseFiles = desc.pickerMode != "directory"
                        panel.allowsMultipleSelection = false
                        panel.title = desc.title
                        if panel.runModal() == .OK, let url = panel.url {
                            desc.setValue(url.path)
                        }
                    }
                    .buttonStyle(.bordered)
                    Button(vm.ui("ui.path.open_folder")) {
                        let target = currentPath.isEmpty ? vm.effectiveGameDir : URL(fileURLWithPath: currentPath)
                        NSWorkspace.shared.activateFileViewerSelecting([target])
                    }
                    .buttonStyle(.bordered)
                }
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text(desc.title)
                        .fixedSize(horizontal: false, vertical: true)
                    if !currentPath.isEmpty {
                        Text(currentPath)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    } else if !desc.subtitle.isEmpty {
                        Text(desc.subtitle)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
        case "info_row":
            LabeledContent {
                Text(formattedValue)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            } label: {
                labelStack
            }
        case "subtitle_preview":
            SubtitlePreviewRow(title: desc.title, spec: desc.subtitlePreview, vm: vm)
        case "action_row":
            LabeledContent {
                Button(desc.buttonLabel.isEmpty ? desc.title : desc.buttonLabel) {
                    vm.runAction(builtinAction: desc.builtinAction, actionId: desc.actionId, linkKey: desc.linkKey)
                }
                .buttonStyle(.bordered)
            } label: {
                labelStack
            }
        case "rebind_table":
            let summaryText = rebindSummaryText
            LabeledContent {
                Button(vm.ui("ui.rebind.configure")) {
                    showRebindSheet = true
                }
                .buttonStyle(.bordered)
            } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text(desc.title)
                        .fixedSize(horizontal: false, vertical: true)
                    if !summaryText.isEmpty {
                        Text(summaryText)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
        case "ordered_list":
            orderedListBody
        case "controller_diagram":
            let _ = vm.revision
            let supported = desc.supportedTypes.isEmpty ? ["xbox", "playstation"] : desc.supportedTypes
            let curStyle = (desc.getValue() as? String)?.lowercased() ?? "auto"
            let resolvedLayout = desc.diagramLayout?() ?? (supported.contains(curStyle) ? curStyle : (supported.contains(vm.controllerStyle) ? vm.controllerStyle : supported[0]))
            let liveCallouts = desc.diagramCallouts?() ?? desc.callouts
            ControllerDiagramView(
                title: desc.title,
                uiStrings: vm.manifest.uiStrings,
                callouts: liveCallouts,
                supportedLayouts: supported,
                initialLayout: resolvedLayout
            )
        default:
            LabeledContent {
                Text(formattedValue)
            } label: {
                labelStack
            }
        }
    }

    private var labelStack: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(desc.title)
                .fixedSize(horizontal: false, vertical: true)
            if !desc.subtitle.isEmpty {
                Text(desc.subtitle)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
    }

    private var rebindSummaryText: String {
        let rawMap = desc.getValue()
        let count = (rawMap as? [String: Any])?.count ?? (rawMap as? [Any])?.count ?? 0
        if count > 0 {
            return ManifestLoader.uiText(
                vm.manifest.uiStrings,
                count == 1 ? "ui.rebind.count_one" : "ui.rebind.count_other",
                ["count": String(count)]
            )
        }
        if !desc.subtitle.isEmpty {
            return desc.subtitle
        }
        return vm.ui("ui.rebind.default_summary")
    }

    private var choiceIndexBinding: Binding<Int> {
        Binding(
            get: {
                let cur = desc.getValue()
                for idx in 0..<desc.choices.count {
                    if JsonValues.equals(cur, desc.choices[idx].value) { return idx }
                }
                return 0
            },
            set: { idx in
                if idx >= 0 && idx < desc.choices.count {
                    desc.setValue(desc.choices[idx].value)
                }
            }
        )
    }

    private var orderedListBody: some View {
        let items = (desc.getValue() as? [Any]) ?? []
        return VStack(alignment: .leading, spacing: 6) {
            labelStack
            if items.isEmpty {
                Text(vm.ui("ui.list.empty"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(0..<items.count, id: \.self) { idx in
                    let entry = items[idx]
                    let dict = entry as? [String: Any]
                    let label = (dict?["name"] as? String) ?? (dict?["id"] as? String) ?? String(describing: entry)
                    let sub = (dict?["subtitle"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let warn = (dict?["warning"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let isOn = JsonValues.asBool(dict?["enabled"]) ?? true
                    let itemLabels = VStack(alignment: .leading, spacing: 2) {
                        Text(label).fixedSize(horizontal: false, vertical: true)
                        if !sub.isEmpty {
                            Text(sub).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                        }
                        if !warn.isEmpty {
                            Text(warn).font(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    HStack(spacing: 8) {
                        if dict != nil {
                            Toggle(isOn: Binding(
                                get: { isOn },
                                set: { nextVal in
                                    var copy = items
                                    var itemDict = dict ?? [:]
                                    itemDict["enabled"] = nextVal
                                    copy[idx] = itemDict
                                    desc.setValue(copy)
                                }
                            )) {
                                itemLabels
                            }
                        } else {
                            itemLabels
                            Spacer()
                        }
                        Button(vm.ui("ui.list.move_up")) {
                            guard idx > 0 else { return }
                            var copy = items
                            copy.swapAt(idx, idx - 1)
                            desc.setValue(copy)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .disabled(idx == 0)
                        Button(vm.ui("ui.list.move_down")) {
                            guard idx + 1 < items.count else { return }
                            var copy = items
                            copy.swapAt(idx, idx + 1)
                            desc.setValue(copy)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .disabled(idx + 1 >= items.count)
                    }
                }
            }
        }
        .padding(.vertical, 2)
    }
}

private struct NumberControlField: View {
    let placeholder: String
    let minValue: Double
    let maxValue: Double
    let value: Any?
    let onCommit: (Any) -> Void

    @State private var text: String = ""
    @FocusState private var isFocused: Bool

    private static func format(_ val: Any?) -> String {
        if let i = val as? Int { return String(i) }
        if let d = val as? Double {
            if abs(d - d.rounded()) < 1e-9 { return String(Int(d.rounded())) }
            return String(d)
        }
        return ""
    }

    private func commitClamped() {
        guard let parsed = Double(text.trimmingCharacters(in: .whitespaces)) else {
            text = Self.format(value)
            return
        }
        let clamped = min(maxValue, max(minValue, parsed))
        if abs(clamped - clamped.rounded()) < 1e-9 {
            let iv = Int(clamped.rounded())
            text = String(iv)
            onCommit(iv)
        } else {
            text = String(clamped)
            onCommit(clamped)
        }
    }

    var body: some View {
        TextField(placeholder, text: $text)
            .textFieldStyle(.roundedBorder)
            .frame(maxWidth: 140)
            .focused($isFocused)
            .onAppear { text = Self.format(value) }
            .onChange(of: Self.format(value)) { _, next in
                if !isFocused && text != next { text = next }
            }
            .onChange(of: text) { _, next in
                guard isFocused, let parsed = Double(next.trimmingCharacters(in: .whitespaces)),
                      parsed >= minValue, parsed <= maxValue else { return }
                if abs(parsed - parsed.rounded()) < 1e-9 {
                    onCommit(Int(parsed.rounded()))
                } else {
                    onCommit(parsed)
                }
            }
            .onSubmit { commitClamped() }
            .onChange(of: isFocused) { _, focused in
                if !focused { commitClamped() }
            }
    }
}

@MainActor
private final class RebindCaptureController: ObservableObject {
    private var keyMonitor: Any? = nil
    private var padTimer: Timer? = nil

    func start(slot: String, onCapture: @escaping (String) -> Void, onCancel: @escaping () -> Void) {
        stop()
        let isGamepad = (slot == "gamepad")
        let mask: NSEvent.EventTypeMask = isGamepad
            ? [.keyDown]
            : [.keyDown, .flagsChanged, .leftMouseDown, .rightMouseDown, .otherMouseDown, .scrollWheel]
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: mask) { event in
            if event.type == .keyDown {
                if event.keyCode == 53 {
                    onCancel()
                    return nil
                }
                if isGamepad {
                    return nil
                }
                if let keyName = InputNames.fromMacKeyCode(event.keyCode) {
                    onCapture(keyName)
                }
                return nil
            }
            if event.type == .flagsChanged {
                let flags = event.modifierFlags
                let isDown: Bool
                switch event.keyCode {
                case 56, 60: isDown = flags.contains(.shift)
                case 58, 61: isDown = flags.contains(.option)
                case 59, 62: isDown = flags.contains(.control)
                case 57: isDown = flags.contains(.capsLock)
                default: isDown = false
                }
                if isDown, let keyName = InputNames.fromMacKeyCode(event.keyCode) {
                    onCapture(keyName)
                }
                return nil
            }
            if event.type == .leftMouseDown || event.type == .rightMouseDown || event.type == .otherMouseDown {
                if let btnName = InputNames.fromMacMouseButton(event.buttonNumber) {
                    onCapture(btnName)
                    return nil
                }
            }
            if event.type == .scrollWheel {
                if let wheelName = InputNames.fromMacScroll(deltaY: Double(event.scrollingDeltaY), deltaX: Double(event.scrollingDeltaX)) {
                    onCapture(wheelName)
                    return nil
                }
            }
            return event
        }

        if isGamepad {
            let initialPressed = Self.currentPressedPadButtons()
            padTimer = Timer.scheduledTimer(withTimeInterval: 0.03, repeats: true) { [weak self] _ in
                Task { @MainActor in
                    guard self != nil else { return }
                    let nowPressed = Self.currentPressedPadButtons()
                    if let newlyPressed = nowPressed.first(where: { !initialPressed.contains($0) }) {
                        onCapture(newlyPressed)
                    }
                }
            }
        }
    }

    func stop() {
        if let monitor = keyMonitor {
            NSEvent.removeMonitor(monitor)
            keyMonitor = nil
        }
        padTimer?.invalidate()
        padTimer = nil
    }

    deinit {
        if let monitor = keyMonitor {
            NSEvent.removeMonitor(monitor)
        }
        padTimer?.invalidate()
    }

    private static func currentPressedPadButtons() -> [String] {
        var pressed: [String] = []
        for controller in GCController.controllers() {
            guard let pad = controller.extendedGamepad else { continue }
            let vendor = (controller.vendorName ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let cat = controller.productCategory.trimmingCharacters(in: .whitespacesAndNewlines)
            let detectName = "\(vendor) \(cat)".trimmingCharacters(in: .whitespacesAndNewlines)
            let ctrlStyle = ControllerNavProcessor.detectControllerStyle(name: detectName)
            if ctrlStyle == "nintendo" {
                if pad.buttonA.isPressed { pressed.append("GamepadEast") }
                if pad.buttonB.isPressed { pressed.append("GamepadSouth") }
                if pad.buttonX.isPressed { pressed.append("GamepadNorth") }
                if pad.buttonY.isPressed { pressed.append("GamepadWest") }
            } else {
                if pad.buttonA.isPressed { pressed.append("GamepadSouth") }
                if pad.buttonB.isPressed { pressed.append("GamepadEast") }
                if pad.buttonX.isPressed { pressed.append("GamepadWest") }
                if pad.buttonY.isPressed { pressed.append("GamepadNorth") }
            }
            if pad.leftShoulder.isPressed { pressed.append("GamepadL1") }
            if pad.rightShoulder.isPressed { pressed.append("GamepadR1") }
            if pad.leftTrigger.isPressed { pressed.append("GamepadL2") }
            if pad.rightTrigger.isPressed { pressed.append("GamepadR2") }
            if pad.buttonMenu.isPressed { pressed.append("GamepadStart") }
            if let opts = pad.buttonOptions, opts.isPressed { pressed.append("GamepadSelect") }
            if let lsb = pad.leftThumbstickButton, lsb.isPressed { pressed.append("GamepadL3") }
            if let rsb = pad.rightThumbstickButton, rsb.isPressed { pressed.append("GamepadR3") }
            if pad.dpad.up.isPressed { pressed.append("GamepadDpadUp") }
            if pad.dpad.down.isPressed { pressed.append("GamepadDpadDown") }
            if pad.dpad.left.isPressed { pressed.append("GamepadDpadLeft") }
            if pad.dpad.right.isPressed { pressed.append("GamepadDpadRight") }
        }
        return pressed
    }
}

struct RebindSheetView: View {
    let desc: GenericControlDescriptor
    @ObservedObject var vm: LauncherViewModel
    @Environment(\.dismiss) private var dismiss

    @State private var bindings: [String: [String: String]] = [:]
    @State private var capturingKey: String? = nil
    @State private var statusText: String = ""
    @StateObject private var captureController = RebindCaptureController()

    private func loadBindings() {
        bindings = InputNames.normalizeBindingsMap(desc.getValue(), actions: desc.actions)
    }

    private func commitBinding(action: String, input: String) {
        let res = InputNames.applyBinding(bindings, actions: desc.actions, actionId: action, canonical: input)
        let padStyle = vm.session.activePromptStyle()
        if res.error == "disallowed" {
            let actLabel = desc.actions.first(where: { $0.id == action })?.label ?? action
            statusText = ManifestLoader.uiText(vm.manifest.uiStrings, "ui.rebind.disallowed_device", ["input": InputNames.displayLabel(input, style: padStyle), "action": actLabel])
            stopCapture()
            return
        }
        if res.error != nil {
            stopCapture()
            return
        }
        bindings = res.bindings
        desc.setValue(bindings)
        if let swapped = res.swappedWith {
            let otherLabel = desc.actions.first(where: { $0.id == swapped })?.label ?? swapped
            statusText = ManifestLoader.uiText(vm.manifest.uiStrings, "ui.rebind.swapped", ["input": InputNames.displayLabel(input, style: padStyle), "action": otherLabel])
        } else {
            statusText = ""
        }
        stopCapture()
    }

    private func startCapture(action: String, slot: String) {
        vm.isCapturingRebind = true
        capturingKey = "\(action):\(slot)"
        statusText = vm.ui("ui.rebind.press_prompt")
        captureController.start(
            slot: slot,
            onCapture: { input in
                commitBinding(action: action, input: input)
            },
            onCancel: {
                statusText = ""
                stopCapture()
            }
        )
    }

    private func stopCapture() {
        vm.isCapturingRebind = false
        captureController.stop()
        capturingKey = nil
    }

    var body: some View {
        let actionsToShow: [(id: String, label: String, allowedDevices: [String], allowEmpty: Bool)] = {
            if !desc.actions.isEmpty {
                return desc.actions.map { ($0.id, $0.label, $0.allowedDevices, $0.allowEmpty) }
            }
            return bindings.keys.sorted().map { ($0, $0, ["keyboard", "mouse", "wheel"], true) }
        }()
        return VStack(alignment: .leading, spacing: 12) {
            Text(desc.title).font(.headline)
            if !statusText.isEmpty {
                Text(statusText)
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            if !desc.presets.isEmpty {
                HStack(spacing: 8) {
                    ForEach(desc.presets, id: \.id) { pre in
                        Button(pre.label) {
                            stopCapture()
                            bindings = InputNames.applyPreset(desc.actions, preset: pre)
                            desc.setValue(bindings)
                            statusText = ""
                        }
                        .buttonStyle(.bordered)
                    }
                }
            }
            if actionsToShow.isEmpty {
                Text(vm.ui("ui.rebind.default_summary"))
                    .foregroundStyle(.secondary)
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(actionsToShow, id: \.id) { item in
                            HStack(spacing: 8) {
                                Text(item.label)
                                Spacer()
                                if item.allowedDevices.contains(where: { $0 == "keyboard" || $0 == "mouse" || $0 == "wheel" }) {
                                    let curKb = bindings[item.id]?["keyboard"] ?? ""
                                    let capId = "\(item.id):keyboard"
                                    Button(capturingKey == capId ? "..." : (curKb.isEmpty ? vm.ui("ui.rebind.unbound") : InputNames.displayLabel(curKb))) {
                                        startCapture(action: item.id, slot: "keyboard")
                                    }
                                    .font(.callout.monospaced())
                                    .buttonStyle(.bordered)
                                    .accessibilityLabel("\(item.label): \(vm.ui("ui.rebind.keyboard_slot"))")
                                    if item.allowEmpty {
                                        Button(vm.ui("ui.rebind.clear")) {
                                            stopCapture()
                                            bindings = InputNames.clearBinding(bindings, actions: desc.actions, actionId: item.id, slot: "keyboard")
                                            desc.setValue(bindings)
                                        }
                                        .buttonStyle(.bordered)
                                        .accessibilityLabel("\(vm.ui("ui.rebind.clear")): \(item.label) (\(vm.ui("ui.rebind.keyboard_slot")))")
                                    }
                                }
                                if item.allowedDevices.contains("gamepad") {
                                    let curPad = bindings[item.id]?["gamepad"] ?? ""
                                    let capId = "\(item.id):gamepad"
                                    let padStyle = vm.session.activePromptStyle()
                                    Button(capturingKey == capId ? "..." : (curPad.isEmpty ? vm.ui("ui.rebind.unbound") : InputNames.displayLabel(curPad, style: padStyle))) {
                                        startCapture(action: item.id, slot: "gamepad")
                                    }
                                    .font(.callout.monospaced())
                                    .buttonStyle(.bordered)
                                    .accessibilityLabel("\(item.label): \(vm.ui("ui.rebind.gamepad_slot"))")
                                    if item.allowEmpty {
                                        Button(vm.ui("ui.rebind.clear")) {
                                            stopCapture()
                                            bindings = InputNames.clearBinding(bindings, actions: desc.actions, actionId: item.id, slot: "gamepad")
                                            desc.setValue(bindings)
                                        }
                                        .buttonStyle(.bordered)
                                        .accessibilityLabel("\(vm.ui("ui.rebind.clear")): \(item.label) (\(vm.ui("ui.rebind.gamepad_slot")))")
                                    }
                                }
                            }
                        }
                    }
                }
                .frame(maxHeight: 360)
            }
            HStack {
                Spacer()
                Button(vm.ui("ui.rebind.reset")) {
                    stopCapture()
                    bindings = InputNames.defaultBindingsMap(desc.actions)
                    desc.setValue(bindings)
                    statusText = ""
                }
                .buttonStyle(.bordered)
                Button(vm.ui("ui.rebind.close")) {
                    stopCapture()
                    dismiss()
                }
                .keyboardShortcut(.cancelAction)
            }
        }
        .padding(20)
        .frame(minWidth: 460)
        .onAppear {
            loadBindings()
            vm.rebindDismissHandler = { dismiss() }
        }
        .onDisappear {
            stopCapture()
            vm.rebindDismissHandler = nil
        }
    }
}
