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
    @Published var availableUpdate: ReleaseUpdate? = nil
    @Published var showingWhatsNew: Bool = false
    @Published var showingPrep: Bool = false
    @Published var prepProgress: Double = 0.0
    @Published var prepStep: String = ""
    @Published var prepMessage: String = ""
    @Published var prepFailed: Bool = false
    @Published var prepFinished: Bool = false
    @Published var activeRebindTitle: String? = nil

    private var activePrep: PreparationCoordinator? = nil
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

    func startBackgroundDiscoveryIfNeeded() {
        guard session.launcherState.gameDir.isEmpty,
              !FileManager.default.fileExists(atPath: session.gameDir.path) else { return }
        let m = manifest
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let found = GameInstaller.discoverGameInstalls(manifest: m)
            Task { @MainActor in
                guard let self else { return }
                if found.count == 1 {
                    self.session.setGameDir(found[0].url)
                    self.bump()
                } else if found.count > 1 {
                    let alert = NSAlert()
                    alert.messageText = self.ui("ui.home.choose_game", fallback: "Choose Game")
                    for cand in found {
                        alert.addButton(withTitle: cand.url.path)
                    }
                    alert.addButton(withTitle: self.ui("ui.prep.close", fallback: "Close"))
                    let resp = alert.runModal()
                    let idx = resp.rawValue - NSApplication.ModalResponse.alertFirstButtonReturn.rawValue
                    if idx >= 0 && idx < found.count {
                        self.session.setGameDir(found[idx].url)
                        self.bump()
                    }
                }
            }
        }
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

    func generateProblemReport() {
        let ed = GameInstaller.verifyGameEdition(gameDir: effectiveGameDir, manifest: manifest, invokeAdapter: false)
        let report = ProblemReportGenerator.generate(
            manifest: manifest,
            dataDir: session.dataDir,
            gameDir: effectiveGameDir,
            editionStatus: ed.status,
            editionLabel: ed.subtitle,
            settings: session.allSettingsSnapshot(includeSecrets: false),
            extraSecrets: session.collectSecretValues()
        )
        let outURL = session.dataDir.appendingPathComponent("problem-report.txt")
        do {
            try ProblemReportGenerator.write(report, to: outURL)
            statusMessage = "\(ui("ui.report.saved", fallback: "Saved redacted problem report")): \(outURL.lastPathComponent)"
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func setAvailableUpdate(_ update: ReleaseUpdate?) {
        availableUpdate = update
        if let update {
            updateMessage = "\(ui("ui.update.available", fallback: "Update available")): \(update.tag)"
            updateVisible = true
        } else {
            updateMessage = ""
            updateVisible = false
        }
        bump()
    }

    func checkUpdatesOnStartupIfNeeded() {
        guard let upCap = manifest.capabilities["updater"] as? [String: Any],
              JsonValues.asBool(upCap["enabled"]) == true,
              session.launcherState.shouldAutoCheckUpdates() else {
            return
        }
        checkForUpdates(quiet: true)
    }

    func checkForUpdates(quiet: Bool = false) {
        guard let repo = manifest.product["repository"] as? String, !repo.isEmpty,
              let upCap = manifest.capabilities["updater"] as? [String: Any],
              JsonValues.asBool(upCap["enabled"]) == true else {
            if !quiet {
                statusMessage = ui("ui.update.up_to_date", fallback: "Launcher is up to date")
            }
            return
        }
        let prefix = (upCap["assetPrefix"] as? String) ?? ""
        let includePre = (session.getValue("update_channel") as? String) == "prerelease"
        let currentTag = "v\(manifest.productVersion)"
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            do {
                let found = try SelfUpdater.checkForUpdates(repository: repo, currentTag: currentTag, assetPrefix: prefix, includePrereleases: includePre)
                Task { @MainActor in
                    guard let self else { return }
                    try? self.session.launcherState.setLastUpdateCheckUtc()
                    if let found {
                        self.setAvailableUpdate(found)
                    } else {
                        self.setAvailableUpdate(nil)
                        if !quiet {
                            self.statusMessage = self.ui("ui.update.up_to_date", fallback: "Launcher is up to date")
                        }
                    }
                }
            } catch {
                Task { @MainActor in
                    guard let self else { return }
                    if quiet {
                        try? self.session.launcherState.setLastUpdateCheckUtc()
                    } else {
                        self.statusMessage = error.localizedDescription
                    }
                }
            }
        }
    }

    private var updaterAssetPrefix: String {
        let upCap = manifest.capabilities["updater"] as? [String: Any]
        return (upCap?["assetPrefix"] as? String) ?? ""
    }

    var canSelfInstallUpdate: Bool {
        guard let upd = availableUpdate else { return false }
        let mode = SelfUpdater.detectInstallMode(installURL: Bundle.main.bundleURL)
        guard mode.canSelfInstall else { return false }
        return SelfUpdater.selectPlatformAsset(update: upd, platform: "macos", assetPrefix: updaterAssetPrefix) != nil
    }

    @Published var updateInProgress = false

    func openUpdateAction() {
        guard !updateInProgress, let upd = availableUpdate else { return }
        let targetApp = Bundle.main.bundleURL
        let mode = SelfUpdater.detectInstallMode(installURL: targetApp)
        if mode.canSelfInstall,
           let asset = SelfUpdater.selectPlatformAsset(update: upd, platform: "macos", assetPrefix: updaterAssetPrefix) {
            updateInProgress = true
            let dlURL = session.dataDir.appendingPathComponent("updates/\(asset.name)")
            let txMgr = UpdateTransactionManager(dataDir: session.dataDir)
            statusMessage = ui("ui.update.available", fallback: "Update available") + ": \(upd.tag)"
            DispatchQueue.global(qos: .userInitiated).async { [weak self] in
                defer { try? FileManager.default.removeItem(at: dlURL) }
                do {
                    _ = try SelfUpdater.verifyAndDownloadAsset(update: upd, asset: asset, destURL: dlURL)
                    _ = try txMgr.applyDmgUpdate(dmgURL: dlURL, targetAppURL: targetApp, newVersion: upd.tag)
                    Task { @MainActor in
                        guard let self else { return }
                        let config = NSWorkspace.OpenConfiguration()
                        config.createsNewApplicationInstance = true
                        NSWorkspace.shared.openApplication(at: targetApp, configuration: config) { _, launchError in
                            Task { @MainActor in
                                if let launchError {
                                    self.updateInProgress = false
                                    self.statusMessage = launchError.localizedDescription
                                    self.bump()
                                } else {
                                    NSApp.terminate(nil)
                                }
                            }
                        }
                    }
                } catch {
                    Task { @MainActor in
                        self?.updateInProgress = false
                        self?.statusMessage = error.localizedDescription
                    }
                }
            }
            return
        }
        guard let url = URL(string: upd.htmlURL), SelfUpdater.isTrustedGitHubURL(upd.htmlURL) else { return }
        if !mode.canSelfInstall && !mode.reason.isEmpty {
            statusMessage = mode.reason
        }
        NSWorkspace.shared.open(url)
    }

    func startPreparation() {
        guard let runner = adapterRunner else { return }
        if activePrep != nil {
            showingPrep = true
            return
        }
        let prCap = manifest.capabilities["problemReport"] as? [String: Any]
        let patterns = (prCap?["redactPatterns"] as? [String]) ?? []
        let coord = PreparationCoordinator(dataDir: session.dataDir, gameDir: effectiveGameDir, customPatterns: patterns)
        activePrep = coord
        prepProgress = 0.0
        prepStep = ui("ui.prep.starting", fallback: "Preparing game files...")
        prepMessage = ""
        prepFailed = false
        prepFinished = false
        showingPrep = true

        let settings = session.allSettingsSnapshot(includeSecrets: false)
        let secrets = session.collectSecretValues()
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let res = coord.run(runner: runner, settings: settings, secrets: secrets) { frac, msg, step in
                Task { @MainActor in
                    self?.prepProgress = max(0.0, min(1.0, frac))
                    if !step.isEmpty { self?.prepStep = step }
                    self?.prepMessage = msg
                }
            }
            Task { @MainActor in
                guard let self else { return }
                self.prepFinished = true
                if res.ok {
                    self.prepProgress = 1.0
                    self.showingPrep = false
                    self.activePrep = nil
                    self.statusMessage = self.ui("ui.home.status.ready", fallback: "Ready to launch")
                } else if res.canceled {
                    self.showingPrep = false
                    self.activePrep = nil
                    self.statusMessage = self.ui("ui.prep.canceled", fallback: "Preparation canceled")
                } else {
                    self.prepFailed = true
                    self.prepStep = self.ui("ui.prep.failed", fallback: "Preparation failed")
                    self.prepMessage = res.errorMessage
                }
                self.bump()
            }
        }
    }

    func cancelOrClosePrep() {
        if prepFinished {
            showingPrep = false
            activePrep = nil
        } else {
            activePrep?.cancel()
        }
    }

    func exportPrepFailureLog() {
        guard let coord = activePrep else { return }
        let outURL = session.dataDir.appendingPathComponent("prepare-failure.log")
        do {
            try coord.exportFailureLog(to: outURL, extraSecrets: session.collectSecretValues())
            statusMessage = "\(ui("ui.prep.export_log", fallback: "Export Failure Log")): \(outURL.lastPathComponent)"
        } catch {
            statusMessage = error.localizedDescription
        }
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
            generateProblemReport()
            return
        }
        if builtinAction == "check_for_updates" {
            checkForUpdates()
            return
        }
        if actionId == "prepare_install" || actionId == "prepare_recomp" {
            startPreparation()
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
            launchGame(launchMode: row.actionTarget.isEmpty ? "default" : row.actionTarget)
        case "adapter_action":
            if !row.actionTarget.isEmpty {
                runAction(builtinAction: nil, actionId: row.actionTarget)
            }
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
        let gog = GameInstaller.inspectGogInstaller(at: url, manifest: manifest)
        if gog.found {
            guard gog.complete else {
                statusMessage = "\(ui("ui.installer.missing_parts", fallback: "Missing GOG installer .bin parts")): \(gog.missingParts.joined(separator: ", "))"
                return
            }
            statusMessage = ui("ui.installer.extracting", fallback: "Unpacking GOG offline installer...")
            let manifestCopy = manifest
            DispatchQueue.global(qos: .userInitiated).async { [weak self] in
                do {
                    let dest = try GameInstaller.extractGogInstaller(at: url, manifest: manifestCopy)
                    Task { @MainActor in
                        self?.session.setGameDir(dest)
                        self?.statusMessage = self?.ui("ui.installer.complete", fallback: "Game unpacked to user folder") ?? ""
                        self?.bump()
                    }
                } catch {
                    Task { @MainActor in
                        self?.statusMessage = error.localizedDescription
                        self?.bump()
                    }
                }
            }
            return
        }
        let resolved = GameInstaller.resolveChosenGameDir(url, manifest: manifest) ?? url
        session.setGameDir(resolved)
        statusMessage = resolved.path
        bump()
    }

    func chooseGameFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = manifest.capabilityEnabled("installer")
        panel.allowsMultipleSelection = false
        panel.title = ui("ui.home.choose_game", fallback: "Choose Game")
        if panel.runModal() == .OK, let url = panel.url {
            selectGameFolder(url)
        }
    }

    func launchGame(launchMode: String = "default", invite: [String: Any]? = nil) {
        guard launchState == .idle else { return }
        let status = editionStatus
        guard status.ready else {
            statusMessage = status.subtitle
            return
        }
        do {
            let plan = try session.assembleLaunchPlan(adapterRunner: adapterRunner, launchMode: launchMode, invite: invite)
            guard !plan.executable.isEmpty else { return }
            if !plan.preflightWarnings.isEmpty {
                let alert = NSAlert()
                alert.alertStyle = .warning
                alert.messageText = ui("ui.launch.warnings.title", fallback: "Launch Warnings")
                alert.informativeText = plan.preflightWarnings.joined(separator: "\n")
                alert.addButton(withTitle: ui("ui.launch.warnings.continue", fallback: "Continue"))
                alert.addButton(withTitle: ui("ui.launch.warnings.cancel", fallback: "Cancel"))
                guard alert.runModal() == .alertFirstButtonReturn else { return }
            }
            try spawnLaunchPlan(plan)
        } catch {
            launchState = .idle
            statusMessage = error.localizedDescription
            bump()
        }
    }

    private func spawnLaunchPlan(_ plan: LaunchPlan) throws {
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
    }

    func openGuideLink() {
        if availableUpdate != nil {
            showingWhatsNew = true
            return
        }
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
