import AppKit
import GameController
import PsylaunchCore
import SwiftUI
import UniformTypeIdentifiers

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
    var bindingControlId: String? = nil
    var subtitlePreview: SubtitlePreviewSpec? = nil
    var supportedTypes: [String] = []
    var diagramLayout: (() -> String)? = nil
    var diagramCallouts: (() -> [String: String])? = nil
    var diagramExtraHints: ((String) -> [String])? = nil
    var nintendoConfirmEast: Bool = true
    var detailsPane: Bool = false
    var showConflicts: Bool = false
    var allowZipDrop: Bool = false
    var onStatus: ((String) -> Void)? = nil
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

private struct RadialWheelPreviewRow: View {
    let title: String
    let linkKey: String?
    @ObservedObject var vm: LauncherViewModel

    private var wheelEnabled: Bool {
        guard let key = linkKey, !key.isEmpty else { return true }
        let raw = (vm.session.getValue(key) as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        return raw != "" && raw != "none" && raw != "off"
    }

    private func drawWeaponIcon(ctx: inout GraphicsContext, idx: Int, cx: Double, cy: Double, r: Double, strokeColor: Color) {
        var path = Path()
        let s = r
        switch idx {
        case 0: // blade
            path.move(to: CGPoint(x: cx - s * 0.65, y: cy + s * 0.65))
            path.addLine(to: CGPoint(x: cx + s * 0.65, y: cy - s * 0.65))
            path.move(to: CGPoint(x: cx - s * 0.45, y: cy + s * 0.15))
            path.addLine(to: CGPoint(x: cx - s * 0.15, y: cy + s * 0.45))
        case 1: // pistol
            path.move(to: CGPoint(x: cx - s * 0.65, y: cy - s * 0.1))
            path.addLine(to: CGPoint(x: cx + s * 0.55, y: cy - s * 0.1))
            path.addLine(to: CGPoint(x: cx + s * 0.55, y: cy + s * 0.18))
            path.addLine(to: CGPoint(x: cx - s * 0.2, y: cy + s * 0.18))
            path.addLine(to: CGPoint(x: cx - s * 0.35, y: cy + s * 0.65))
            path.addLine(to: CGPoint(x: cx - s * 0.6, y: cy + s * 0.65))
            path.closeSubpath()
        case 2: // revolver
            let rr = s * 0.28
            path.addEllipse(in: CGRect(x: cx - s * 0.05 - rr, y: cy - s * 0.05 - rr, width: rr * 2, height: rr * 2))
            path.move(to: CGPoint(x: cx + s * 0.23, y: cy - s * 0.12))
            path.addLine(to: CGPoint(x: cx + s * 0.72, y: cy - s * 0.12))
            path.move(to: CGPoint(x: cx - s * 0.33, y: cy + s * 0.05))
            path.addLine(to: CGPoint(x: cx - s * 0.58, y: cy + s * 0.6))
        case 3: // shotgun
            path.move(to: CGPoint(x: cx - s * 0.78, y: cy + s * 0.12))
            path.addLine(to: CGPoint(x: cx + s * 0.75, y: cy - s * 0.18))
            path.move(to: CGPoint(x: cx - s * 0.75, y: cy + s * 0.3))
            path.addLine(to: CGPoint(x: cx - s * 0.25, y: cy + s * 0.2))
            path.move(to: CGPoint(x: cx + s * 0.1, y: cy + s * 0.06))
            path.addLine(to: CGPoint(x: cx + s * 0.45, y: cy - s * 0.01))
        case 4: // rifle
            path.move(to: CGPoint(x: cx - s * 0.78, y: cy + s * 0.2))
            path.addLine(to: CGPoint(x: cx + s * 0.78, y: cy - s * 0.2))
            path.move(to: CGPoint(x: cx - s * 0.1, y: cy + s * 0.03))
            path.addLine(to: CGPoint(x: cx + s * 0.02, y: cy + s * 0.52))
            path.move(to: CGPoint(x: cx - s * 0.35, y: cy + s * 0.1))
            path.addLine(to: CGPoint(x: cx - s * 0.48, y: cy + s * 0.48))
        case 5: // smg
            path.addRect(CGRect(x: cx - s * 0.55, y: cy - s * 0.22, width: s * 1.1, height: s * 0.34))
            path.move(to: CGPoint(x: cx - s * 0.2, y: cy + s * 0.12))
            path.addLine(to: CGPoint(x: cx - s * 0.2, y: cy + s * 0.62))
            path.move(to: CGPoint(x: cx + s * 0.25, y: cy + s * 0.12))
            path.addLine(to: CGPoint(x: cx + s * 0.35, y: cy + s * 0.55))
        case 6: // heavy tube
            path.addRect(CGRect(x: cx - s * 0.72, y: cy - s * 0.22, width: s * 1.44, height: s * 0.44))
            path.move(to: CGPoint(x: cx - s * 0.15, y: cy + s * 0.22))
            path.addLine(to: CGPoint(x: cx - s * 0.22, y: cy + s * 0.62))
            path.move(to: CGPoint(x: cx + s * 0.25, y: cy + s * 0.22))
            path.addLine(to: CGPoint(x: cx + s * 0.25, y: cy + s * 0.55))
        default: // lantern / grenade
            let rr = s * 0.42
            path.addEllipse(in: CGRect(x: cx - rr, y: cy + s * 0.12 - rr, width: rr * 2, height: rr * 2))
            path.move(to: CGPoint(x: cx - s * 0.2, y: cy - s * 0.32))
            path.addLine(to: CGPoint(x: cx + s * 0.2, y: cy - s * 0.32))
            path.addLine(to: CGPoint(x: cx + s * 0.15, y: cy - s * 0.58))
            path.addLine(to: CGPoint(x: cx - s * 0.15, y: cy - s * 0.58))
            path.closeSubpath()
        }
        ctx.stroke(path, with: .color(strokeColor), style: StrokeStyle(lineWidth: 1.8, lineCap: .round, lineJoin: .round))
    }

    var body: some View {
        let _ = vm.revision
        let enabled = wheelEnabled
        let rw = vm.manifest.radialWheelTheme
        let secBg = colorFromHex(rw.sectorBackground)
        let selBg = colorFromHex(rw.selectedBackground)
        let borderColor = colorFromHex(rw.border).opacity(0.9)
        let selBorderColor = colorFromHex(rw.selectedBorder)
        let iconColor = colorFromHex(rw.icon).opacity(0.92)
        let selIconColor = colorFromHex(rw.selectedIcon)
        VStack(alignment: .leading, spacing: 6) {
            if !title.isEmpty {
                Text(title).font(.headline)
            }
            ZStack {
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .fill(secBg.opacity(max(0.94, rw.sectorAlpha)))
                if !enabled {
                    Text(vm.ui("ui.radial_preview.off"))
                        .font(.callout)
                        .foregroundStyle(colorFromHex(rw.icon).opacity(0.78))
                        .multilineTextAlignment(.center)
                        .padding(12)
                } else {
                    Canvas { ctx, size in
                        let w = Double(size.width)
                        let h = Double(size.height)
                        let cx = w * 0.5
                        let cy = h * 0.5
                        let minDim = min(w, h)
                        let scale = minDim / 300.0
                        let rawDiam = minDim * (rw.diameterViewportRatio / 0.58) * 0.88
                        let diam = max(rw.minDiameter * scale, min(rw.maxDiameter * scale, rawDiam))
                        let outerR = max(44.0, min(minDim * 0.46, diam * 0.5))
                        let innerR = outerR * rw.innerRadiusRatio
                        let slotCount = max(2, min(16, rw.slotCount))
                        let lit = min(1, slotCount - 1)
                        let step = (2.0 * Double.pi) / Double(slotCount)
                        let gap = 0.04
                        let unselFill = secBg.opacity(rw.sectorAlpha)
                        let selFill = selBg.opacity(rw.selectedAlpha)
                        for i in 0..<slotCount {
                            let centerAng = -Double.pi * 0.5 + Double(i) * step
                            let a0 = centerAng - step * 0.5 + gap
                            let a1 = centerAng + step * 0.5 - gap
                            var seg = Path()
                            seg.addArc(center: CGPoint(x: cx, y: cy), radius: outerR, startAngle: .radians(a0), endAngle: .radians(a1), clockwise: false)
                            seg.addArc(center: CGPoint(x: cx, y: cy), radius: innerR, startAngle: .radians(a1), endAngle: .radians(a0), clockwise: true)
                            seg.closeSubpath()
                            ctx.fill(seg, with: .color(i == lit ? selFill : unselFill))
                            ctx.stroke(seg, with: .color(i == lit ? selBorderColor : borderColor), lineWidth: i == lit ? rw.selectedBorderWidth : 1.0)
                            let midR = (outerR + innerR) * 0.5
                            let ix = cx + cos(centerAng) * midR
                            let iy = cy + sin(centerAng) * midR
                            drawWeaponIcon(ctx: &ctx, idx: i % 8, cx: ix, cy: iy, r: min(14.0, (outerR - innerR) * 0.24), strokeColor: i == lit ? selIconColor : iconColor)
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, minHeight: 210, maxHeight: 210)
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
            let rawPath = (desc.getValue() as? String) ?? (desc.builtinAction == "choose_game_folder" && vm.editionStatus.ready ? vm.effectiveGameDir.path : "")
            let currentPath = (desc.builtinAction == "choose_game_folder" && !rawPath.isEmpty) ? GameInstaller.displayGamePath(URL(fileURLWithPath: rawPath)) : rawPath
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
        case "radial_wheel_preview":
            RadialWheelPreviewRow(title: desc.title, linkKey: desc.bindingControlId ?? desc.linkKey, vm: vm)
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
                initialLayout: resolvedLayout,
                nintendoConfirmEast: desc.nintendoConfirmEast,
                extraHintsProvider: desc.diagramExtraHints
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
        OrderedListControlView(desc: desc, vm: vm)
    }
}

private struct OrderedListControlView: View {
    let desc: GenericControlDescriptor
    @ObservedObject var vm: LauncherViewModel
    @State private var selectedModId: String? = nil

    private func itemId(_ entry: Any, _ idx: Int) -> String {
        if let dict = entry as? [String: Any], let eid = dict["id"] as? String, !eid.isEmpty {
            return eid
        }
        return "__idx_\(idx)"
    }

    private var canZipImport: Bool {
        let cap = vm.manifest.capabilities["mods"] as? [String: Any]
        return desc.allowZipDrop && (JsonValues.asBool(cap?["allowZipImport"]) == true)
    }

    private var richMode: Bool {
        desc.detailsPane || desc.showConflicts || canZipImport
    }

    private func enrichedItems(_ rawItems: [Any]) -> [Any] {
        guard desc.detailsPane || desc.showConflicts else { return rawItems }
        guard let discovered = try? ModManager.discoverMods(gameDir: vm.effectiveGameDir, manifest: vm.manifest), !discovered.isEmpty else {
            return rawItems
        }
        var byId: [String: ModPackageInfo] = [:]
        for m in discovered { byId[m.id] = m }
        return rawItems.map { entry in
            guard var dict = entry as? [String: Any],
                  let eid = dict["id"] as? String,
                  let meta = byId[eid] else {
                return entry
            }
            if ((dict["version"] as? String) ?? "").isEmpty && !meta.version.isEmpty { dict["version"] = meta.version }
            if ((dict["author"] as? String) ?? "").isEmpty && !meta.author.isEmpty { dict["author"] = meta.author }
            if ((dict["description"] as? String) ?? "").isEmpty && !meta.description.isEmpty { dict["description"] = meta.description }
            if ((dict["thumbnailPath"] as? String) ?? "").isEmpty, let tp = meta.thumbnailPath { dict["thumbnailPath"] = tp }
            if (dict["files"] as? [Any] ?? []).isEmpty && !meta.relFiles.isEmpty { dict["files"] = meta.relFiles }
            return dict
        }
    }

    private func computeConflicts(_ items: [Any]) -> [String: ModConflictSummary] {
        guard desc.showConflicts else { return [:] }
        var pkgs: [ModPackageInfo] = []
        for (idx, entry) in items.enumerated() {
            guard let dict = entry as? [String: Any] else { continue }
            let mid = itemId(entry, idx)
            let files = (dict["files"] as? [Any] ?? []).compactMap { $0 as? String }
            pkgs.append(ModPackageInfo(
                id: mid,
                name: (dict["name"] as? String) ?? mid,
                relFiles: files,
                enabled: JsonValues.asBool(dict["enabled"]) ?? true
            ))
        }
        return ModManager.computeModConflicts(pkgs)
    }

    private func handleImportURL(_ url: URL) {
        do {
            let res = try ModManager.importModZip(zipURL: url, gameDir: vm.effectiveGameDir, manifest: vm.manifest)
            let existing = (desc.getValue() as? [Any]) ?? []
            let merged = ModManager.mergeDiscoveredMods(currentItems: existing, discovered: [res.mod])
            desc.setValue(merged)
            desc.onStatus?(ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.imported", ["name": res.mod.name]))
        } catch {
            desc.onStatus?(ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.import_failed", ["reason": error.localizedDescription]))
        }
    }

    private func openZipPicker() {
        let panel = NSOpenPanel()
        panel.title = vm.ui("ui.mods.import_zip")
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.allowedContentTypes = [.zip]
        if panel.runModal() == .OK, let url = panel.url {
            handleImportURL(url)
        }
    }

    private func conflictLine(for summary: ModConflictSummary?) -> String {
        guard let s = summary, !s.conflictFiles.isEmpty else {
            return vm.ui("ui.mods.conflicts_none")
        }
        var parts = [ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.conflicts_count", ["count": String(s.conflictFiles.count)])]
        if s.winningCount > 0 {
            parts.append(ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.conflict_wins", ["count": String(s.winningCount)]))
        }
        if s.overriddenCount > 0, let winner = s.overriddenBy.keys.sorted().first.flatMap({ s.overriddenBy[$0] }) {
            parts.append(ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.conflict_overridden", ["winner": winner, "count": String(s.overriddenCount)]))
        }
        return parts.joined(separator: "\n")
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

    var body: some View {
        let rawItems = (desc.getValue() as? [Any]) ?? []
        let items = richMode ? enrichedItems(rawItems) : rawItems
        let conflicts = computeConflicts(items)

        let listColumn = VStack(alignment: .leading, spacing: 6) {
            if items.isEmpty {
                Text(vm.ui("ui.list.empty"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(0..<items.count, id: \.self) { idx in
                    let entry = items[idx]
                    let dict = entry as? [String: Any]
                    let mid = itemId(entry, idx)
                    let label = (dict?["name"] as? String) ?? (dict?["id"] as? String) ?? String(describing: entry)
                    let sub = (dict?["subtitle"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let warn = (dict?["warning"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let isOn = JsonValues.asBool(dict?["enabled"]) ?? true
                    let csum = conflicts[mid]
                    let badgeText: String = {
                        guard desc.showConflicts, let s = csum else { return "" }
                        if s.overriddenCount > 0, let winner = s.overriddenBy.keys.sorted().first.flatMap({ s.overriddenBy[$0] }) {
                            return ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.conflict_overridden", ["winner": winner, "count": String(s.overriddenCount)])
                        }
                        if s.winningCount > 0 {
                            return ManifestLoader.uiText(vm.manifest.uiStrings, "ui.mods.conflict_wins", ["count": String(s.winningCount)])
                        }
                        return ""
                    }()
                    let itemLabels = VStack(alignment: .leading, spacing: 2) {
                        Text(label).fixedSize(horizontal: false, vertical: true)
                        if !sub.isEmpty {
                            Text(sub).font(.caption).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                        }
                        if !warn.isEmpty {
                            Text(warn).font(.caption).foregroundStyle(.orange).fixedSize(horizontal: false, vertical: true)
                        }
                        if !badgeText.isEmpty {
                            Text(badgeText)
                                .font(.caption)
                                .foregroundStyle((csum?.overriddenCount ?? 0) > 0 ? Color.orange : Color.secondary)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                    HStack(spacing: 8) {
                        if dict != nil {
                            Toggle(isOn: Binding(
                                get: { isOn },
                                set: { nextVal in
                                    var copy = rawItems
                                    var itemDict = (copy[idx] as? [String: Any]) ?? [:]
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
                            var copy = rawItems
                            copy.swapAt(idx, idx - 1)
                            desc.setValue(copy)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .disabled(idx == 0)
                        Button(vm.ui("ui.list.move_down")) {
                            guard idx + 1 < rawItems.count else { return }
                            var copy = rawItems
                            copy.swapAt(idx, idx + 1)
                            desc.setValue(copy)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                        .disabled(idx + 1 >= rawItems.count)
                    }
                    .contentShape(Rectangle())
                    .onTapGesture {
                        if desc.detailsPane {
                            selectedModId = mid
                        }
                    }
                }
            }
        }

        let content = VStack(alignment: .leading, spacing: 6) {
            if canZipImport {
                HStack(alignment: .center, spacing: 8) {
                    labelStack
                    Spacer()
                    Button(vm.ui("ui.mods.import_zip")) {
                        openZipPicker()
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                }
                Text(vm.ui("ui.mods.drop_hint"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            } else {
                labelStack
            }
            if desc.detailsPane {
                HStack(alignment: .top, spacing: 12) {
                    listColumn
                        .frame(maxWidth: .infinity, alignment: .leading)
                    detailsCard(items: items, conflicts: conflicts)
                        .frame(width: 240, alignment: .topLeading)
                }
            } else {
                listColumn
            }
        }
        .padding(.vertical, 2)

        if canZipImport {
            content.onDrop(of: [.fileURL], isTargeted: nil) { providers in
                for provider in providers {
                    provider.loadItem(forTypeIdentifier: UTType.fileURL.identifier, options: nil) { item, _ in
                        var resolvedURL: URL? = nil
                        if let data = item as? Data {
                            resolvedURL = URL(dataRepresentation: data, relativeTo: nil)
                        } else if let u = item as? URL {
                            resolvedURL = u
                        }
                        guard let url = resolvedURL, url.pathExtension.lowercased() == "zip" else { return }
                        DispatchQueue.main.async {
                            handleImportURL(url)
                        }
                    }
                }
                return true
            }
        } else {
            content
        }
    }

    @ViewBuilder
    private func detailsCard(items: [Any], conflicts: [String: ModConflictSummary]) -> some View {
        let match: (Int, [String: Any])? = {
            guard let sel = selectedModId else { return nil }
            for (idx, entry) in items.enumerated() {
                if itemId(entry, idx) == sel, let dict = entry as? [String: Any] {
                    return (idx, dict)
                }
            }
            return nil
        }()
        VStack(alignment: .leading, spacing: 6) {
            Text(vm.ui("ui.mods.details_title"))
                .font(.headline)
            if let (idx, dict) = match {
                let mid = itemId(dict, idx)
                if let thumbRaw = dict["thumbnailPath"] as? String,
                   ModManager.isSafeModThumbnail(path: thumbRaw, gameDir: vm.effectiveGameDir, manifest: vm.manifest),
                   let img = NSImage(contentsOfFile: thumbRaw) {
                    Image(nsImage: img)
                        .resizable()
                        .aspectRatio(contentMode: .fill)
                        .frame(width: 64, height: 64)
                        .clipped()
                        .cornerRadius(6)
                }
                Text((dict["name"] as? String) ?? mid)
                    .font(.subheadline.weight(.semibold))
                    .fixedSize(horizontal: false, vertical: true)
                let author = ((dict["author"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let version = ((dict["version"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                if !author.isEmpty || !version.isEmpty {
                    Text(ManifestLoader.uiText(
                        vm.manifest.uiStrings,
                        "ui.mods.author_version",
                        ["author": author.isEmpty ? "-" : author, "version": version.isEmpty ? "-" : version]
                    ))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
                }
                let descText = ((dict["description"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                Text(descText.isEmpty ? vm.ui("ui.mods.no_description") : descText)
                    .font(.caption)
                    .fixedSize(horizontal: false, vertical: true)
                if desc.showConflicts {
                    let s = conflicts[mid]
                    Text(conflictLine(for: s))
                        .font(.caption)
                        .foregroundStyle((s?.overriddenCount ?? 0) > 0 ? Color.orange : Color.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                }
            } else {
                Text(vm.ui("ui.mods.select_prompt"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .padding(10)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 8).fill(Color.secondary.opacity(0.08)))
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

    func start(
        slot: String,
        style: String,
        nintendoConfirmEast: Bool,
        onCapture: @escaping (String) -> Void,
        onCancel: @escaping () -> Void
    ) {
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

        var held = Set(Self.currentPressedPadButtons())
        padTimer = Timer.scheduledTimer(withTimeInterval: 0.03, repeats: true) { [weak self] _ in
            Task { @MainActor in
                guard self != nil else { return }
                let nowPressed = Self.currentPressedPadButtons()
                let nowSet = Set(nowPressed)
                held.formIntersection(nowSet)
                if let newlyPressed = nowPressed.first(where: { !held.contains($0) }) {
                    held = nowSet
                    if !isGamepad {
                        if ControllerNavProcessor.isCancelInput(newlyPressed, style: style, nintendoConfirmEast: nintendoConfirmEast) {
                            onCancel()
                        }
                        return
                    }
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
            style: vm.session.activePromptStyle(),
            nintendoConfirmEast: vm.manifest.nintendoConfirmEast,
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
        captureController.stop()
        capturingKey = nil
        if vm.isCapturingRebind {
            vm.syncControllerAfterCapture()
        }
        vm.isCapturingRebind = false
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
                    .lineLimit(nil)
                    .fixedSize(horizontal: false, vertical: true)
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
                                    .lineLimit(nil)
                                    .fixedSize(horizontal: false, vertical: true)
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
