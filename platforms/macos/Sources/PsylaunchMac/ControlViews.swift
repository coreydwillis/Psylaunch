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
                    Button(vm.ui("ui.path.browse", fallback: "Browse")) {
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
                    Button(vm.ui("ui.path.open_folder", fallback: "Open Folder")) {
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
        case "action_row":
            LabeledContent {
                Button(desc.buttonLabel.isEmpty ? desc.title : desc.buttonLabel) {
                    vm.runAction(builtinAction: desc.builtinAction, actionId: desc.actionId)
                }
                .buttonStyle(.bordered)
            } label: {
                labelStack
            }
        case "rebind_table":
            LabeledContent {
                Button(vm.ui("ui.rebind.configure", fallback: "Configure Bindings")) {
                    showRebindSheet = true
                }
                .buttonStyle(.bordered)
            } label: {
                labelStack
            }
        case "ordered_list":
            orderedListBody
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
                Text(vm.ui("ui.list.empty", fallback: "No items configured"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(0..<items.count, id: \.self) { idx in
                    let entry = items[idx]
                    let dict = entry as? [String: Any]
                    let label = (dict?["name"] as? String) ?? (dict?["id"] as? String) ?? String(describing: entry)
                    let isOn = JsonValues.asBool(dict?["enabled"]) ?? true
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
                                Text(label).fixedSize(horizontal: false, vertical: true)
                            }
                        } else {
                            Text(label).fixedSize(horizontal: false, vertical: true)
                            Spacer()
                        }
                        Button(vm.ui("ui.list.move_up", fallback: "Move Up")) {
                            guard idx > 0 else { return }
                            var copy = items
                            copy.swapAt(idx, idx - 1)
                            desc.setValue(copy)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .disabled(idx == 0)
                        Button(vm.ui("ui.list.move_down", fallback: "Move Down")) {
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

@MainActor
private final class RebindCaptureController: ObservableObject {
    private var keyMonitor: Any? = nil
    private var padTimer: Timer? = nil

    func start(onCapture: @escaping (String) -> Void, onCancel: @escaping () -> Void) {
        stop()
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { event in
            if event.keyCode == 53 {
                onCancel()
                return nil
            }
            if let keyName = Self.keyName(for: event) {
                onCapture(keyName)
            }
            return nil
        }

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

    private static func keyName(for event: NSEvent) -> String? {
        switch event.keyCode {
        case 49: return "Space"
        case 36: return "Return"
        case 48: return "Tab"
        case 51: return "Backspace"
        case 123: return "Left"
        case 124: return "Right"
        case 125: return "Down"
        case 126: return "Up"
        default:
            let chars = (event.charactersIgnoringModifiers ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            return chars.isEmpty ? nil : chars.uppercased()
        }
    }

    private static func currentPressedPadButtons() -> [String] {
        var pressed: [String] = []
        for controller in GCController.controllers() {
            guard let pad = controller.extendedGamepad else { continue }
            if pad.buttonA.isPressed { pressed.append("PadA") }
            if pad.buttonB.isPressed { pressed.append("PadB") }
            if pad.buttonX.isPressed { pressed.append("PadX") }
            if pad.buttonY.isPressed { pressed.append("PadY") }
            if pad.leftShoulder.isPressed { pressed.append("PadLB") }
            if pad.rightShoulder.isPressed { pressed.append("PadRB") }
            if pad.leftTrigger.isPressed { pressed.append("PadLT") }
            if pad.rightTrigger.isPressed { pressed.append("PadRT") }
            if pad.buttonMenu.isPressed { pressed.append("PadStart") }
            if let opts = pad.buttonOptions, opts.isPressed { pressed.append("PadBack") }
            if let lsb = pad.leftThumbstickButton, lsb.isPressed { pressed.append("PadLStick") }
            if let rsb = pad.rightThumbstickButton, rsb.isPressed { pressed.append("PadRStick") }
            if pad.dpad.up.isPressed { pressed.append("PadDPadUp") }
            if pad.dpad.down.isPressed { pressed.append("PadDPadDown") }
            if pad.dpad.left.isPressed { pressed.append("PadDPadLeft") }
            if pad.dpad.right.isPressed { pressed.append("PadDPadRight") }
        }
        return pressed
    }
}

private struct RebindSheetView: View {
    let desc: GenericControlDescriptor
    @ObservedObject var vm: LauncherViewModel
    @Environment(\.dismiss) private var dismiss

    @State private var bindings: [String: String] = [:]
    @State private var capturingAction: String? = nil
    @State private var newActionName: String = ""
    @StateObject private var captureController = RebindCaptureController()

    private func loadBindings() {
        var parsed: [String: String] = [:]
        if let rawMap = desc.getValue() as? [String: Any] {
            for (k, v) in rawMap {
                parsed[k] = String(describing: v)
            }
        }
        bindings = parsed
    }

    private func commitBinding(action: String, input: String) {
        let prev = bindings[action] ?? ""
        for (otherAct, otherVal) in bindings where otherAct != action && otherVal == input {
            bindings[otherAct] = prev
        }
        bindings[action] = input
        desc.setValue(bindings)
        stopCapture()
    }

    private func startCapture(action: String) {
        capturingAction = action
        captureController.start(
            onCapture: { input in
                commitBinding(action: action, input: input)
            },
            onCancel: {
                stopCapture()
            }
        )
    }

    private func stopCapture() {
        captureController.stop()
        capturingAction = nil
    }

    var body: some View {
        let keys = bindings.keys.sorted()
        VStack(alignment: .leading, spacing: 12) {
            Text(desc.title).font(.headline)
            if keys.isEmpty {
                Text(vm.ui("ui.rebind.default_summary", fallback: "Default bindings"))
                    .foregroundStyle(.secondary)
            } else {
                ForEach(keys, id: \.self) { action in
                    HStack {
                        Text(action)
                        Spacer()
                        let cur = bindings[action] ?? ""
                        Button(capturingAction == action ? "..." : (cur.isEmpty ? "Unbound" : cur)) {
                            startCapture(action: action)
                        }
                        .font(.callout.monospaced())
                        .buttonStyle(.bordered)
                    }
                }
            }
            HStack(spacing: 8) {
                TextField("Action", text: $newActionName)
                    .textFieldStyle(.roundedBorder)
                Button("Add") {
                    let trimmed = newActionName.trimmingCharacters(in: .whitespacesAndNewlines)
                    guard !trimmed.isEmpty else { return }
                    if bindings[trimmed] == nil {
                        bindings[trimmed] = ""
                        desc.setValue(bindings)
                    }
                    newActionName = ""
                }
                .buttonStyle(.bordered)
            }
            HStack {
                Spacer()
                Button("Close") {
                    stopCapture()
                    dismiss()
                }
                .keyboardShortcut(.cancelAction)
            }
        }
        .padding(20)
        .frame(minWidth: 380)
        .onAppear { loadBindings() }
        .onDisappear { stopCapture() }
    }
}
