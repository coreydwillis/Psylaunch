import AppKit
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
            .accessibilityIdentifier(desc.id)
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

private struct RebindSheetView: View {
    let desc: GenericControlDescriptor
    @ObservedObject var vm: LauncherViewModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let rawMap = (desc.getValue() as? [String: Any]) ?? [:]
        let keys = rawMap.keys.sorted()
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
                        Text(String(describing: rawMap[action] ?? ""))
                            .font(.callout.monospaced())
                            .foregroundStyle(.secondary)
                    }
                }
            }
            HStack {
                Spacer()
                Button(vm.ui("ui.home.menu", fallback: "Menu")) { dismiss() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(20)
        .frame(minWidth: 360)
    }
}
