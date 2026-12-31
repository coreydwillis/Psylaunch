import AppKit
import Foundation
import PsylaunchCore
import SwiftUI

enum LaunchState: String {
    case idle
    case starting
    case running
}

@MainActor
final class LauncherViewModel: ObservableObject {
    let manifest: ResolvedManifest
    let session: RuntimeSession
    let adapterRunner: GameAdapterRunner?
    let requestedTheme: String

    @Published var activePage: String = "home"
    @Published var searchQuery: String = ""
    @Published var launchState: LaunchState = .idle
    @Published var statusMessage: String = ""
    @Published var revision: Int = 0
    @Published var updateVisible: Bool = false
    @Published var updateMessage: String = ""
    @Published var activeRebindTitle: String? = nil

    private var gameProcess: Process? = nil
    private var activeObserver: NSObjectProtocol? = nil

    init(manifest: ResolvedManifest, session: RuntimeSession, adapterRunner: GameAdapterRunner?, theme: String) {
        self.manifest = manifest
        self.session = session
        self.adapterRunner = adapterRunner
        self.requestedTheme = theme

        activeObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                if (try? self.session.reloadExternalEdits()) == true {
                    self.bump()
                }
            }
        }
    }

    deinit {
        if let obs = activeObserver {
            NotificationCenter.default.removeObserver(obs)
        }
    }

    func ui(_ key: String, fallback: String = "") -> String {
        manifest.uiStrings[key] ?? fallback
    }

    func bump() {
        revision &+= 1
    }

    var effectiveGameDir: URL {
        session.gameDir
    }

    var editionStatus: (ready: Bool, title: String, subtitle: String) {
        let _ = revision
        return UITreeBuilder.detectGameEditionStatus(session: session)
    }

    var resolvedThemeName: String {
        if requestedTheme == "light" || requestedTheme == "dark" {
            return requestedTheme
        }
        let match = NSApp.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua])
        return match == .darkAqua ? "dark" : "light"
    }

    var searchHits: [SearchHit] {
        let trimmed = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return [] }
        return SettingsSearch.search(manifest: manifest, query: trimmed, limit: 12)
    }

    var visibleTabs: [TabSpec] {
        let _ = revision
        return manifest.tabs.filter { session.isVisible($0.visibleWhen) }
    }

    var activeTab: TabSpec? {
        manifest.tab(id: activePage)
    }

    func showPage(_ id: String) {
        activePage = id
        bump()
    }

    func setControlValue(_ controlId: String, value: Any?) {
        do {
            if manifest.controlsById[controlId]?.builtinAction == "choose_game_folder",
               let path = value as? String,
               !path.isEmpty {
                session.setGameDir(URL(fileURLWithPath: path))
            }
            try session.setValue(controlId, value: value, save: true, adapterRunner: adapterRunner)
            if controlId == "appearance", let themeVal = value as? String {
                SnapshotRenderer.applyAppearance(theme: themeVal)
            }
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func setHostingMode(_ modeId: String) {
        do {
            try session.setHostingMode(modeId, save: true)
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func setHostingWorld(_ worldId: String) {
        do {
            try session.setHostingWorld(worldId, save: true)
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func setHostingRule(_ key: String, value: Any?) {
        do {
            try session.setHostingRule(key, value: value, save: true)
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func restoreCurrentTabDefaults() {
        guard activePage != "home" else { return }
        do {
            try session.restoreTabDefaults(activePage, save: true)
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func runAction(builtinAction: String?, actionId: String?) {
        if builtinAction == "open_game_folder" {
            openGameFolder()
            return
        }
        if builtinAction == "open_saves_folder" {
            NSWorkspace.shared.open(session.dataDir)
            return
        }
        if builtinAction == "generate_problem_report" {
            statusMessage = ui("ui.home.menu.problem_report", fallback: "Report a Problem")
            return
        }
        if let actionId, let runner = adapterRunner {
            do {
                let res = try runner.invoke(
                    hook: "run_action",
                    gameDir: effectiveGameDir.path,
                    dataDir: session.dataDir.path,
                    settings: session.allSettingsSnapshot(includeSecrets: false),
                    payload: ["actionId": actionId],
                    secrets: session.collectSecretValues()
                )
                if res.ok, let msg = res.result?["message"] as? String {
                    statusMessage = msg
                } else if let err = res.errorMessage {
                    statusMessage = err
                }
            } catch {
                statusMessage = error.localizedDescription
            }
        }
    }

    func handleHomeRow(_ row: HomeRowSpec) {
        switch row.actionKind {
        case "open_tab":
            if !row.actionTarget.isEmpty { showPage(row.actionTarget) }
        case "launch_mode":
            launchGame()
        case "open_link":
            if let url = URL(string: row.actionTarget), url.scheme == "https" {
                NSWorkspace.shared.open(url)
            }
        default:
            break
        }
    }

    func openGameFolder() {
        NSWorkspace.shared.open(effectiveGameDir)
    }

    func selectGameFolder(_ url: URL) {
        session.setGameDir(url)
        statusMessage = url.path
        bump()
    }

    func chooseGameFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.title = ui("ui.home.choose_game", fallback: "Choose Game")
        if panel.runModal() == .OK, let url = panel.url {
            selectGameFolder(url)
        }
    }

    func launchGame() {
        guard launchState == .idle else { return }
        let status = editionStatus
        guard status.ready else {
            statusMessage = status.subtitle
            return
        }
        do {
            let plan = try session.assembleLaunchPlan(adapterRunner: adapterRunner)
            guard !plan.executable.isEmpty else { return }
            let exeURL = RuntimeSession.resolveLaunchExecutable(plan.executable, cwd: plan.cwd)
            guard FileManager.default.isExecutableFile(atPath: exeURL.path) else {
                statusMessage = "Launch executable not found: \(plan.executable)"
                return
            }
            launchState = .starting
            bump()
            let proc = Process()
            proc.executableURL = exeURL
            proc.arguments = plan.args
            proc.currentDirectoryURL = URL(fileURLWithPath: plan.cwd)
            var env = ProcessInfo.processInfo.environment
            for (k, v) in plan.env { env[k] = v }
            proc.environment = env
            proc.terminationHandler = { [weak self] _ in
                Task { @MainActor in
                    self?.gameProcess = nil
                    self?.launchState = .idle
                    self?.bump()
                }
            }
            try proc.run()
            gameProcess = proc
            launchState = .running
            bump()
        } catch {
            launchState = .idle
            statusMessage = error.localizedDescription
            bump()
        }
    }

    func openGuideLink() {
        if let links = manifest.product["links"] as? [String: String],
           let guide = links["guide"],
           let url = URL(string: guide),
           url.scheme == "https" {
            NSWorkspace.shared.open(url)
        }
    }

    func buildUITree() -> [String: Any] {
        let status = editionStatus
        return UITreeBuilder.buildUITree(
            session: session,
            theme: resolvedThemeName,
            gameReady: status.ready,
            editionSubtitle: status.subtitle,
            launchState: launchState.rawValue,
            updateVisible: updateVisible,
            updateMessage: updateMessage
        )
    }
}
