import PsylaunchCore
import SwiftUI

private let validControllerLayouts = ["xbox", "playstation", "nintendo"]

private func normalizeLayouts(_ supported: [String]?) -> [String] {
    var out: [String] = []
    if let supported {
        for item in supported {
            let low = item.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            if validControllerLayouts.contains(low) && !out.contains(low) {
                out.append(low)
            }
        }
    }
    return out.isEmpty ? ["xbox", "playstation"] : out
}

struct ControllerDiagramView: View {
    let title: String
    let uiStrings: [String: String]
    let callouts: [String: String]
    let supportedLayouts: [String]
    let activeLayoutBinding: String
    let nintendoConfirmEast: Bool
    let extraHintsProvider: ((String) -> [String])?
    @State private var selectedLayout: String
    @Environment(\.colorScheme) private var colorScheme
    @Environment(\.self) private var environment

    private var selectedPillForeground: Color {
        let resolved = Color.accentColor.resolve(in: environment)
        let luminance = 0.2126 * Double(resolved.linearRed)
            + 0.7152 * Double(resolved.linearGreen)
            + 0.0722 * Double(resolved.linearBlue)
        return luminance > 0.35 ? .black : .white
    }

    init(
        title: String,
        uiStrings: [String: String],
        callouts: [String: String],
        supportedLayouts: [String]? = nil,
        initialLayout: String = "xbox",
        nintendoConfirmEast: Bool = true,
        extraHintsProvider: ((String) -> [String])? = nil
    ) {
        let layouts = normalizeLayouts(supportedLayouts)
        let initLow = initialLayout.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let resolved = layouts.contains(initLow) ? initLow : layouts[0]
        self.title = title
        self.uiStrings = uiStrings
        self.callouts = callouts
        self.supportedLayouts = layouts
        self.activeLayoutBinding = resolved
        self.nintendoConfirmEast = nintendoConfirmEast
        self.extraHintsProvider = extraHintsProvider
        self._selectedLayout = State(initialValue: resolved)
    }

    private func ui(_ key: String) -> String {
        ManifestLoader.uiText(uiStrings, key)
    }

    private func layoutLabelKey(_ layout: String) -> String {
        switch layout {
        case "playstation": return "ui.controller.layout_playstation"
        case "nintendo": return "ui.controller.layout_nintendo"
        default: return "ui.controller.layout_xbox"
        }
    }

    private func hintKey(_ layout: String) -> String {
        switch layout {
        case "playstation": return "ui.controller.diagram_hint_ps"
        case "nintendo": return nintendoConfirmEast ? "ui.controller.diagram_hint_nintendo" : "ui.controller.diagram_hint_nintendo_south"
        default: return "ui.controller.diagram_hint_xbox"
        }
    }

    private func slotKeys(_ layout: String) -> [String: String] {
        switch layout {
        case "playstation":
            return [
                "L2": "ui.controller.slot_l2_ps",
                "L1": "ui.controller.slot_l1_ps",
                "View": "ui.controller.slot_view_ps",
                "LeftStick": "ui.controller.slot_left_stick",
                "Dpad": "ui.controller.slot_dpad",
                "R2": "ui.controller.slot_r2_ps",
                "R1": "ui.controller.slot_r1_ps",
                "Menu": "ui.controller.slot_menu_ps",
                "Face": "ui.controller.slot_face_ps",
                "RightStick": "ui.controller.slot_right_stick",
            ]
        case "nintendo":
            return [
                "L2": "ui.controller.slot_l2_nintendo",
                "L1": "ui.controller.slot_l1_nintendo",
                "View": "ui.controller.slot_view_nintendo",
                "LeftStick": "ui.controller.slot_left_stick_nintendo",
                "Dpad": "ui.controller.slot_dpad",
                "R2": "ui.controller.slot_r2_nintendo",
                "R1": "ui.controller.slot_r1_nintendo",
                "Menu": "ui.controller.slot_menu_nintendo",
                "Face": "ui.controller.slot_face_nintendo",
                "RightStick": "ui.controller.slot_right_stick_nintendo",
            ]
        default:
            return [
                "L2": "ui.controller.slot_l2_xbox",
                "L1": "ui.controller.slot_l1_xbox",
                "View": "ui.controller.slot_view_xbox",
                "LeftStick": "ui.controller.slot_left_stick",
                "Dpad": "ui.controller.slot_dpad",
                "R2": "ui.controller.slot_r2_xbox",
                "R1": "ui.controller.slot_r1_xbox",
                "Menu": "ui.controller.slot_menu_xbox",
                "Face": "ui.controller.slot_face_xbox",
                "RightStick": "ui.controller.slot_right_stick",
            ]
        }
    }

    private var accessibleSummary: String {
        let lay = supportedLayouts.contains(selectedLayout) ? selectedLayout : supportedLayouts[0]
        let sk = slotKeys(lay)
        let layoutLbl = ui(layoutLabelKey(lay))
        let order = ["L2", "L1", "View", "LeftStick", "Dpad", "R2", "R1", "Menu", "Face", "RightStick"]
        let parts = order.map { slot in
            "\(ui(sk[slot] ?? "")) \(callouts[slot] ?? "")".trimmingCharacters(in: .whitespaces)
        }
        return "\(title.isEmpty ? ui("ui.controller.diagram_title") : title): \(layoutLbl). \(parts.joined(separator: ", "))"
    }

    var body: some View {
        let lay = supportedLayouts.contains(selectedLayout) ? selectedLayout : supportedLayouts[0]
        let dark = colorScheme == .dark

        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 6) {
                Text(title.isEmpty ? ui("ui.controller.diagram_title") : title)
                    .font(.headline)
                Spacer()
                if supportedLayouts.count > 1 {
                    HStack(spacing: 4) {
                        ForEach(supportedLayouts, id: \.self) { opt in
                            Button {
                                selectedLayout = opt
                            } label: {
                                Text(ui(layoutLabelKey(opt)))
                                    .font(.caption.weight(.semibold))
                                    .padding(.horizontal, 10)
                                    .padding(.vertical, 4)
                                    .foregroundStyle(lay == opt ? selectedPillForeground : Color.primary)
                                    .background(
                                        RoundedRectangle(cornerRadius: 6)
                                            .fill(lay == opt ? Color.accentColor : Color.primary.opacity(dark ? 0.14 : 0.08))
                                    )
                                    .overlay(
                                        RoundedRectangle(cornerRadius: 6)
                                            .stroke(lay == opt ? Color.clear : Color.primary.opacity(dark ? 0.18 : 0.16), lineWidth: 1)
                                    )
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(lay == opt ? .isSelected : [])
                        }
                    }
                }
            }

            Canvas { ctx, size in
                let w = size.width
                let h = size.height
                let cx = w * 0.5
                let cy = h * 0.46
                let scale = max(0.5, min(w / 650.0, h / 230.0))
                let ps = lay == "playstation"
                let nin = lay == "nintendo"

                func P(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
                    CGPoint(x: cx + x * scale, y: cy + y * scale)
                }

                let bodyTop = dark
                    ? Color(red: 62/255, green: 62/255, blue: 74/255)
                    : Color(red: 246/255, green: 247/255, blue: 251/255)
                let bodyBot = dark
                    ? Color(red: 36/255, green: 36/255, blue: 44/255)
                    : Color(red: 218/255, green: 222/255, blue: 232/255)
                let bodyStroke = dark
                    ? Color(red: 108/255, green: 108/255, blue: 126/255)
                    : Color(red: 150/255, green: 156/255, blue: 172/255)
                let trimFill = dark
                    ? Color(red: 28/255, green: 28/255, blue: 34/255).opacity(0.49)
                    : Color(red: 46/255, green: 48/255, blue: 58/255).opacity(0.82)
                let gripFill = dark
                    ? Color(red: 32/255, green: 34/255, blue: 42/255).opacity(0.67)
                    : Color(red: 68/255, green: 72/255, blue: 84/255).opacity(0.75)
                let wellFill = dark
                    ? Color(red: 24/255, green: 24/255, blue: 30/255)
                    : Color(red: 202/255, green: 207/255, blue: 218/255)
                let faceFill = dark
                    ? Color(red: 24/255, green: 24/255, blue: 30/255)
                    : Color(red: 46/255, green: 50/255, blue: 60/255)
                let bumpFill = dark
                    ? Color(red: 50/255, green: 50/255, blue: 62/255)
                    : Color(red: 212/255, green: 216/255, blue: 228/255)
                let capTop = dark
                    ? Color(red: 84/255, green: 84/255, blue: 98/255)
                    : Color(red: 250/255, green: 251/255, blue: 254/255)
                let capBot = dark
                    ? Color(red: 52/255, green: 52/255, blue: 62/255)
                    : Color(red: 222/255, green: 226/255, blue: 236/255)
                let capStroke = dark
                    ? Color(red: 132/255, green: 132/255, blue: 152/255)
                    : Color(red: 138/255, green: 144/255, blue: 160/255)
                let lineCol = dark
                    ? Color(red: 115/255, green: 115/255, blue: 134/255)
                    : Color(red: 142/255, green: 148/255, blue: 164/255)
                let shadowCol = dark
                    ? Color.black.opacity(0.24)
                    : Color(red: 20/255, green: 25/255, blue: 40/255).opacity(0.12)
                let guideFill = dark
                    ? Color(red: 40/255, green: 40/255, blue: 48/255)
                    : Color(red: 248/255, green: 250/255, blue: 254/255)
                let titleCol = dark
                    ? Color(red: 238/255, green: 241/255, blue: 246/255)
                    : Color(red: 30/255, green: 34/255, blue: 44/255)
                let subCol = dark
                    ? Color(red: 176/255, green: 182/255, blue: 196/255)
                    : Color(red: 94/255, green: 100/255, blue: 114/255)

                func buildBody(dy: CGFloat = 0) -> Path {
                    func Q(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
                        CGPoint(x: cx + x * scale, y: cy + (y + dy) * scale)
                    }
                    var body = Path()
                    if ps {
                        body.move(to: Q(-44, -54))
                        body.addCurve(to: Q(44, -54), control1: Q(-18, -54), control2: Q(18, -54))
                        body.addCurve(to: Q(102, -18), control1: Q(72, -52), control2: Q(96, -44))
                        body.addCurve(to: Q(108, 74), control1: Q(116, 20), control2: Q(124, 56))
                        body.addCurve(to: Q(66, 52), control1: Q(96, 82), control2: Q(78, 76))
                        body.addCurve(to: Q(28, 32), control1: Q(58, 36), control2: Q(44, 32))
                        body.addCurve(to: Q(-28, 32), control1: Q(10, 32), control2: Q(-10, 32))
                        body.addCurve(to: Q(-66, 52), control1: Q(-44, 32), control2: Q(-58, 36))
                        body.addCurve(to: Q(-108, 74), control1: Q(-78, 76), control2: Q(-96, 82))
                        body.addCurve(to: Q(-102, -18), control1: Q(-124, 56), control2: Q(-116, 20))
                        body.addCurve(to: Q(-44, -54), control1: Q(-96, -44), control2: Q(-72, -52))
                    } else if nin {
                        body.move(to: Q(-46, -52))
                        body.addCurve(to: Q(46, -52), control1: Q(-18, -55), control2: Q(18, -55))
                        body.addCurve(to: Q(102, -14), control1: Q(76, -49), control2: Q(96, -38))
                        body.addCurve(to: Q(103, 69), control1: Q(112, 18), control2: Q(118, 52))
                        body.addCurve(to: Q(65, 62), control1: Q(92, 81), control2: Q(76, 77))
                        body.addCurve(to: Q(34, 42), control1: Q(56, 50), control2: Q(46, 44))
                        body.addCurve(to: Q(-34, 42), control1: Q(14, 41), control2: Q(-14, 41))
                        body.addCurve(to: Q(-65, 62), control1: Q(-46, 44), control2: Q(-56, 50))
                        body.addCurve(to: Q(-103, 69), control1: Q(-76, 77), control2: Q(-92, 81))
                        body.addCurve(to: Q(-102, -14), control1: Q(-118, 52), control2: Q(-112, 18))
                        body.addCurve(to: Q(-46, -52), control1: Q(-96, -38), control2: Q(-76, -49))
                    } else {
                        body.move(to: Q(-42, -54))
                        body.addCurve(to: Q(42, -54), control1: Q(-16, -58), control2: Q(16, -58))
                        body.addCurve(to: Q(98, -20), control1: Q(68, -52), control2: Q(90, -44))
                        body.addCurve(to: Q(108, 72), control1: Q(112, 16), control2: Q(122, 54))
                        body.addCurve(to: Q(68, 62), control1: Q(98, 82), control2: Q(80, 78))
                        body.addCurve(to: Q(38, 41), control1: Q(59, 50), control2: Q(50, 43))
                        body.addCurve(to: Q(-38, 41), control1: Q(16, 39), control2: Q(-16, 39))
                        body.addCurve(to: Q(-68, 62), control1: Q(-50, 43), control2: Q(-59, 50))
                        body.addCurve(to: Q(-108, 72), control1: Q(-80, 78), control2: Q(-98, 82))
                        body.addCurve(to: Q(-98, -20), control1: Q(-122, 54), control2: Q(-112, 16))
                        body.addCurve(to: Q(-42, -54), control1: Q(-90, -44), control2: Q(-68, -52))
                    }
                    body.closeSubpath()
                    return body
                }

                func shoulder(_ x0: CGFloat, _ x1: CGFloat, _ y0: CGFloat, _ y1: CGFloat, _ fill: Color) {
                    var p = Path()
                    let xm = (x0 + x1) * 0.5
                    p.move(to: P(x0, y1))
                    p.addCurve(to: P(x1, y1), control1: P(x0 + 2, y0), control2: P(x1 - 2, y0))
                    p.addLine(to: P(xm, y1))
                    p.closeSubpath()
                    ctx.fill(p, with: .color(fill))
                    ctx.stroke(p, with: .color(bodyStroke), lineWidth: 1.2 * scale)
                }

                func drawPill(_ c: CGPoint, _ pw: CGFloat, _ ph: CGFloat, _ angleDeg: CGFloat) {
                    var pillCtx = ctx
                    pillCtx.translateBy(x: c.x, y: c.y)
                    if angleDeg != 0 {
                        pillCtx.rotate(by: .degrees(Double(angleDeg)))
                    }
                    let rect = CGRect(x: -pw * 0.5, y: -ph * 0.5, width: pw, height: ph)
                    let p = Path(roundedRect: rect, cornerRadius: min(pw, ph) * 0.5)
                    pillCtx.fill(p, with: .color(capTop))
                    pillCtx.stroke(p, with: .color(capStroke), lineWidth: 1.0 * scale)
                }

                shoulder(-78, -44, -66, -54, wellFill)
                shoulder(44, 78, -66, -54, wellFill)
                shoulder(-86, -38, -58, -44, bumpFill)
                shoulder(38, 86, -58, -44, bumpFill)

                ctx.fill(buildBody(dy: 3.5), with: .color(shadowCol))
                let bodyPath = buildBody()
                ctx.fill(
                    bodyPath,
                    with: .linearGradient(
                        Gradient(colors: [bodyTop, bodyBot]),
                        startPoint: CGPoint(x: cx, y: cy - 58 * scale),
                        endPoint: CGPoint(x: cx, y: cy + 82 * scale)
                    )
                )

                ctx.drawLayer { layer in
                    layer.clip(to: bodyPath)
                    if ps {
                        var trim = Path()
                        trim.move(to: P(-44, -10))
                        trim.addCurve(to: P(44, -10), control1: P(-24, -6), control2: P(24, -6))
                        trim.addCurve(to: P(64, 38), control1: P(62, -4), control2: P(72, 20))
                        trim.addCurve(to: P(0, 32), control1: P(48, 32), control2: P(24, 32))
                        trim.addCurve(to: P(-64, 38), control1: P(-24, 32), control2: P(-48, 32))
                        trim.addCurve(to: P(-44, -10), control1: P(-72, 20), control2: P(-62, -4))
                        trim.closeSubpath()
                        layer.fill(trim, with: .color(trimFill))
                    } else if nin {
                        for side in [-1.0, 1.0] as [CGFloat] {
                            var grip = Path()
                            grip.move(to: P(side * 76, -16))
                            grip.addCurve(to: P(side * 114, 76), control1: P(side * 96, -12), control2: P(side * 116, 20))
                            grip.addLine(to: P(side * 66, 76))
                            grip.addCurve(to: P(side * 76, -16), control1: P(side * 64, 36), control2: P(side * 66, 4))
                            grip.closeSubpath()
                            layer.fill(grip, with: .color(gripFill))
                        }
                    }
                }
                ctx.stroke(bodyPath, with: .color(bodyStroke), lineWidth: 1.6 * scale)

                let ltPt = P(-60, -60)
                let lbPt = P(-62, -50)
                let rtPt = P(60, -60)
                let rbPt = P(62, -50)
                let viewPt = ps ? P(-43, -34) : (nin ? P(-21, -28) : P(-18, -18))
                let menuPt = ps ? P(43, -34) : (nin ? P(21, -28) : P(18, -18))
                let lsPt = ps ? P(-36, 12) : P(-54, -14)
                let dpadPt = ps ? P(-66, -16) : P(-30, 18)
                let facePt = ps ? P(66, -16) : P(54, -14)
                let rsPt = ps ? P(36, 12) : P(30, 18)

                if ps {
                    var tp = Path()
                    tp.addLines([P(-34, -52), P(34, -52), P(29, -18), P(-29, -18)])
                    tp.closeSubpath()
                    ctx.fill(tp, with: .color(wellFill))
                    ctx.stroke(tp, with: .color(.accentColor), lineWidth: 1.5 * scale)
                    drawPill(viewPt, 5 * scale, 10 * scale, -14)
                    drawPill(menuPt, 5 * scale, 10 * scale, 14)
                    let psb = P(0, 12)
                    let r = 6 * scale
                    let psRect = CGRect(x: psb.x - r, y: psb.y - r, width: r * 2, height: r * 2)
                    ctx.fill(Path(ellipseIn: psRect), with: .color(capTop))
                    ctx.stroke(Path(ellipseIn: psRect), with: .color(capStroke), lineWidth: 1.0 * scale)
                    for rowI in 0..<2 {
                        for colI in -2...2 {
                            let dp = P(CGFloat(colI) * 3.8, -6.0 + CGFloat(rowI) * 3.5)
                            let dr = 0.9 * scale
                            ctx.fill(Path(ellipseIn: CGRect(x: dp.x - dr, y: dp.y - dr, width: dr * 2, height: dr * 2)), with: .color(bodyStroke))
                        }
                    }
                } else if nin {
                    drawPill(viewPt, 10 * scale, 5.2 * scale, 0)
                    drawPill(menuPt, 10 * scale, 5.2 * scale, 0)
                    for (pt, sym) in [(viewPt, "-"), (menuPt, "+")] {
                        ctx.draw(Text(sym).font(.system(size: max(6.5, 7.5 * scale), weight: .bold)).foregroundColor(titleCol), at: pt)
                    }

                    let capPt = P(-14, -8)
                    let capRect = CGRect(x: capPt.x - 4.8 * scale, y: capPt.y - 4.8 * scale, width: 9.6 * scale, height: 9.6 * scale)
                    let capPath = Path(roundedRect: capRect, cornerRadius: 2.0 * scale)
                    ctx.fill(capPath, with: .color(capTop))
                    ctx.stroke(capPath, with: .color(capStroke), lineWidth: 1.0 * scale)

                    let homePt = P(14, -8)
                    let hr = 5.6 * scale
                    let homeRect = CGRect(x: homePt.x - hr, y: homePt.y - hr, width: hr * 2, height: hr * 2)
                    ctx.fill(Path(ellipseIn: homeRect), with: .color(guideFill))
                    ctx.stroke(Path(ellipseIn: homeRect), with: .color(.accentColor), lineWidth: 1.4 * scale)
                } else {
                    let g = P(0, -38)
                    let r = 10.0 * scale
                    let rect = CGRect(x: g.x - r, y: g.y - r, width: r * 2, height: r * 2)
                    ctx.fill(Path(ellipseIn: rect), with: .color(guideFill))
                    ctx.stroke(Path(ellipseIn: rect), with: .color(.accentColor), lineWidth: 1.8 * scale)
                    for pt in [viewPt, menuPt] {
                        let sr = 5.2 * scale
                        let sRect = CGRect(x: pt.x - sr, y: pt.y - sr, width: sr * 2, height: sr * 2)
                        ctx.fill(Path(ellipseIn: sRect), with: .color(capTop))
                        ctx.stroke(Path(ellipseIn: sRect), with: .color(capStroke), lineWidth: 1.0 * scale)
                    }
                    drawPill(P(0, -6), 9 * scale, 4.5 * scale, 0)
                }

                for pt in [lsPt, rsPt] {
                    let rw = 16.5 * scale
                    let rc = 11.2 * scale
                    let rr = 7.4 * scale
                    let wellRect = CGRect(x: pt.x - rw, y: pt.y - rw, width: rw * 2, height: rw * 2)
                    ctx.fill(Path(ellipseIn: wellRect), with: .color(wellFill))
                    ctx.stroke(Path(ellipseIn: wellRect), with: .color(capStroke.opacity(0.36)), lineWidth: 1.0 * scale)
                    let cap = CGRect(x: pt.x - rc, y: pt.y - rc, width: rc * 2, height: rc * 2)
                    ctx.fill(
                        Path(ellipseIn: cap),
                        with: .linearGradient(
                            Gradient(colors: [capTop, capBot]),
                            startPoint: CGPoint(x: pt.x, y: pt.y - rc),
                            endPoint: CGPoint(x: pt.x, y: pt.y + rc)
                        )
                    )
                    ctx.stroke(Path(ellipseIn: cap), with: .color(capStroke), lineWidth: 1.2 * scale)
                    let ringRect = CGRect(x: pt.x - rr, y: pt.y - rr, width: rr * 2, height: rr * 2)
                    ctx.stroke(Path(ellipseIn: ringRect), with: .color(capStroke.opacity(0.38)), lineWidth: 1.0 * scale)
                }

                if ps {
                    let arrows: [[(CGFloat, CGFloat)]] = [
                        [(-4.5, -14), (4.5, -14), (4.5, -6.5), (0, -2.5), (-4.5, -6.5)],
                        [(-4.5, 14), (4.5, 14), (4.5, 6.5), (0, 2.5), (-4.5, 6.5)],
                        [(-14, -4.5), (-14, 4.5), (-6.5, 4.5), (-2.5, 0), (-6.5, -4.5)],
                        [(14, -4.5), (14, 4.5), (6.5, 4.5), (2.5, 0), (6.5, -4.5)],
                    ]
                    for poly in arrows {
                        var ap = Path()
                        ap.addLines(poly.map { CGPoint(x: dpadPt.x + $0.0 * scale, y: dpadPt.y + $0.1 * scale) })
                        ap.closeSubpath()
                        ctx.fill(ap, with: .color(capTop))
                        ctx.stroke(ap, with: .color(capStroke), lineWidth: 1.0 * scale)
                    }
                } else {
                    let dish = 15.5 * scale
                    let dRect = CGRect(x: dpadPt.x - dish, y: dpadPt.y - dish, width: dish * 2, height: dish * 2)
                    ctx.fill(Path(ellipseIn: dRect), with: .color(wellFill))
                    ctx.stroke(Path(ellipseIn: dRect), with: .color(capStroke.opacity(0.40)), lineWidth: 1.0 * scale)
                    let a = 4.6 * scale
                    let b = 12.2 * scale
                    var cross = Path()
                    cross.addLines([
                        CGPoint(x: dpadPt.x - a, y: dpadPt.y - b), CGPoint(x: dpadPt.x + a, y: dpadPt.y - b),
                        CGPoint(x: dpadPt.x + a, y: dpadPt.y - a), CGPoint(x: dpadPt.x + b, y: dpadPt.y - a),
                        CGPoint(x: dpadPt.x + b, y: dpadPt.y + a), CGPoint(x: dpadPt.x + a, y: dpadPt.y + a),
                        CGPoint(x: dpadPt.x + a, y: dpadPt.y + b), CGPoint(x: dpadPt.x - a, y: dpadPt.y + b),
                        CGPoint(x: dpadPt.x - a, y: dpadPt.y + a), CGPoint(x: dpadPt.x - b, y: dpadPt.y + a),
                        CGPoint(x: dpadPt.x - b, y: dpadPt.y - a), CGPoint(x: dpadPt.x - a, y: dpadPt.y - a),
                    ])
                    cross.closeSubpath()
                    ctx.fill(cross, with: .color(capTop))
                    ctx.stroke(cross, with: .color(capStroke), lineWidth: 1.0 * scale)
                }

                let fd = 13.5 * scale
                let faces: [(CGFloat, CGFloat, String, Color)]
                if ps {
                    faces = [
                        (facePt.x, facePt.y - fd, "△", Color(red: 64/255, green: 214/255, blue: 178/255)),
                        (facePt.x - fd, facePt.y, "□", Color(red: 228/255, green: 128/255, blue: 210/255)),
                        (facePt.x + fd, facePt.y, "○", Color(red: 238/255, green: 108/255, blue: 118/255)),
                        (facePt.x, facePt.y + fd, "×", Color(red: 116/255, green: 168/255, blue: 246/255)),
                    ]
                } else if nin {
                    faces = [
                        (facePt.x, facePt.y - fd, "X", Color(red: 91/255, green: 143/255, blue: 249/255)),
                        (facePt.x - fd, facePt.y, "Y", Color(red: 92/255, green: 205/255, blue: 118/255)),
                        (facePt.x + fd, facePt.y, "A", Color(red: 235/255, green: 95/255, blue: 105/255)),
                        (facePt.x, facePt.y + fd, "B", Color(red: 240/255, green: 200/255, blue: 72/255)),
                    ]
                } else {
                    faces = [
                        (facePt.x, facePt.y - fd, "Y", Color(red: 240/255, green: 200/255, blue: 72/255)),
                        (facePt.x - fd, facePt.y, "X", Color(red: 90/255, green: 165/255, blue: 245/255)),
                        (facePt.x + fd, facePt.y, "B", Color(red: 235/255, green: 95/255, blue: 105/255)),
                        (facePt.x, facePt.y + fd, "A", Color(red: 92/255, green: 205/255, blue: 118/255)),
                    ]
                }
                let fr = 7.2 * scale
                for (fx, fy, glyph, col) in faces {
                    let rect = CGRect(x: fx - fr, y: fy - fr, width: fr * 2, height: fr * 2)
                    ctx.fill(Path(ellipseIn: rect), with: .color(faceFill))
                    ctx.stroke(Path(ellipseIn: rect), with: .color(col.opacity(dark ? 0.85 : 0.95)), lineWidth: 1.4 * scale)
                    ctx.draw(Text(glyph).font(.system(size: max(7.5, 8.8 * scale), weight: .bold)).foregroundColor(col), at: CGPoint(x: fx, y: fy))
                }

                let sk = slotKeys(lay)
                let leftX = cx - 124 * scale
                let rightX = cx + 124 * scale
                let leftItems: [(CGPoint, CGFloat, String, String)] = [
                    (ltPt, cy - 68 * scale, ui(sk["L2"] ?? ""), callouts["L2"] ?? ""),
                    (lbPt, cy - 34 * scale, ui(sk["L1"] ?? ""), callouts["L1"] ?? ""),
                    (viewPt, cy, ui(sk["View"] ?? ""), callouts["View"] ?? ""),
                    (lsPt, cy + 35 * scale, ui(sk["LeftStick"] ?? ""), callouts["LeftStick"] ?? ""),
                    (dpadPt, cy + 72 * scale, ui(sk["Dpad"] ?? ""), callouts["Dpad"] ?? ""),
                ]
                let rightItems: [(CGPoint, CGFloat, String, String)] = [
                    (rtPt, cy - 68 * scale, ui(sk["R2"] ?? ""), callouts["R2"] ?? ""),
                    (rbPt, cy - 34 * scale, ui(sk["R1"] ?? ""), callouts["R1"] ?? ""),
                    (menuPt, cy, ui(sk["Menu"] ?? ""), callouts["Menu"] ?? ""),
                    (facePt, cy + 35 * scale, ui(sk["Face"] ?? ""), callouts["Face"] ?? ""),
                    (rsPt, cy + 72 * scale, ui(sk["RightStick"] ?? ""), callouts["RightStick"] ?? ""),
                ]

                let ellipsis = "..."
                func measureSub(_ s: String, _ fontSize: CGFloat) -> CGFloat {
                    ctx.resolve(Text(s).font(.system(size: fontSize))).measure(in: CGSize(width: CGFloat.greatestFiniteMagnitude, height: 100)).width
                }
                func truncateToWidth(_ s: String, _ fontSize: CGFloat, _ maxW: CGFloat) -> String {
                    if maxW <= 12 || measureSub(s, fontSize) <= maxW { return s }
                    let chars = Array(s)
                    var lo = 0
                    var hi = chars.count
                    var best = ellipsis
                    while lo <= hi {
                        let mid = (lo + hi) / 2
                        let cand = String(chars[0..<mid]).trimmingCharacters(in: .whitespaces) + ellipsis
                        if measureSub(cand, fontSize) <= maxW {
                            best = cand
                            lo = mid + 1
                        } else {
                            hi = mid - 1
                        }
                    }
                    return best
                }
                func wrapCalloutLines(_ text: String, _ fontSize: CGFloat, _ maxW: CGFloat) -> [String] {
                    if text.isEmpty { return [] }
                    if maxW <= 12 || measureSub(text, fontSize) <= maxW { return [text] }
                    var tokens = text.split(separator: " ").map(String.init)
                    if tokens.count <= 1 {
                        for sep in ["/", "·"] {
                            if text.contains(sep) {
                                let parts = text.components(separatedBy: sep).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
                                if parts.count > 1 {
                                    tokens = parts.dropLast().map { "\($0) \(sep)" } + [parts.last!]
                                    break
                                }
                            }
                        }
                    }
                    var lines: [String] = []
                    var cur = ""
                    for i in 0..<tokens.count {
                        let tok = tokens[i]
                        let cand = cur.isEmpty ? tok : "\(cur) \(tok)"
                        if measureSub(cand, fontSize) <= maxW {
                            cur = cand
                            continue
                        }
                        if cur.isEmpty {
                            if lines.count >= 1 {
                                return lines + [truncateToWidth(tokens[i...].joined(separator: " "), fontSize, maxW)]
                            }
                            lines.append(truncateToWidth(tok, fontSize, maxW))
                        } else {
                            lines.append(cur)
                            if lines.count >= 1 {
                                return lines + [truncateToWidth(tokens[i...].joined(separator: " "), fontSize, maxW)]
                            }
                            cur = tok
                        }
                    }
                    if !cur.isEmpty { lines.append(truncateToWidth(cur, fontSize, maxW)) }
                    return Array(lines.prefix(2))
                }

                func drawCallout(_ anchor: CGPoint, _ edgeX: CGFloat, _ ly: CGFloat, _ alignRight: Bool, _ lbl: String, _ sub: String) {
                    let elbow = edgeX + (alignRight ? 10 * scale : -10 * scale)
                    var line = Path()
                    line.move(to: anchor)
                    line.addLine(to: CGPoint(x: elbow, y: ly))
                    line.addLine(to: CGPoint(x: edgeX, y: ly))
                    ctx.stroke(line, with: .color(lineCol), lineWidth: 1)
                    let dr = 2.5 * scale
                    ctx.fill(Path(ellipseIn: CGRect(x: anchor.x - dr, y: anchor.y - dr, width: dr * 2, height: dr * 2)), with: .color(.accentColor))
                    let pad = 6 * scale
                    let tx = alignRight ? edgeX - pad : edgeX + pad
                    let maxW = max(40.0, alignRight ? (tx - 4.0) : (w - tx - 4.0))
                    let titleFontSize = max(10, 11.2 * scale)
                    let subFontSize = max(9.0, 9.8 * scale)
                    let wrapped = wrapCalloutLines(sub, subFontSize, maxW)
                    let titleText = Text(lbl).font(.system(size: titleFontSize, weight: .bold)).foregroundColor(titleCol)
                    let clipRect = Path(CGRect(x: alignRight ? 4 : tx, y: ly - 18 * scale, width: maxW, height: 42 * scale))
                    ctx.drawLayer { layer in
                        layer.clip(to: clipRect)
                        let titleY = wrapped.isEmpty ? ly : (wrapped.count > 1 ? ly - 8 * scale : ly - 6 * scale)
                        layer.draw(titleText, at: CGPoint(x: tx, y: titleY), anchor: alignRight ? .trailing : .leading)
                        for (idx, wline) in wrapped.enumerated() {
                            let subText = Text(wline).font(.system(size: subFontSize)).foregroundColor(subCol)
                            let subY = wrapped.count > 1 ? (ly + (idx == 0 ? 3 : 14) * scale) : (ly + 6 * scale)
                            layer.draw(subText, at: CGPoint(x: tx, y: subY), anchor: alignRight ? .trailing : .leading)
                        }
                    }
                }

                for (a, ly, lbl, sub) in leftItems { drawCallout(a, leftX, ly, true, lbl, sub) }
                for (a, ly, lbl, sub) in rightItems { drawCallout(a, rightX, ly, false, lbl, sub) }
            }
            .frame(height: 248)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(accessibleSummary)

            let extraLines = (extraHintsProvider?(lay) ?? []).filter {
                !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
            }
            if !extraLines.isEmpty {
                ForEach(Array(extraLines.enumerated()), id: \.offset) { _, line in
                    Text(line)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .multilineTextAlignment(.center)
                        .frame(maxWidth: .infinity)
                }
            }

            Text(ui(hintKey(lay)))
                .font(.caption)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: .infinity)
        }
        .padding(12)
        .background(Color(nsColor: .controlBackgroundColor))
        .cornerRadius(8)
        .onChange(of: activeLayoutBinding) { _, next in
            if supportedLayouts.contains(next) {
                selectedLayout = next
            }
        }
    }
}
