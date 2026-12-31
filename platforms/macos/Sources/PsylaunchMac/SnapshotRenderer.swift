import AppKit
import Foundation
import PsylaunchCore
import SwiftUI

@MainActor
enum SnapshotRenderer {
    static func applyAppearance(theme: String) {
        if theme == "dark" {
            NSApp.appearance = NSAppearance(named: .darkAqua)
        } else if theme == "light" {
            NSApp.appearance = NSAppearance(named: .aqua)
        } else {
            NSApp.appearance = nil
        }
    }

    static func pumpRunLoop(seconds: TimeInterval) {
        let end = Date().addingTimeInterval(seconds)
        while Date() < end {
            RunLoop.main.run(mode: .default, before: end)
        }
    }

    static func makeWindow(vm: LauncherViewModel) -> NSWindow {
        let root = MainLauncherView(vm: vm)
        let hosting = NSHostingView(rootView: root)
        let size = NSSize(width: 980, height: 720)
        hosting.frame = NSRect(origin: .zero, size: size)
        let window = NSWindow(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: [.titled, .closable, .resizable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        window.title = vm.manifest.productName
        window.isReleasedWhenClosed = false
        window.contentView = hosting
        window.appearance = NSApp.appearance
        window.setContentSize(size)
        window.center()
        return window
    }

    private static func walkLayoutProblems(view: NSView, pageId: String) -> [String] {
        var problems: [String] = []
        if view.bounds.width <= 0 || view.bounds.height <= 0 {
            problems.append("\(pageId): root view has zero bounds \(view.bounds.size)")
            return problems
        }
        var stack: [NSView] = [view]
        while let cur = stack.popLast() {
            if cur.isHidden || cur.alphaValue <= 0.01 { continue }
            if let tf = cur as? NSTextField,
               !tf.isEditable,
               !(tf is NSSearchField),
               let cell = tf.cell,
               !tf.stringValue.isEmpty,
               !cell.wraps,
               (cell.lineBreakMode == .byTruncatingHead || cell.lineBreakMode == .byTruncatingTail || cell.lineBreakMode == .byTruncatingMiddle),
               tf.bounds.width > 0 {
                let needed = cell.cellSize(forBounds: NSRect(x: 0, y: 0, width: 10000, height: max(20, tf.bounds.height))).width
                if needed > tf.bounds.width + 16 {
                    problems.append("\(pageId): possible truncated label '\(tf.stringValue)' (\(Int(needed)) > \(Int(tf.bounds.width)))")
                }
            }
            for sub in cur.subviews { stack.append(sub) }
        }
        return problems
    }

    static func capture(vm: LauncherViewModel, into outDir: URL, theme: String) throws -> Int32 {
        try FileManager.default.createDirectory(at: outDir, withIntermediateDirectories: true)
        applyAppearance(theme: theme)
        let window = makeWindow(vm: vm)
        window.makeKeyAndOrderFront(nil)
        pumpRunLoop(seconds: 0.5)

        let resolvedTheme = (theme == "dark" || theme == "light") ? theme : vm.resolvedThemeName
        let pages = ["home"] + vm.visibleTabs.map { $0.id }
        var problems: [String] = []

        for pageId in pages {
            vm.showPage(pageId)
            pumpRunLoop(seconds: 0.45)
            guard let content = window.contentView else {
                problems.append("\(pageId): missing window.contentView")
                continue
            }
            content.layoutSubtreeIfNeeded()
            content.displayIfNeeded()
            problems.append(contentsOf: walkLayoutProblems(view: content, pageId: pageId))

            var captureView = content.superview ?? content
            captureView.layoutSubtreeIfNeeded()
            var rep = captureView.bitmapImageRepForCachingDisplay(in: captureView.bounds)
            if rep == nil && captureView !== content {
                captureView = content
                captureView.layoutSubtreeIfNeeded()
                rep = captureView.bitmapImageRepForCachingDisplay(in: captureView.bounds)
            }
            guard let validRep = rep else {
                problems.append("\(pageId): bitmapImageRepForCachingDisplay returned nil")
                continue
            }
            captureView.cacheDisplay(in: captureView.bounds, to: validRep)
            guard let png = validRep.representation(using: .png, properties: [:]) else {
                problems.append("\(pageId): PNG encoding failed")
                continue
            }
            try png.write(to: outDir.appendingPathComponent("macos-\(pageId)-\(resolvedTheme).png"))
        }
        window.close()

        let report: [String: Any] = [
            "ok": problems.isEmpty,
            "platform": "macos",
            "theme": resolvedTheme,
            "scale": 1.0,
            "pages": pages,
            "problems": problems,
        ]
        let reportData = try JSONSerialization.data(withJSONObject: report, options: [.prettyPrinted, .sortedKeys])
        try (String(decoding: reportData, as: UTF8.self) + "\n")
            .write(to: outDir.appendingPathComponent("macos-layout-\(resolvedTheme).json"), atomically: true, encoding: .utf8)
        return problems.isEmpty ? 0 : 1
    }
}
