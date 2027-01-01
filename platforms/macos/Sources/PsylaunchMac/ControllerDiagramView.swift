import PsylaunchCore
import SwiftUI

struct ControllerDiagramView: View {
    let title: String
    let uiStrings: [String: String]
    let callouts: [String: String]
    let defaultPlayStation: Bool
    @State private var playstation: Bool

    init(title: String, uiStrings: [String: String], callouts: [String: String], defaultPlayStation: Bool = false) {
        self.title = title
        self.uiStrings = uiStrings
        self.callouts = callouts
        self.defaultPlayStation = defaultPlayStation
        self._playstation = State(initialValue: defaultPlayStation)
    }

    private func ui(_ key: String) -> String {
        ManifestLoader.uiText(uiStrings, key)
    }

    private var accessibleSummary: String {
        let ps = playstation
        let layout = ui(ps ? "ui.controller.layout_playstation" : "ui.controller.layout_xbox")
        let parts = [
            "\(ui(ps ? "ui.controller.slot_l2_ps" : "ui.controller.slot_l2_xbox")) \(callouts["L2"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_l1_ps" : "ui.controller.slot_l1_xbox")) \(callouts["L1"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_view_ps" : "ui.controller.slot_view_xbox")) \(callouts["View"] ?? "")",
            "\(ui("ui.controller.slot_left_stick")) \(callouts["LeftStick"] ?? "")",
            "\(ui("ui.controller.slot_dpad")) \(callouts["Dpad"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_r2_ps" : "ui.controller.slot_r2_xbox")) \(callouts["R2"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_r1_ps" : "ui.controller.slot_r1_xbox")) \(callouts["R1"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_menu_ps" : "ui.controller.slot_menu_xbox")) \(callouts["Menu"] ?? "")",
            "\(ui(ps ? "ui.controller.slot_face_ps" : "ui.controller.slot_face_xbox")) \(callouts["Face"] ?? "")",
            "\(ui("ui.controller.slot_right_stick")) \(callouts["RightStick"] ?? "")",
        ]
        return "\(title.isEmpty ? ui("ui.controller.diagram_title") : title): \(layout). \(parts.joined(separator: ", "))"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(title.isEmpty ? ui("ui.controller.diagram_title") : title)
                    .font(.headline)
                Spacer()
                Button(ui("ui.controller.layout_xbox")) {
                    playstation = false
                }
                .buttonStyle(.bordered)
                .tint(!playstation ? .accentColor : .secondary)

                Button(ui("ui.controller.layout_playstation")) {
                    playstation = true
                }
                .buttonStyle(.bordered)
                .tint(playstation ? .accentColor : .secondary)
            }

            Canvas { ctx, size in
                let w = size.width
                let h = size.height
                let cx = w * 0.5
                let cy = h * 0.5
                let scale = max(0.5, min(w / 620.0, h / 230.0))
                let ps = playstation

                func P(_ x: CGFloat, _ y: CGFloat) -> CGPoint {
                    CGPoint(x: cx + x * scale, y: cy + y * scale)
                }

                func shoulder(_ x0: CGFloat, _ x1: CGFloat, _ y0: CGFloat, _ y1: CGFloat, _ fill: Color) {
                    var p = Path()
                    let xm = (x0 + x1) * 0.5
                    p.move(to: P(x0, y1))
                    p.addCurve(to: P(x1, y1), control1: P(x0 + 2, y0), control2: P(x1 - 2, y0))
                    p.addLine(to: P(xm, y1))
                    p.closeSubpath()
                    ctx.fill(p, with: .color(fill))
                    ctx.stroke(p, with: .color(Color.gray.opacity(0.6)), lineWidth: 1.2 * scale)
                }

                shoulder(-78, -44, -66, -54, Color(white: 0.14))
                shoulder(44, 78, -66, -54, Color(white: 0.14))
                shoulder(-86, -38, -58, -44, Color(white: 0.24))
                shoulder(38, 86, -58, -44, Color(white: 0.24))

                var body = Path()
                if ps {
                    body.move(to: P(-40, -52))
                    body.addCurve(to: P(40, -52), control1: P(-16, -54), control2: P(16, -54))
                    body.addCurve(to: P(102, -12), control1: P(70, -50), control2: P(92, -38))
                    body.addCurve(to: P(106, 78), control1: P(114, 22), control2: P(122, 62))
                    body.addCurve(to: P(70, 54), control1: P(95, 86), control2: P(80, 76))
                    body.addCurve(to: P(28, 32), control1: P(60, 36), control2: P(48, 32))
                    body.addCurve(to: P(-28, 32), control1: P(10, 32), control2: P(-10, 32))
                    body.addCurve(to: P(-70, 54), control1: P(-48, 32), control2: P(-60, 36))
                    body.addCurve(to: P(-106, 78), control1: P(-80, 76), control2: P(-95, 86))
                    body.addCurve(to: P(-102, -12), control1: P(-122, 62), control2: P(-114, 22))
                    body.addCurve(to: P(-40, -52), control1: P(-92, -38), control2: P(-70, -50))
                } else {
                    body.move(to: P(-42, -54))
                    body.addCurve(to: P(42, -54), control1: P(-16, -58), control2: P(16, -58))
                    body.addCurve(to: P(98, -20), control1: P(68, -52), control2: P(90, -44))
                    body.addCurve(to: P(108, 72), control1: P(112, 16), control2: P(122, 54))
                    body.addCurve(to: P(68, 62), control1: P(98, 82), control2: P(80, 78))
                    body.addCurve(to: P(26, 32), control1: P(56, 44), control2: P(44, 34))
                    body.addCurve(to: P(-26, 32), control1: P(10, 30), control2: P(-10, 30))
                    body.addCurve(to: P(-68, 62), control1: P(-44, 34), control2: P(-56, 44))
                    body.addCurve(to: P(-108, 72), control1: P(-80, 78), control2: P(-98, 82))
                    body.addCurve(to: P(-98, -20), control1: P(-122, 54), control2: P(-112, 16))
                    body.addCurve(to: P(-42, -54), control1: P(-90, -44), control2: P(-68, -52))
                }
                body.closeSubpath()
                ctx.fill(body, with: .color(Color(white: 0.22)))
                ctx.stroke(body, with: .color(Color(white: 0.50)), lineWidth: 1.6 * scale)

                let ltPt = P(-60, -60)
                let lbPt = P(-62, -50)
                let rtPt = P(60, -60)
                let rbPt = P(62, -50)
                let viewPt = ps ? P(-43, -34) : P(-18, -18)
                let menuPt = ps ? P(43, -34) : P(18, -18)
                let lsPt = ps ? P(-36, 12) : P(-54, -14)
                let dpadPt = ps ? P(-66, -16) : P(-30, 18)
                let facePt = ps ? P(66, -16) : P(54, -14)
                let rsPt = ps ? P(36, 12) : P(30, 18)

                if ps {
                    var tp = Path()
                    tp.addLines([P(-34, -52), P(34, -52), P(29, -18), P(-29, -18)])
                    tp.closeSubpath()
                    ctx.fill(tp, with: .color(Color(white: 0.12)))
                    ctx.stroke(tp, with: .color(.accentColor), lineWidth: 1.5 * scale)
                } else {
                    let g = P(0, -38)
                    let r = 9.5 * scale
                    let rect = CGRect(x: g.x - r, y: g.y - r, width: r * 2, height: r * 2)
                    ctx.fill(Path(ellipseIn: rect), with: .color(Color(white: 0.18)))
                    ctx.stroke(Path(ellipseIn: rect), with: .color(.accentColor), lineWidth: 1.8 * scale)
                }

                for pt in [lsPt, rsPt] {
                    let rw = 16.0 * scale
                    let rc = 12.0 * scale
                    ctx.fill(Path(ellipseIn: CGRect(x: pt.x - rw, y: pt.y - rw, width: rw * 2, height: rw * 2)), with: .color(Color(white: 0.11)))
                    let cap = CGRect(x: pt.x - rc, y: pt.y - rc, width: rc * 2, height: rc * 2)
                    ctx.fill(Path(ellipseIn: cap), with: .color(Color(white: 0.30)))
                    ctx.stroke(Path(ellipseIn: cap), with: .color(Color(white: 0.56)), lineWidth: 1.2 * scale)
                }

                let drw = 16.0 * scale
                ctx.fill(Path(ellipseIn: CGRect(x: dpadPt.x - drw, y: dpadPt.y - drw, width: drw * 2, height: drw * 2)), with: .color(Color(white: 0.11)))
                if ps {
                    let d = 8.5 * scale
                    let sz = 4.0 * scale
                    for (dx, dy) in [(0, -d), (0, d), (-d, 0), (d, 0)] {
                        ctx.fill(Path(CGRect(x: dpadPt.x + dx - sz, y: dpadPt.y + dy - sz, width: sz * 2, height: sz * 2)), with: .color(Color(white: 0.32)))
                    }
                } else {
                    let arm = 12.0 * scale
                    let thick = 4.2 * scale
                    ctx.fill(Path(CGRect(x: dpadPt.x - thick, y: dpadPt.y - arm, width: thick * 2, height: arm * 2)), with: .color(Color(white: 0.32)))
                    ctx.fill(Path(CGRect(x: dpadPt.x - arm, y: dpadPt.y - thick, width: arm * 2, height: thick * 2)), with: .color(Color(white: 0.32)))
                }

                let fd = 13.5 * scale
                let faces: [(CGFloat, CGFloat, String, Color)] = ps ? [
                    (facePt.x, facePt.y - fd, "△", Color(red: 0.25, green: 0.84, blue: 0.70)),
                    (facePt.x - fd, facePt.y, "□", Color(red: 0.89, green: 0.50, blue: 0.82)),
                    (facePt.x + fd, facePt.y, "○", Color(red: 0.93, green: 0.42, blue: 0.46)),
                    (facePt.x, facePt.y + fd, "×", Color(red: 0.45, green: 0.66, blue: 0.96)),
                ] : [
                    (facePt.x, facePt.y - fd, "Y", Color(red: 0.94, green: 0.78, blue: 0.28)),
                    (facePt.x - fd, facePt.y, "X", Color(red: 0.35, green: 0.65, blue: 0.96)),
                    (facePt.x + fd, facePt.y, "B", Color(red: 0.92, green: 0.37, blue: 0.41)),
                    (facePt.x, facePt.y + fd, "A", Color(red: 0.36, green: 0.80, blue: 0.46)),
                ]
                let fr = 7.2 * scale
                for (fx, fy, glyph, col) in faces {
                    let rect = CGRect(x: fx - fr, y: fy - fr, width: fr * 2, height: fr * 2)
                    ctx.fill(Path(ellipseIn: rect), with: .color(Color(white: 0.11)))
                    ctx.stroke(Path(ellipseIn: rect), with: .color(col), lineWidth: 1.6 * scale)
                    ctx.draw(Text(glyph).font(.system(size: max(8, 9 * scale), weight: .bold)).foregroundColor(col), at: CGPoint(x: fx, y: fy))
                }

                let leftX = cx - 134 * scale
                let rightX = cx + 134 * scale
                let leftItems: [(CGPoint, CGFloat, String, String)] = [
                    (ltPt, cy - 64 * scale, ui(ps ? "ui.controller.slot_l2_ps" : "ui.controller.slot_l2_xbox"), callouts["L2"] ?? ""),
                    (lbPt, cy - 32 * scale, ui(ps ? "ui.controller.slot_l1_ps" : "ui.controller.slot_l1_xbox"), callouts["L1"] ?? ""),
                    (viewPt, cy + 2 * scale, ui(ps ? "ui.controller.slot_view_ps" : "ui.controller.slot_view_xbox"), callouts["View"] ?? ""),
                    (lsPt, cy + 36 * scale, ui("ui.controller.slot_left_stick"), callouts["LeftStick"] ?? ""),
                    (dpadPt, cy + 70 * scale, ui("ui.controller.slot_dpad"), callouts["Dpad"] ?? ""),
                ]
                let rightItems: [(CGPoint, CGFloat, String, String)] = [
                    (rtPt, cy - 64 * scale, ui(ps ? "ui.controller.slot_r2_ps" : "ui.controller.slot_r2_xbox"), callouts["R2"] ?? ""),
                    (rbPt, cy - 32 * scale, ui(ps ? "ui.controller.slot_r1_ps" : "ui.controller.slot_r1_xbox"), callouts["R1"] ?? ""),
                    (menuPt, cy + 2 * scale, ui(ps ? "ui.controller.slot_menu_ps" : "ui.controller.slot_menu_xbox"), callouts["Menu"] ?? ""),
                    (facePt, cy + 36 * scale, ui(ps ? "ui.controller.slot_face_ps" : "ui.controller.slot_face_xbox"), callouts["Face"] ?? ""),
                    (rsPt, cy + 70 * scale, ui("ui.controller.slot_right_stick"), callouts["RightStick"] ?? ""),
                ]

                func drawCallout(_ anchor: CGPoint, _ edgeX: CGFloat, _ ly: CGFloat, _ alignRight: Bool, _ lbl: String, _ sub: String) {
                    let elbow = edgeX + (alignRight ? 10 * scale : -10 * scale)
                    var line = Path()
                    line.move(to: anchor)
                    line.addLine(to: CGPoint(x: elbow, y: ly))
                    line.addLine(to: CGPoint(x: edgeX, y: ly))
                    ctx.stroke(line, with: .color(Color.gray.opacity(0.6)), lineWidth: 1)
                    let dr = 2.5 * scale
                    ctx.fill(Path(ellipseIn: CGRect(x: anchor.x - dr, y: anchor.y - dr, width: dr * 2, height: dr * 2)), with: .color(.accentColor))
                    let tx = alignRight ? edgeX - 6 * scale : edgeX + 6 * scale
                    let anchorPt: UnitPoint = alignRight ? .trailing : .leading
                    ctx.draw(Text(lbl).font(.system(size: max(10, 11 * scale), weight: .bold)), at: CGPoint(x: tx, y: sub.isEmpty ? ly : ly - 6 * scale), anchor: anchorPt)
                    if !sub.isEmpty {
                        ctx.draw(Text(sub).font(.system(size: max(9, 10 * scale))).foregroundColor(.secondary), at: CGPoint(x: tx, y: ly + 6 * scale), anchor: anchorPt)
                    }
                }

                for (a, ly, lbl, sub) in leftItems { drawCallout(a, leftX, ly, true, lbl, sub) }
                for (a, ly, lbl, sub) in rightItems { drawCallout(a, rightX, ly, false, lbl, sub) }
            }
            .frame(height: 250)
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(accessibleSummary)
        }
        .padding(12)
        .background(Color(nsColor: .controlBackgroundColor))
        .cornerRadius(8)
        .onChange(of: defaultPlayStation) { _, next in
            playstation = next
        }
    }
}
