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
        window.setContentSize(size)
        window.center()
        return window
    }

    private static func walkLayoutProblems(view: NSView, pageId: String) -> [String] {
        UITreeBuilder.findAppKitLayoutProblems(in: view, pageId: pageId)
    }

    private static func collectLiveIdentifierFrames(in window: NSWindow) -> [String: NSRect] {
        var frames: [String: NSRect] = [:]
        guard let root = window.contentView else { return frames }
        root.layoutSubtreeIfNeeded()

        var viewStack: [NSView] = [root]
        while let cur = viewStack.popLast() {
            if cur.isHidden || cur.alphaValue <= 0.01 { continue }
            let ident = cur.accessibilityIdentifier()
            if !ident.isEmpty {
                let winRect = cur.convert(cur.bounds, to: nil)
                let screenRect = window.convertToScreen(winRect)
                if screenRect.width > 1 && screenRect.height > 1 && frames[ident] == nil {
                    frames[ident] = screenRect
                }
            }
            for sub in cur.subviews { viewStack.append(sub) }
        }

        var visited = Set<ObjectIdentifier>()
        var a11yStack: [Any] = [root]
        while let item = a11yStack.popLast() {
            let obj = item as AnyObject
            let oid = ObjectIdentifier(obj)
            if visited.contains(oid) { continue }
            visited.insert(oid)
            if let el = item as? NSAccessibilityProtocol {
                if let ident = el.accessibilityIdentifier(), !ident.isEmpty, frames[ident] == nil {
                    let fr = el.accessibilityFrame()
                    if fr.width > 1 && fr.height > 1 {
                        frames[ident] = fr
                    }
                }
                if let children = el.accessibilityChildren() {
                    for ch in children { a11yStack.append(ch) }
                }
            }
        }
        return frames
    }

    private static func assignObservedOrder(_ ids: [String], frames: [String: NSRect]) -> [String: Int]? {
        guard ids.allSatisfy({ frames[$0] != nil }) else { return nil }
        let sorted = ids.sorted { a, b in
            let ra = frames[a]!
            let rb = frames[b]!
            let ya = Int((ra.maxY / 6.0).rounded())
            let yb = Int((rb.maxY / 6.0).rounded())
            if ya != yb { return ya > yb }
            return Int((ra.minX / 6.0).rounded()) < Int((rb.minX / 6.0).rounded())
        }
        var order: [String: Int] = [:]
        for (idx, ident) in sorted.enumerated() {
            order[ident] = idx
        }
        return order
    }

    static func buildVerifiedUITree(vm: LauncherViewModel, window: NSWindow) -> [String: Any] {
        var tree = vm.buildUITree()
        vm.forceExpandAllSections = true
        defer {
            vm.forceExpandAllSections = false
            vm.showPage("home")
            pumpRunLoop(seconds: 0.05)
        }
        vm.showPage("home")
        pumpRunLoop(seconds: 0.2)
        let homeFrames = collectLiveIdentifierFrames(in: window)

        if var navList = tree["navigation"] as? [[String: Any]] {
            let visIds = navList.compactMap { ($0["visible"] as? Bool) == true ? "nav_\($0["id"] as? String ?? "")" : nil }
            if let navOrder = assignObservedOrder(visIds, frames: homeFrames) {
                for i in 0..<navList.count {
                    let nid = "nav_\(navList[i]["id"] as? String ?? "")"
                    navList[i]["tabOrder"] = navOrder[nid] ?? -1
                }
                tree["navigation"] = navList
            }
        }

        if var homeDict = tree["home"] as? [String: Any] {
            var rows = (homeDict["rows"] as? [[String: Any]]) ?? []
            var homeIds = ["home_menu", "home_launch"]
            for r in rows where (r["visible"] as? Bool) == true {
                homeIds.append("home_row_\(r["id"] as? String ?? "")")
            }
            homeIds.append("home_choose_game")
            if let homeOrder = assignObservedOrder(homeIds, frames: homeFrames) {
                if var hero = homeDict["hero"] as? [String: Any] {
                    hero["tabOrder"] = homeOrder["home_menu"] ?? -1
                    homeDict["hero"] = hero
                }
                if var launch = homeDict["launchButton"] as? [String: Any] {
                    launch["tabOrder"] = homeOrder["home_launch"] ?? -1
                    homeDict["launchButton"] = launch
                }
                for i in 0..<rows.count {
                    let rid = "home_row_\(rows[i]["id"] as? String ?? "")"
                    rows[i]["tabOrder"] = homeOrder[rid] ?? -1
                }
                homeDict["rows"] = rows
                if var footer = homeDict["gameCopyFooter"] as? [String: Any] {
                    footer["tabOrder"] = homeOrder["home_choose_game"] ?? -1
                    homeDict["gameCopyFooter"] = footer
                }
                tree["home"] = homeDict
            }
        }

        if var tabs = tree["tabs"] as? [[String: Any]] {
            for ti in 0..<tabs.count {
                guard let tabId = tabs[ti]["id"] as? String,
                      (tabs[ti]["visible"] as? Bool) == true,
                      var sections = tabs[ti]["sections"] as? [[String: Any]] else { continue }
                vm.showPage(tabId)
                pumpRunLoop(seconds: 0.15)
                let tabFrames = collectLiveIdentifierFrames(in: window)
                var visCtrlIds: [String] = []
                for sec in sections {
                    for ctrl in (sec["controls"] as? [[String: Any]]) ?? [] where (ctrl["visible"] as? Bool) == true {
                        visCtrlIds.append("ctrl_\(ctrl["id"] as? String ?? "")")
                    }
                }
                if let tabOrder = assignObservedOrder(visCtrlIds, frames: tabFrames) {
                    for si in 0..<sections.count {
                        guard var ctrls = sections[si]["controls"] as? [[String: Any]] else { continue }
                        for ci in 0..<ctrls.count {
                            let cid = "ctrl_\(ctrls[ci]["id"] as? String ?? "")"
                            ctrls[ci]["tabOrder"] = tabOrder[cid] ?? -1
                        }
                        sections[si]["controls"] = ctrls
                    }
                    tabs[ti]["sections"] = sections
                }
            }
            tree["tabs"] = tabs
        }
        return tree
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

        let dialogs = ["rebind", "choose-game", "prep", "whats-new"]
        vm.prepStep = "check"
        vm.prepMessage = vm.ui("ui.prep.starting")
        vm.prepProgress = 0.45
        vm.availableUpdate = ReleaseUpdate(
            tag: "v0.1.0",
            title: "v0.1.0",
            notes: "\(vm.manifest.productName) v0.1.0",
            htmlURL: "https://example.com",
            prerelease: false,
            assets: []
        )
        let rootView = MainLauncherView(vm: vm)
        for dname in dialogs {
            let dlgSize = (dname == "whats-new" || dname == "choose-game") ? NSSize(width: 480, height: 340) : NSSize(width: 440, height: 260)
            let hosting = NSHostingView(rootView: rootView.snapshotDialogView(kind: dname))
            hosting.frame = NSRect(origin: .zero, size: dlgSize)
            let dlgWin = NSWindow(
                contentRect: NSRect(origin: .zero, size: dlgSize),
                styleMask: [.titled, .closable],
                backing: .buffered,
                defer: false
            )
            dlgWin.isReleasedWhenClosed = false
            dlgWin.contentView = hosting
            dlgWin.setContentSize(dlgSize)
            dlgWin.center()
            dlgWin.makeKeyAndOrderFront(nil)
            pumpRunLoop(seconds: 0.3)
            if let content = dlgWin.contentView {
                content.layoutSubtreeIfNeeded()
                content.displayIfNeeded()
                problems.append(contentsOf: walkLayoutProblems(view: content, pageId: "dialog-\(dname)"))
                var captureView = content.superview ?? content
                captureView.layoutSubtreeIfNeeded()
                var rep = captureView.bitmapImageRepForCachingDisplay(in: captureView.bounds)
                if rep == nil && captureView !== content {
                    captureView = content
                    captureView.layoutSubtreeIfNeeded()
                    rep = captureView.bitmapImageRepForCachingDisplay(in: captureView.bounds)
                }
                if let validRep = rep {
                    captureView.cacheDisplay(in: captureView.bounds, to: validRep)
                    if let png = validRep.representation(using: .png, properties: [:]) {
                        try png.write(to: outDir.appendingPathComponent("macos-dialog-\(dname)-\(resolvedTheme).png"))
                    } else {
                        problems.append("dialog-\(dname): PNG encoding failed")
                    }
                } else {
                    problems.append("dialog-\(dname): bitmapImageRepForCachingDisplay returned nil")
                }
            }
            dlgWin.close()
        }

        let report: [String: Any] = [
            "ok": problems.isEmpty,
            "platform": "macos",
            "theme": resolvedTheme,
            "scale": 1.0,
            "pages": pages,
            "dialogs": dialogs,
            "problems": problems,
        ]
        let reportData = try JSONSerialization.data(withJSONObject: report, options: [.prettyPrinted, .sortedKeys])
        try (String(decoding: reportData, as: UTF8.self) + "\n")
            .write(to: outDir.appendingPathComponent("macos-layout-\(resolvedTheme).json"), atomically: true, encoding: .utf8)
        return problems.isEmpty ? 0 : 1
    }
}
