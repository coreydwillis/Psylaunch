import AppKit
import Darwin
import Foundation
import GameController
import PsylaunchCore
import SwiftUI
import UniformTypeIdentifiers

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
    let isDemo: Bool

    @Published var activePage: String = "home"
    @Published var searchQuery: String = ""
    @Published var launchState: LaunchState = .idle
    @Published var statusMessage: String = ""
    @Published var revision: Int = 0
    @Published var updateVisible: Bool = false
    @Published var updateMessage: String = ""
    @Published var availableUpdate: ReleaseUpdate? = nil
    @Published var showingWhatsNew: Bool = false
    @Published var showingChooseGame: Bool = false
    @Published var showingSnapshots: Bool = false
    @Published var showingExtractProgress: Bool = false
    @Published var extractProgress: Double = 0.0
    @Published var extractMessage: String = ""
    @Published var discoveredInstalls: [GameInstallCandidate] = []
    @Published var discoveredInstallers: [GogInstallerInfo] = []
    @Published var snapshots: [SnapshotInfo] = []
    @Published var preferredRuntime: String = ""
    @Published var showingPrep: Bool = false
    @Published var prepProgress: Double = 0.0
    @Published var prepStep: String = ""
    @Published var prepMessage: String = ""
    @Published var prepFailed: Bool = false
    @Published var prepFinished: Bool = false
    @Published var prepAllowCancel: Bool = true
    @Published var prepAllowHide: Bool = true
    @Published var prepCompleted: Bool = false
    @Published var activeRebindTitle: String? = nil
    @Published var controllerConnected: Bool = false
    @Published var controllerStyle: String = "none"
    @Published var isCapturingRebind: Bool = false
    @Published var playersOnlineText: String? = nil
    @Published var browserAllLobbies: [PsyNetLobby] = []
    @Published var browserLobbies: [PsyNetLobby] = []
    @Published var browserFilterMode: String = "all"
    @Published var browserStatus: String = ""
    @Published var browserServerText: String = ""
    @Published var browserAdvancedExpanded: Bool = false
    @Published var selectedLobbyKey: String? = nil
    @Published var directJoinText: String = ""
    @Published var multiplayerSubView: String = "join"
    @Published var sectionExpandedOverrides: [String: Bool] = [:]
    @Published var forceExpandAllSections: Bool = false
    var rebindDismissHandler: (() -> Void)? = nil

    private var activePrep: PreparationCoordinator? = nil
    private var activeExtractCancel: PrepareCancelHandle? = nil
    private var activeUpdateCancelToken: UpdateCancelToken? = nil
    private var browserLastStatus: String = ""
    private var gameProcess: Process? = nil
    private var gamePid: Int32 = 0
    private var gameStartedAt: Date? = nil
    private var activeLaunchMode: String = "default"
    private var watchingExternal: Bool = false
    private var externalWatchTimer: Timer? = nil
    private var activeObserver: NSObjectProtocol? = nil
    private let padNav = ControllerNavProcessor()
    private var padTimer: Timer? = nil
    private var statusPollTimer: Timer? = nil
    private var lastPsyNetStatus: String = ""
    private var editionCacheDir: String? = nil
    private var editionCacheVal: EditionVerification? = nil
    private var psynetPollInFlight = false
    private var directJoinProbeInFlight = false
    private var browserPingInFlight = false
    private var lanScanner: LanBeaconScanner? = nil
    private var browserRelayEndpoint: PsyNetEndpoint? = nil
    private var pendingRecoveryError: String? = nil

    init(manifest: ResolvedManifest, session: RuntimeSession, adapterRunner: GameAdapterRunner?, theme: String, isDemo: Bool = false) {
        self.manifest = manifest
        self.session = session
        self.adapterRunner = adapterRunner
        self.requestedTheme = theme
        self.isDemo = isDemo
        self.preferredRuntime = session.launcherState.preferredRuntime
        self.browserServerText = session.getPsyNetServerOverride()
        if isDemo || CommandLine.arguments.contains("--demo") || CommandLine.arguments.contains("--snapshot") {
            let mp = manifest.capabilities["multiplayer"] as? [String: Any]
            let pv = (mp?["protocolVersion"] as? Int) ?? 1
            let samples = HostingIO.sampleBrowserLobbies(protocolVersion: pv)
            self.browserAllLobbies = samples
            self.browserLobbies = HostingIO.filterBrowserLobbies(samples, mode: "all")
        } else {
            self.browserStatus = ManifestLoader.uiText(manifest.uiStrings, "ui.browser.empty")
            if session.jsonStore.recoveredFromCorruption {
                let bakName = session.jsonStore.corruptBackupURL?.lastPathComponent ?? ""
                self.statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.settings.recovered_corrupt", ["backup": bakName])
            } else if session.legacyConfigImportedThisSession {
                self.statusMessage = session.legacyImportMessage.isEmpty
                    ? ManifestLoader.uiText(manifest.uiStrings, "ui.settings.legacy_imported")
                    : session.legacyImportMessage
            }
        }

        activeObserver = NotificationCenter.default.addObserver(
            forName: NSApplication.didBecomeActiveNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                guard let self else { return }
                if (try? self.session.reloadExternalEdits()) == true {
                    self.ensureActivePageVisible()
                    self.bump()
                }
            }
        }
        if !CommandLine.arguments.contains("--snapshot") && !CommandLine.arguments.contains("--dump-ui-tree") {
            let t = Timer(timeInterval: 0.03, repeats: true) { [weak self] _ in
                Task { @MainActor in
                    self?.pollController()
                }
            }
            RunLoop.main.add(t, forMode: .common)
            padTimer = t
        }
    }

    deinit {
        padTimer?.invalidate()
        statusPollTimer?.invalidate()
        externalWatchTimer?.invalidate()
        lanScanner?.stop()
        if let obs = activeObserver {
            NotificationCenter.default.removeObserver(obs)
        }
    }

    private static func isBundleRunning(_ bundleId: String) -> Bool {
        !NSRunningApplication.runningApplications(withBundleIdentifier: bundleId).isEmpty
    }

    var isHeadlessOrDemo: Bool {
        let args = CommandLine.arguments
        return isDemo || args.contains("--demo") || args.contains("--snapshot") || args.contains("--dump-ui-tree")
    }

    private func enterExternalWatchMode() {
        watchingExternal = true
        launchState = .running
        statusMessage = ui("ui.launch.already_running")
        externalWatchTimer?.invalidate()
        externalWatchTimer = Timer.scheduledTimer(withTimeInterval: 2.5, repeats: true) { [weak self] _ in
            guard let self else { return }
            let dd = self.session.dataDir
            let gd = self.effectiveGameDir
            let m = self.manifest
            let r = self.adapterRunner
            DispatchQueue.global(qos: .utility).async { [weak self] in
                let running = RunningGameTracker.isGameRunningExternally(
                    dataDir: dd,
                    gameDir: gd,
                    manifest: m,
                    adapterRunner: r,
                    isDemo: false,
                    bundleRunningCheck: LauncherViewModel.isBundleRunning
                )
                Task { @MainActor in
                    guard let self, self.watchingExternal else { return }
                    if !running {
                        self.externalWatchTimer?.invalidate()
                        self.externalWatchTimer = nil
                        self.watchingExternal = false
                        self.launchState = .idle
                        self.restoreModsQuietly(showStatus: true)
                        self.bump()
                    }
                }
            }
        }
        bump()
    }

    private static func pathExistsOrInaccessible(_ url: URL) -> Bool {
        var st = stat()
        if lstat(url.path, &st) == 0 {
            return true
        }
        return errno != ENOENT
    }

    @discardableResult
    func ensurePendingRecoveryResolved() -> Bool {
        let dd = session.dataDir
        let gd = effectiveGameDir
        let jpath = dd.appendingPathComponent("addons/journal.json")
        let mpath = dd.appendingPathComponent("mp-mod-suspension.json")
        let hasJournal = Self.pathExistsOrInaccessible(jpath)
        let hasMp = Self.pathExistsOrInaccessible(mpath)
        if pendingRecoveryError == nil && !hasJournal && !hasMp {
            return true
        }
        if hasJournal {
            do {
                if let rec = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dd, gameDir: gd) {
                    statusMessage = ManifestLoader.uiText(
                        manifest.uiStrings,
                        "ui.addons.staged_recovered",
                        ["id": rec.id, "count": String(rec.recoveredCount)]
                    )
                }
            } catch {
                pendingRecoveryError = error.localizedDescription
                statusMessage = error.localizedDescription
                bump()
                return false
            }
        }
        if hasMp {
            do {
                let res = try ModManager.restoreSuspendedMods(session: session, isGameRunning: false)
                if res.restoredCount > 0 {
                    statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.mods.mp_restored", ["count": String(res.restoredCount)])
                    bump()
                }
            } catch {
                pendingRecoveryError = error.localizedDescription
                statusMessage = error.localizedDescription
                bump()
                return false
            }
        }
        pendingRecoveryError = nil
        return true
    }

    func restoreModsQuietly(showStatus: Bool = true) {
        do {
            let res = try ModManager.restoreSuspendedMods(session: session, isGameRunning: false)
            pendingRecoveryError = nil
            if res.restoredCount > 0 {
                if showStatus {
                    statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.mods.mp_restored", ["count": String(res.restoredCount)])
                }
                bump()
            }
        } catch {
            pendingRecoveryError = error.localizedDescription
            if showStatus {
                statusMessage = error.localizedDescription
            }
        }
    }

    func checkExternalGameOnStartup() {
        guard !isHeadlessOrDemo, launchState == .idle else { return }
        let dd = session.dataDir
        let gd = effectiveGameDir
        let m = manifest
        let r = adapterRunner
        let hasPendingJournal = Self.pathExistsOrInaccessible(dd.appendingPathComponent("addons/journal.json"))
        let hasPendingMp = Self.pathExistsOrInaccessible(dd.appendingPathComponent("mp-mod-suspension.json"))
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let running = RunningGameTracker.isGameRunningExternally(
                dataDir: dd,
                gameDir: gd,
                manifest: m,
                adapterRunner: r,
                isDemo: false,
                bundleRunningCheck: LauncherViewModel.isBundleRunning
            )
            Task { @MainActor in
                guard let self else { return }
                if running {
                    if self.launchState == .idle {
                        self.enterExternalWatchMode()
                    }
                    return
                }
                if hasPendingJournal || hasPendingMp {
                    self.ensurePendingRecoveryResolved()
                }
            }
        }
    }

    func ui(_ key: String) -> String {
        ManifestLoader.uiText(manifest.uiStrings, key)
    }

    func bump() {
        revision &+= 1
    }

    var simpleModeSupported: Bool {
        session.simpleModeSupported
    }

    var simpleModeEnabled: Bool {
        let _ = revision
        return session.getSimpleMode()
    }

    func setSimpleMode(_ enabled: Bool) {
        try? session.setSimpleMode(enabled, save: true)
        ensureActivePageVisible()
        bump()
    }

    func ensureActivePageVisible() {
        guard activePage != "home" else { return }
        if let tab = manifest.tab(id: activePage),
           !session.isVisible(tab.visibleWhen) || session.isTabHiddenBySimpleMode(tab.id) {
            activePage = visibleTabs.first?.id ?? "home"
        }
    }

    func mergedKnownInstalls(snapshotDemo: Bool = false) -> [(path: String, source: String, label: String)] {
        if snapshotDemo {
            return [(path: "<GAME_DIR>", source: "steam", label: manifest.productName)]
        }
        var out: [(path: String, source: String, label: String)] = []
        var seen = Set<String>()
        func add(_ path: String, _ source: String, _ label: String) {
            let cleaned = path.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !cleaned.isEmpty, seen.insert(cleaned).inserted else { return }
            out.append((path: cleaned, source: source.isEmpty ? "native" : source, label: label))
        }
        let activePath = session.gameDir.path
        if !activePath.isEmpty && GameInstaller.hasFileMarkers(at: session.gameDir, manifest: manifest).ok {
            var src = "native"
            var lbl = ""
            if let existing = session.launcherState.knownInstalls.first(where: { $0["path"] == activePath }) {
                src = existing["source"] ?? "native"
                lbl = existing["label"] ?? ""
            }
            add(activePath, src, lbl)
        }
        for cand in discoveredInstalls {
            add(cand.url.path, cand.source, cand.label)
        }
        for ki in session.launcherState.knownInstalls {
            let kp = (ki["path"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            if !kp.isEmpty && GameInstaller.hasFileMarkers(at: URL(fileURLWithPath: kp, isDirectory: true), manifest: manifest).ok {
                add(kp, ki["source"] ?? "native", ki["label"] ?? "")
            }
        }
        return out
    }

    func useKnownInstall(_ path: String) {
        session.setGameDir(URL(fileURLWithPath: path, isDirectory: true))
        invalidateEditionCache()
        showingChooseGame = false
        bump()
    }

    func updatePreferredRuntime(_ runtimeId: String) {
        preferredRuntime = runtimeId
        session.launcherState.setPreferredRuntime(runtimeId)
        bump()
    }

    func startOnboardingScan() {
        guard !isHeadlessOrDemo else { return }
        let m = manifest
        let runner = adapterRunner
        let dataDir = session.dataDir
        let installerEnabled = m.capabilityEnabled("installer")
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let found = GameInstaller.discoverGameInstalls(manifest: m, adapterRunner: runner, dataDir: dataDir)
            let installers = installerEnabled ? GameInstaller.discoverGogInstallers(manifest: m) : []
            Task { @MainActor in
                guard let self else { return }
                self.discoveredInstalls = found
                self.discoveredInstallers = installers
                for cand in found {
                    self.session.launcherState.addKnownInstall(cand.url.path, source: cand.source, label: cand.label, save: false)
                }
                if !found.isEmpty {
                    try? self.session.launcherState.save()
                }
                self.bump()
            }
        }
    }

    func startBackgroundDiscoveryIfNeeded() {
        guard session.launcherState.gameDir.isEmpty,
              !FileManager.default.fileExists(atPath: session.gameDir.path) else { return }
        let m = manifest
        let runner = adapterRunner
        let dataDir = session.dataDir
        let installerEnabled = m.capabilityEnabled("installer")
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let found = GameInstaller.discoverGameInstalls(manifest: m, adapterRunner: runner, dataDir: dataDir)
            let installers = installerEnabled ? GameInstaller.discoverGogInstallers(manifest: m) : []
            Task { @MainActor in
                guard let self else { return }
                self.discoveredInstalls = found
                self.discoveredInstallers = installers
                for cand in found {
                    self.session.launcherState.addKnownInstall(cand.url.path, source: cand.source, label: cand.label, save: false)
                }
                if !found.isEmpty {
                    try? self.session.launcherState.save()
                }
                if found.count == 1 {
                    self.session.setGameDir(found[0].url)
                    self.invalidateEditionCache()
                    self.bump()
                } else if found.count > 1 {
                    self.showingChooseGame = true
                    self.bump()
                } else {
                    self.bump()
                }
            }
        }
    }

    var effectiveGameDir: URL {
        session.gameDir
    }

    func invalidateEditionCache() {
        editionCacheDir = nil
        editionCacheVal = nil
    }

    func getEditionVerification(forceRefresh: Bool = false) -> EditionVerification {
        let gdPath = effectiveGameDir.path
        if !forceRefresh, let cached = editionCacheVal, editionCacheDir == gdPath {
            return cached
        }
        let args = CommandLine.arguments
        let headless = args.contains("--demo") || args.contains("--snapshot") || args.contains("--dump-ui-tree")
        let invokeAdapter = !headless && adapterRunner != nil
        let res = GameInstaller.verifyGameEdition(
            gameDir: effectiveGameDir,
            manifest: manifest,
            adapterRunner: invokeAdapter ? adapterRunner : nil,
            dataDir: invokeAdapter ? session.dataDir : nil,
            invokeAdapter: invokeAdapter
        )
        editionCacheDir = gdPath
        editionCacheVal = res
        return res
    }

    var editionStatus: (ready: Bool, title: String, subtitle: String) {
        let _ = revision
        let ed = getEditionVerification()
        var sub = ed.subtitle
        if !isHeadlessOrDemo && sub.contains("<GAME_DIR>") {
            sub = sub.replacingOccurrences(of: "<GAME_DIR>", with: GameInstaller.displayGamePath(effectiveGameDir))
        }
        return (ed.ready, ed.title, sub)
    }

    var resolvedThemeName: String {
        if requestedTheme == "light" || requestedTheme == "dark" {
            return requestedTheme
        }
        let match = NSApp.effectiveAppearance.bestMatch(from: [.darkAqua, .aqua])
        return match == .darkAqua ? "dark" : "light"
    }

    var searchHits: [SearchHit] {
        let _ = revision
        let trimmed = searchQuery.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return [] }
        let rawHits = SettingsSearch.search(manifest: manifest, query: trimmed, limit: max(24, manifest.controlsById.count))
        var out: [SearchHit] = []
        for hit in rawHits {
            guard let tab = manifest.tab(id: hit.tabId),
                  session.isVisible(tab.visibleWhen),
                  !session.isTabHiddenBySimpleMode(tab.id) else { continue }
            var foundVisible = false
            for sec in tab.sections where session.isVisible(sec.visibleWhen) {
                if let ctrl = sec.controls.first(where: { $0.id == hit.controlId }),
                   session.isVisible(ctrl.visibleWhen),
                   !session.isControlHiddenBySimpleMode(ctrl.id) {
                    foundVisible = true
                    break
                }
            }
            if foundVisible {
                out.append(hit)
                if out.count >= 12 { break }
            }
        }
        return out
    }

    var visibleTabs: [TabSpec] {
        let _ = revision
        return manifest.tabs.filter { session.isVisible($0.visibleWhen) && !session.isTabHiddenBySimpleMode($0.id) }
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
                let picked = URL(fileURLWithPath: path)
                let resolved = GameInstaller.resolveChosenGameDir(picked, manifest: manifest) ?? picked
                session.setGameDir(resolved)
            }
            try session.setValue(controlId, value: value, save: true, adapterRunner: adapterRunner)
            if controlId == "appearance", let themeVal = value as? String {
                SnapshotRenderer.applyAppearance(theme: themeVal)
            }
        } catch {
            statusMessage = error.localizedDescription
        }
        ensureActivePageVisible()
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
        ensureActivePageVisible()
        bump()
    }

    func generateProblemReport() {
        let ed = getEditionVerification()
        let report = ProblemReportGenerator.generate(
            manifest: manifest,
            dataDir: session.dataDir,
            gameDir: effectiveGameDir,
            editionStatus: ed.status,
            editionLabel: ed.subtitle,
            settings: session.allSettingsSnapshot(includeSecrets: false),
            extraSecrets: session.collectSecretValues(),
            adapterRunner: adapterRunner
        )
        let outURL = session.dataDir.appendingPathComponent("problem-report.txt")
        do {
            try ProblemReportGenerator.write(report, to: outURL)
            statusMessage = "\(ui("ui.report.saved")): \(outURL.lastPathComponent)"
        } catch {
            statusMessage = error.localizedDescription
        }
        bump()
    }

    func setAvailableUpdate(_ update: ReleaseUpdate?) {
        availableUpdate = update
        if let update {
            updateMessage = "\(ui("ui.update.available")): \(update.tag)"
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

    func dismissOrCancelUpdate() {
        if updateInProgress {
            activeUpdateCancelToken?.cancel()
            return
        }
        if let upd = availableUpdate {
            session.launcherState.setDismissedUpdateTag(upd.tag)
            setAvailableUpdate(nil)
        }
    }

    func checkForUpdates(quiet: Bool = false) {
        guard let repo = manifest.product["repository"] as? String, !repo.isEmpty,
              let upCap = manifest.capabilities["updater"] as? [String: Any],
              JsonValues.asBool(upCap["enabled"]) == true else {
            if !quiet {
                statusMessage = ui("ui.update.up_to_date")
            }
            return
        }
        let prefix = (upCap["assetPrefix"] as? String) ?? ""
        let includePre = (session.getValue("update_channel") as? String) == "prerelease"
        let currentTag = "v\(manifest.productVersion)"
        let etag = session.launcherState.updateEtag
        let resetUtc = session.launcherState.updateRateLimitResetUtc
        let cacheURL = session.dataDir.appendingPathComponent("updates/releases-cache.json")
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            do {
                let res = try SelfUpdater.checkForUpdatesDetailed(
                    repository: repo,
                    currentTag: currentTag,
                    assetPrefix: prefix,
                    includePrereleases: includePre,
                    etag: etag,
                    rateLimitResetUTC: resetUtc,
                    cacheURL: cacheURL
                )
                Task { @MainActor in
                    guard let self else { return }
                    self.session.launcherState.setLastUpdateCheckUtc()
                    self.session.launcherState.setUpdateEtag(res.etag)
                    self.session.launcherState.setUpdateRateLimitResetUtc(res.rateLimitResetUTC)
                    if res.rateLimited {
                        if !quiet {
                            self.statusMessage = self.ui("ui.update.rate_limited")
                        }
                        return
                    }
                    if let found = res.update {
                        if quiet && found.tag == self.session.launcherState.dismissedUpdateTag {
                            self.setAvailableUpdate(nil)
                        } else {
                            self.setAvailableUpdate(found)
                        }
                    } else {
                        self.setAvailableUpdate(nil)
                        if !quiet {
                            self.statusMessage = self.ui("ui.update.up_to_date")
                        }
                    }
                }
            } catch {
                Task { @MainActor in
                    guard let self else { return }
                    if quiet {
                        self.session.launcherState.setLastUpdateCheckUtc()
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

    private var isGameActiveOrExternal: Bool {
        if launchState != .idle { return true }
        if isHeadlessOrDemo { return false }
        return RunningGameTracker.isGameRunningExternally(
            dataDir: session.dataDir,
            gameDir: effectiveGameDir,
            manifest: manifest,
            adapterRunner: adapterRunner,
            isDemo: false,
            bundleRunningCheck: Self.isBundleRunning
        )
    }

    func openUpdateAction() {
        guard !updateInProgress, let upd = availableUpdate else { return }
        if isGameActiveOrExternal {
            statusMessage = ui("ui.update.game_running")
            return
        }
        let targetApp = Bundle.main.bundleURL
        let mode = SelfUpdater.detectInstallMode(installURL: targetApp)
        if mode.canSelfInstall,
           let asset = SelfUpdater.selectPlatformAsset(update: upd, platform: "macos", assetPrefix: updaterAssetPrefix) {
            let upCap = manifest.capabilities["updater"] as? [String: Any]
            let maxBytes = Int64(JsonValues.asInt(upCap?["maxAssetBytes"]) ?? Int(SelfUpdater.defaultMaxAssetBytes))
            let bundleId = (upCap?["bundleId"] as? String) ?? (Bundle.main.bundleIdentifier ?? "")
            let oldVersion = "v\(manifest.productVersion)"
            let launchArgs = Array(CommandLine.arguments.dropFirst())
            let dlURL: URL
            do {
                dlURL = try SelfUpdater.safeAssetDownloadURL(
                    updatesDir: session.dataDir.appendingPathComponent("updates", isDirectory: true),
                    assetName: asset.name
                )
            } catch {
                statusMessage = error.localizedDescription
                return
            }
            let token = UpdateCancelToken()
            activeUpdateCancelToken = token
            updateInProgress = true
            let uiStrings = manifest.uiStrings
            let txMgr = UpdateTransactionManager(dataDir: session.dataDir)
            statusMessage = ManifestLoader.uiText(uiStrings, "ui.update.downloading", ["tag": upd.tag])
            var lastReportedPct = -1
            Task.detached(priority: .userInitiated) { [weak self] in
                defer { try? FileManager.default.removeItem(at: dlURL) }
                do {
                    _ = try SelfUpdater.verifyAndDownloadAsset(
                        update: upd,
                        asset: asset,
                        destURL: dlURL,
                        maxBytes: maxBytes,
                        cancelToken: token,
                        onProgress: { written, total in
                            guard total > 0 else { return }
                            let pct = min(100, Int((written * 100) / total))
                            if pct == lastReportedPct { return }
                            lastReportedPct = pct
                            let msg = ManifestLoader.uiText(
                                uiStrings,
                                "ui.update.downloading_progress",
                                ["tag": upd.tag, "percent": String(pct)]
                            )
                            Task { @MainActor in
                                self?.statusMessage = msg
                            }
                        }
                    )
                    if token.isCancelled {
                        throw UpdateCanceledError()
                    }
                    let readyToSwap = await MainActor.run { [weak self] () -> Bool in
                        guard let self else { return false }
                        if self.isGameActiveOrExternal {
                            self.activeUpdateCancelToken = nil
                            self.updateInProgress = false
                            self.statusMessage = self.ui("ui.update.game_running")
                            return false
                        }
                        self.statusMessage = ManifestLoader.uiText(uiStrings, "ui.update.installing", ["tag": upd.tag])
                        return true
                    }
                    if !readyToSwap { return }
                    _ = try txMgr.applyDmgUpdate(
                        dmgURL: dlURL,
                        targetAppURL: targetApp,
                        newVersion: upd.tag,
                        expectedBundleId: bundleId,
                        expectedVersion: upd.tag
                    )
                    let bakURL = targetApp.deletingLastPathComponent().appendingPathComponent(".\(targetApp.lastPathComponent).bak", isDirectory: true)
                    try txMgr.launchWatchdogRelaunch(
                        pid: ProcessInfo.processInfo.processIdentifier,
                        appURL: targetApp,
                        backupURL: bakURL,
                        oldVersion: oldVersion,
                        launchArgs: launchArgs
                    )
                    await MainActor.run {
                        NSApp.terminate(nil)
                    }
                } catch is UpdateCanceledError {
                    await MainActor.run { [weak self] in
                        guard let self else { return }
                        self.activeUpdateCancelToken = nil
                        self.updateInProgress = false
                        self.statusMessage = self.ui("ui.update.canceled")
                    }
                } catch {
                    await MainActor.run { [weak self] in
                        guard let self else { return }
                        self.activeUpdateCancelToken = nil
                        self.updateInProgress = false
                        self.statusMessage = error.localizedDescription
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

    func startPreparation(
        actionId: String? = nil,
        payload: [String: Any] = [:],
        autoCloseOnSuccess: Bool = false,
        onSuccess: (() -> Void)? = nil
    ) {
        guard let runner = adapterRunner else { return }
        if activePrep != nil {
            showingPrep = true
            return
        }
        let allowCancel = manifest.preparationSupportsCancel(actionId: actionId)
        let allowHide = manifest.preparationSupportsHide(actionId: actionId)
        let prCap = manifest.capabilities["problemReport"] as? [String: Any]
        let patterns = (prCap?["redactPatterns"] as? [String]) ?? []
        let coord = PreparationCoordinator(
            dataDir: session.dataDir,
            gameDir: effectiveGameDir,
            customPatterns: patterns,
            allowCancel: allowCancel
        )
        activePrep = coord
        prepAllowCancel = allowCancel
        prepAllowHide = allowHide
        prepCompleted = false
        prepProgress = 0.0
        prepStep = ui("ui.prep.starting")
        prepMessage = allowCancel ? "" : ui("ui.prep.cannot_cancel")
        prepFailed = false
        prepFinished = false
        showingPrep = true

        let manifestCopy = manifest
        let settings = session.allSettingsSnapshot(includeSecrets: false)
        let secrets = session.collectSecretValues()
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let res = coord.run(runner: runner, settings: settings, payload: payload, secrets: secrets) { frac, msg, step in
                Task { @MainActor in
                    self?.prepProgress = max(0.0, min(1.0, frac))
                    if !step.isEmpty { self?.prepStep = step }
                    if !allowCancel && msg.isEmpty {
                        self?.prepMessage = self?.ui("ui.prep.cannot_cancel") ?? ""
                    } else {
                        self?.prepMessage = msg
                    }
                }
            }
            Task { @MainActor in
                guard let self else { return }
                self.prepFinished = true
                if res.ok {
                    self.prepProgress = 1.0
                    let comp = PreparationCoordinator.resolveCompletion(res, manifest: manifestCopy)
                    if let dir = comp.validatedGameDir {
                        self.session.setGameDir(dir)
                    }
                    if comp.refreshSettings {
                        self.session.reloadAllStores()
                    }
                    self.invalidateEditionCache()
                    let statusText = comp.invalidGameDir
                        ? self.ui("ui.prep.invalid_game_dir")
                        : (!comp.message.isEmpty ? comp.message : self.ui("ui.home.status.ready"))
                    self.statusMessage = statusText
                    if autoCloseOnSuccess && !comp.invalidGameDir {
                        self.showingPrep = false
                        self.activePrep = nil
                        onSuccess?()
                    } else if !comp.message.isEmpty || comp.invalidGameDir {
                        self.prepCompleted = true
                        self.prepStep = self.ui("ui.prep.complete")
                        self.prepMessage = statusText
                        self.showingPrep = true
                        if !comp.invalidGameDir { onSuccess?() }
                    } else {
                        self.showingPrep = false
                        self.activePrep = nil
                        onSuccess?()
                    }
                } else if res.canceled {
                    self.showingPrep = false
                    self.activePrep = nil
                    self.statusMessage = self.ui("ui.prep.canceled")
                } else {
                    self.prepFailed = true
                    self.prepStep = self.ui("ui.prep.failed")
                    self.prepMessage = res.errorMessage
                    self.showingPrep = true
                }
                self.bump()
            }
        }
    }

    func cancelOrClosePrep() {
        if prepFinished {
            showingPrep = false
            activePrep = nil
        } else if prepAllowCancel {
            activePrep?.cancel()
        }
    }

    func onPrepSheetDismissed() {
        if prepFinished {
            activePrep = nil
        }
    }

    func exportPrepFailureLog() {
        guard let coord = activePrep else { return }
        let outURL = session.dataDir.appendingPathComponent("prepare-failure.log")
        do {
            try coord.exportFailureLog(to: outURL, extraSecrets: session.collectSecretValues())
            statusMessage = "\(ui("ui.prep.export_log")): \(outURL.lastPathComponent)"
        } catch {
            statusMessage = error.localizedDescription
        }
    }

    func runAction(builtinAction: String?, actionId: String?, linkKey: String? = nil) {
        if builtinAction == "open_game_folder" {
            openGameFolder()
            return
        }
        if builtinAction == "open_saves_folder" || builtinAction == "open_logs_folder" || builtinAction == "open_data_folder" {
            try? FileManager.default.createDirectory(at: session.dataDir, withIntermediateDirectories: true)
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
        if builtinAction == "create_snapshot" {
            guard let snapCap = manifest.capabilities["snapshots"] as? [String: Any],
                  JsonValues.asBool(snapCap["enabled"]) == true else { return }
            createNewSnapshot()
            return
        }
        if builtinAction == "manage_snapshots" {
            guard let snapCap = manifest.capabilities["snapshots"] as? [String: Any],
                  JsonValues.asBool(snapCap["enabled"]) == true else { return }
            openSnapshots()
            return
        }
        if builtinAction == "open_link" {
            if let lk = linkKey,
               let links = manifest.product["links"] as? [String: String],
               let raw = links[lk],
               let url = URL(string: raw),
               url.scheme == "https" {
                NSWorkspace.shared.open(url)
            }
            return
        }
        if actionId == "prepare_install" || actionId == "prepare_recomp" {
            startPreparation(actionId: actionId)
            return
        }
        if let actionId, let runner = adapterRunner {
            do {
                let res = try runner.invoke(
                    hook: "run_action",
                    gameDir: effectiveGameDir.path,
                    dataDir: session.dataDir.path,
                    settings: session.allSettingsSnapshot(includeSecrets: false),
                    payload: ["actionId": actionId, "controller": session.buildControllerContext()],
                    secrets: session.collectSecretValues()
                )
                if res.ok {
                    if let msg = res.result?["message"] as? String {
                        statusMessage = msg
                    }
                    if JsonValues.asBool(res.result?["refreshSettings"]) == true {
                        invalidateEditionCache()
                        session.reloadAllStores()
                        ensureActivePageVisible()
                        bump()
                    }
                } else if let err = res.errorMessage {
                    statusMessage = err
                }
            } catch {
                statusMessage = error.localizedDescription
            }
        }
    }

    func openSnapshots() {
        snapshots = session.listSnapshots()
        showingSnapshots = true
        bump()
    }

    func createNewSnapshot() {
        do {
            let info = try session.createSnapshot()
            snapshots = session.listSnapshots()
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.created", ["id": info.id])
            bump()
        } catch {
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.failed", ["reason": error.localizedDescription])
            bump()
        }
    }

    func restoreSnapshotItem(_ snapshotId: String) {
        do {
            let info = try session.restoreSnapshot(snapshotId)
            invalidateEditionCache()
            ensureActivePageVisible()
            snapshots = session.listSnapshots()
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.restored", ["id": info.id])
            bump()
        } catch {
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.failed", ["reason": error.localizedDescription])
            bump()
        }
    }

    func deleteSnapshotItem(_ snapshotId: String) {
        do {
            _ = try session.deleteSnapshot(snapshotId)
            snapshots = session.listSnapshots()
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.deleted", ["id": snapshotId])
            bump()
        } catch {
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.snapshots.failed", ["reason": error.localizedDescription])
            bump()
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

    func cancelExtract() {
        activeExtractCancel?.cancel()
    }

    func selectGameFolder(_ url: URL) {
        let gog = GameInstaller.inspectGogInstaller(at: url, manifest: manifest)
        if gog.found {
            guard gog.complete else {
                statusMessage = "\(ui("ui.installer.missing_parts")): \(gog.missingParts.joined(separator: ", "))"
                return
            }
            guard !showingExtractProgress else { return }
            showingChooseGame = false
            let cancel = PrepareCancelHandle()
            activeExtractCancel = cancel
            extractProgress = 0.05
            extractMessage = ui("ui.installer.extracting")
            statusMessage = extractMessage
            showingExtractProgress = true
            let manifestCopy = manifest
            DispatchQueue.global(qos: .userInitiated).async { [weak self] in
                do {
                    let dest = try GameInstaller.extractGogInstaller(
                        at: url,
                        manifest: manifestCopy,
                        onProgress: { [weak self] frac, text in
                            Task { @MainActor in
                                guard let self else { return }
                                self.extractProgress = max(0.0, min(1.0, frac))
                                self.extractMessage = text
                                self.statusMessage = text
                            }
                        },
                        cancelHandle: cancel
                    )
                    Task { @MainActor in
                        guard let self else { return }
                        self.activeExtractCancel = nil
                        self.showingExtractProgress = false
                        self.session.setGameDir(dest)
                        self.invalidateEditionCache()
                        self.statusMessage = self.ui("ui.installer.complete")
                        self.bump()
                    }
                } catch is InstallerCanceledError {
                    Task { @MainActor in
                        guard let self else { return }
                        self.activeExtractCancel = nil
                        self.showingExtractProgress = false
                        self.statusMessage = self.ui("ui.installer.canceled")
                        self.bump()
                    }
                } catch {
                    Task { @MainActor in
                        guard let self else { return }
                        self.activeExtractCancel = nil
                        self.showingExtractProgress = false
                        self.statusMessage = error.localizedDescription
                        self.bump()
                    }
                }
            }
            return
        }
        let resolved = GameInstaller.resolveChosenGameDir(url, manifest: manifest) ?? url
        session.setGameDir(resolved)
        invalidateEditionCache()
        statusMessage = GameInstaller.displayGamePath(resolved)
        bump()
    }

    func chooseGameFolder() {
        showingChooseGame = true
        if discoveredInstalls.isEmpty && !isHeadlessOrDemo {
            startOnboardingScan()
        }
        bump()
    }

    func pickGameFolderFromDialog() {
        showingChooseGame = false
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = false
        panel.title = ui("ui.installer.choose_folder")
        if panel.runModal() == .OK, let url = panel.url {
            selectGameFolder(url)
        }
    }

    func pickGogInstallerFromDialog() {
        showingChooseGame = false
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.allowsMultipleSelection = false
        if let exeType = UTType(filenameExtension: "exe") {
            panel.allowedContentTypes = [exeType]
        }
        panel.title = ui("ui.installer.choose_installer")
        if panel.runModal() == .OK, let url = panel.url {
            selectGameFolder(url)
        }
    }

    @discardableResult
    private func writeLaunchSessionIfNeeded(launchMode: String, invite: [String: Any]?) throws -> Bool {
        let args = CommandLine.arguments
        if args.contains("--demo") || args.contains("--snapshot") || args.contains("--dump-ui-tree") { return false }
        guard let payload = session.buildLaunchSessionPayload(launchMode: launchMode, invite: invite) else {
            return false
        }
        try PsyNetFiles.writeSession(dataDir: session.dataDir, session: payload)
        return true
    }

    private func startStatusPolling() {
        statusPollTimer?.invalidate()
        lastPsyNetStatus = ""
        let dataDir = session.dataDir
        statusPollTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            Task { @MainActor in
                guard let self, self.launchState == .running else { return }
                let st = PsyNetFiles.readStatus(dataDir: dataDir)
                let text = PsyNetFiles.formatStatus(st, uiStrings: self.manifest.uiStrings)
                if !text.isEmpty && text != self.lastPsyNetStatus {
                    self.lastPsyNetStatus = text
                    self.statusMessage = text
                    self.bump()
                }
            }
        }
    }

    private func stopStatusPolling() {
        statusPollTimer?.invalidate()
        statusPollTimer = nil
        lastPsyNetStatus = ""
    }

    func launchGame(launchMode: String = "default", invite: [String: Any]? = nil, skipPreLaunch: Bool = false) {
        guard launchState == .idle else { return }
        let status = editionStatus
        guard status.ready else {
            statusMessage = status.subtitle.isEmpty ? ui("ui.home.status.missing_game") : status.subtitle
            return
        }
        if !isHeadlessOrDemo && RunningGameTracker.isGameRunningExternally(
            dataDir: session.dataDir,
            gameDir: effectiveGameDir,
            manifest: manifest,
            adapterRunner: adapterRunner,
            isDemo: false,
            bundleRunningCheck: Self.isBundleRunning
        ) {
            enterExternalWatchMode()
            return
        }
        if !isHeadlessOrDemo && !ensurePendingRecoveryResolved() {
            return
        }
        if !skipPreLaunch && !isHeadlessOrDemo, adapterRunner != nil,
           PreparationCoordinator.needsPreLaunchPrepare(manifest: manifest, dataDir: session.dataDir, gameDir: effectiveGameDir) {
            statusMessage = ui("ui.launch.rebuilding")
            let modeCopy = launchMode.isEmpty ? "default" : launchMode
            startPreparation(
                actionId: "prepare_recomp",
                payload: ["reason": "pre_launch", "launchMode": modeCopy],
                autoCloseOnSuccess: true,
                onSuccess: { [weak self] in
                    guard let self else { return }
                    PreparationCoordinator.recordPreLaunchStamp(manifest: self.manifest, dataDir: self.session.dataDir, gameDir: self.effectiveGameDir)
                    self.launchGame(launchMode: launchMode, invite: invite, skipPreLaunch: true)
                }
            )
            return
        }
        if launchMode == "multiplayer_host" && !isHeadlessOrDemo,
           let mp = manifest.capabilities["multiplayer"] as? [String: Any],
           JsonValues.asBool(mp["checkHostPort"]) == true {
            let port = session.getHostingPort()
            if port < 1 || port > 65535 {
                statusMessage = ui("ui.hosting.port_invalid")
                return
            }
            let check = PsyNetClient.checkUdpPortAvailable(port: port)
            if !check.available && check.errorCode == "port_in_use" {
                statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.hosting.port_in_use", ["port": String(port)])
                return
            }
        }
        var wroteSession = false
        var suspendedMods = false
        do {
            if !isHeadlessOrDemo && ModManager.isMultiplayerLaunchMode(launchMode) {
                let susp = try ModManager.suspendModsForMp(session: session)
                if susp.suspendedCount > 0 {
                    suspendedMods = true
                    statusMessage = ui("ui.mods.mp_suspended")
                    bump()
                }
            }
            wroteSession = try writeLaunchSessionIfNeeded(launchMode: launchMode, invite: invite)
            let plan = try session.assembleLaunchPlan(adapterRunner: adapterRunner, launchMode: launchMode, invite: invite)
            guard !plan.executable.isEmpty else {
                if wroteSession { _ = PsyNetFiles.deleteSession(dataDir: session.dataDir) }
                if suspendedMods { restoreModsQuietly(showStatus: true) }
                return
            }
            if !plan.preflightWarnings.isEmpty {
                let alert = NSAlert()
                alert.alertStyle = .warning
                alert.messageText = ui("ui.launch.warnings.title")
                alert.informativeText = plan.preflightWarnings.joined(separator: "\n")
                alert.addButton(withTitle: ui("ui.launch.warnings.continue"))
                alert.addButton(withTitle: ui("ui.launch.warnings.cancel"))
                guard alert.runModal() == .alertFirstButtonReturn else {
                    if wroteSession { _ = PsyNetFiles.deleteSession(dataDir: session.dataDir) }
                    if suspendedMods { restoreModsQuietly(showStatus: true) }
                    return
                }
            }
            try spawnLaunchPlan(plan, launchMode: launchMode, invite: invite, wroteSession: wroteSession, suspendedMods: suspendedMods)
        } catch {
            if wroteSession { _ = PsyNetFiles.deleteSession(dataDir: session.dataDir) }
            if suspendedMods { restoreModsQuietly(showStatus: false) }
            stopStatusPolling()
            launchState = .idle
            statusMessage = error.localizedDescription
            bump()
        }
    }

    private func spawnLaunchPlan(
        _ plan: LaunchPlan,
        launchMode: String = "default",
        invite: [String: Any]? = nil,
        wroteSession: Bool = false,
        suspendedMods: Bool = false
    ) throws {
        let exeURL = RuntimeSession.resolveLaunchExecutable(plan.executable, cwd: plan.cwd)
        var isDir: ObjCBool = false
        guard FileManager.default.fileExists(atPath: exeURL.path, isDirectory: &isDir),
              !isDir.boolValue,
              FileManager.default.isExecutableFile(atPath: exeURL.path) else {
            if wroteSession { _ = PsyNetFiles.deleteSession(dataDir: session.dataDir) }
            if suspendedMods { restoreModsQuietly(showStatus: false) }
            statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.launch.exe_not_found", ["executable": plan.executable])
            return
        }
        var didWrite = wroteSession
        if !didWrite {
            do {
                didWrite = try writeLaunchSessionIfNeeded(launchMode: launchMode, invite: invite)
            } catch {
                if suspendedMods { restoreModsQuietly(showStatus: false) }
                throw error
            }
        }
        let effMode = launchMode.isEmpty ? "default" : launchMode
        activeLaunchMode = effMode
        watchingExternal = false
        launchState = .starting
        bump()
        let proc = Process()
        proc.executableURL = exeURL
        proc.arguments = plan.args
        proc.currentDirectoryURL = URL(fileURLWithPath: plan.cwd)
        var env = ProcessInfo.processInfo.environment
        for key in plan.unsetEnv { env.removeValue(forKey: key) }
        for (k, v) in plan.env { env[k] = v }
        if plan.env["PSYLAUNCH_DATA_DIR"] == nil {
            env["PSYLAUNCH_DATA_DIR"] = session.dataDir.path
        }
        if plan.env["PSYNET_SESSION_PATH"] == nil {
            env["PSYNET_SESSION_PATH"] = session.dataDir.appendingPathComponent(PsyNetFiles.sessionFilename).path
        }
        if plan.env["PSYNET_STATUS_PATH"] == nil {
            env["PSYNET_STATUS_PATH"] = session.dataDir.appendingPathComponent(PsyNetFiles.statusFilename).path
        }
        for (k, v) in plan.secretEnv { env[k] = v }
        proc.environment = env
        let dataDirForCleanup = session.dataDir
        let gameDirForHooks = effectiveGameDir
        let runnerForHooks = adapterRunner
        let settingsForHooks = session.allSettingsSnapshot(includeSecrets: false)
        let secretsForHooks = session.collectSecretValues()
        let startedAt = Date()
        let recompCap = manifest.capabilities["recomp"] as? [String: Any]
        let bundleId = (recompCap?["bundleId"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        proc.terminationHandler = { [weak self] finishedProc in
            let exitCode = finishedProc.terminationStatus
            let pid = finishedProc.processIdentifier
            let durationMs = max(0, Int64(Date().timeIntervalSince(startedAt) * 1000.0))
            RunningGameTracker.clearGameRecord(dataDir: dataDirForCleanup, pid: pid)
            _ = PsyNetFiles.deleteSession(dataDir: dataDirForCleanup)
            var suppressWarning = false
            var refreshSettings = false
            var failureMessage = ""
            if let runnerForHooks {
                let exitRes = runnerForHooks.invokeOptional(
                    hook: "on_game_exited",
                    gameDir: gameDirForHooks.path,
                    dataDir: dataDirForCleanup.path,
                    settings: settingsForHooks,
                    payload: [
                        "pid": Int(pid),
                        "exitCode": Int(exitCode),
                        "launchMode": effMode,
                        "durationMs": Int(durationMs),
                    ],
                    secrets: secretsForHooks
                )
                if let exitRes, exitRes.ok, let body = exitRes.result {
                    suppressWarning = JsonValues.asBool(body["suppressExitWarning"]) == true
                    refreshSettings = JsonValues.asBool(body["refreshSettings"]) == true
                    if let rawFail = body["failureMessage"] as? String {
                        failureMessage = rawFail.trimmingCharacters(in: .whitespacesAndNewlines)
                    }
                }
            }
            let finalSuppress = suppressWarning
            let finalRefresh = refreshSettings
            let finalFailure = failureMessage
            Task { @MainActor in
                guard let self else { return }
                self.stopStatusPolling()
                self.gameProcess = nil
                self.gamePid = 0
                self.gameStartedAt = nil
                self.launchState = .idle
                self.activeLaunchMode = "default"
                let hasFailureNotice = !finalSuppress && (!finalFailure.isEmpty || exitCode != 0)
                self.restoreModsQuietly(showStatus: !hasFailureNotice)
                if finalRefresh {
                    self.invalidateEditionCache()
                    self.session.reloadAllStores()
                    self.ensureActivePageVisible()
                }
                if !finalSuppress {
                    if !finalFailure.isEmpty {
                        self.statusMessage = ManifestLoader.uiText(self.manifest.uiStrings, "ui.launch.exited_failed", ["reason": finalFailure])
                    } else if exitCode != 0 {
                        self.statusMessage = ManifestLoader.uiText(self.manifest.uiStrings, "ui.launch.exited_nonzero", ["code": String(exitCode)])
                    }
                }
                self.bump()
            }
        }
        do {
            try proc.run()
        } catch {
            if didWrite { _ = PsyNetFiles.deleteSession(dataDir: dataDirForCleanup) }
            if suspendedMods { restoreModsQuietly(showStatus: false) }
            stopStatusPolling()
            activeLaunchMode = "default"
            throw error
        }
        gameProcess = proc
        gamePid = proc.processIdentifier
        gameStartedAt = startedAt
        RunningGameTracker.recordGameStarted(dataDir: session.dataDir, pid: gamePid, exePath: exeURL.path, bundleId: bundleId)
        launchState = .running
        startStatusPolling()
        if let runnerForHooks {
            let pid = gamePid
            let exePath = exeURL.path
            DispatchQueue.global(qos: .utility).async {
                _ = runnerForHooks.invokeOptional(
                    hook: "on_game_launched",
                    gameDir: gameDirForHooks.path,
                    dataDir: dataDirForCleanup.path,
                    settings: settingsForHooks,
                    payload: ["pid": Int(pid), "launchMode": effMode, "executable": exePath],
                    secrets: secretsForHooks
                )
            }
        }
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

    func isSectionExpanded(tabId: String, section: SectionSpec) -> Bool {
        if forceExpandAllSections || !section.collapsible { return true }
        let key = "\(tabId):\(section.id)"
        if let overrideVal = sectionExpandedOverrides[key] { return overrideVal }
        return !section.defaultCollapsed
    }

    func setSectionExpanded(tabId: String, sectionId: String, expanded: Bool) {
        sectionExpandedOverrides["\(tabId):\(sectionId)"] = expanded
    }

    func currentControllerState() -> ControllerState {
        let controllers = GCController.controllers()
        var buttons = Set<String>()
        var lx = 0.0
        var ly = 0.0
        var connected = false
        var devices: [(name: String, vendorId: Int)] = []
        for controller in controllers {
            connected = true
            let vendor = (controller.vendorName ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let cat = controller.productCategory.trimmingCharacters(in: .whitespacesAndNewlines)
            let detectName = "\(vendor) \(cat)".trimmingCharacters(in: .whitespacesAndNewlines)
            let dispName = vendor.isEmpty ? cat : vendor
            let ctrlStyle = ControllerNavProcessor.detectControllerStyle(name: detectName)
            devices.append((name: dispName.isEmpty ? detectName : dispName, vendorId: 0))
            guard let gp = controller.extendedGamepad else { continue }
            if gp.dpad.up.isPressed { buttons.insert("up") }
            if gp.dpad.down.isPressed { buttons.insert("down") }
            if gp.dpad.left.isPressed { buttons.insert("left") }
            if gp.dpad.right.isPressed { buttons.insert("right") }
            if ctrlStyle == "nintendo" {
                // GCController exposes physical printed Nintendo labels (A=East, B=South);
                // normalize to positional nav names ("a"=South, "b"=East) for ControllerNavProcessor.
                if gp.buttonA.isPressed { buttons.insert("b") }
                if gp.buttonB.isPressed { buttons.insert("a") }
            } else {
                if gp.buttonA.isPressed { buttons.insert("a") }
                if gp.buttonB.isPressed { buttons.insert("b") }
            }
            if gp.leftShoulder.isPressed { buttons.insert("lb") }
            if gp.rightShoulder.isPressed { buttons.insert("rb") }
            if gp.buttonMenu.isPressed { buttons.insert("start") }
            if gp.buttonOptions?.isPressed == true { buttons.insert("select") }
            let sx = Double(gp.leftThumbstick.xAxis.value)
            let sy = Double(-gp.leftThumbstick.yAxis.value)
            if abs(sx) > abs(lx) { lx = sx }
            if abs(sy) > abs(ly) { ly = sy }
        }
        let chosen = ControllerNavProcessor.choosePreferredController(devices)
        return ControllerState(connected: connected, buttons: buttons, lx: lx, ly: ly, style: connected ? chosen.style : "none", deviceName: chosen.deviceName)
    }

    var hasActiveModalSheet: Bool {
        return showingWhatsNew || showingPrep || rebindDismissHandler != nil || activeRebindTitle != nil || NSApp.modalWindow != nil
    }

    func syncControllerAfterCapture() {
        padNav.syncHeldButtons(state: currentControllerState())
    }

    func pollController() {
        let state = currentControllerState()
        _ = injectControllerState(state)
    }

    @discardableResult
    func injectControllerState(
        _ state: ControllerState,
        nowMs: Int64? = nil,
        isFocused: Bool? = nil
    ) -> [ControllerNavAction] {
        let detChanged = session.setDetectedController(connected: state.connected, style: state.style, deviceName: state.deviceName)
        if state.connected != controllerConnected {
            controllerConnected = state.connected
        }
        if state.style != controllerStyle {
            controllerStyle = state.style
        }
        if detChanged {
            bump()
        }
        let ts = nowMs ?? Int64(ProcessInfo.processInfo.systemUptime * 1000.0)
        let focused = isFocused ?? NSApp.isActive
        let actions = padNav.poll(
            state: state,
            nowMs: ts,
            isFocused: focused,
            isGameRunning: launchState != .idle,
            isCapturingBinding: isCapturingRebind,
            nintendoConfirmEast: manifest.nintendoConfirmEast
        )
        for act in actions {
            handleControllerAction(act)
        }
        return actions
    }

    func handleControllerAction(_ action: ControllerNavAction) {
        let win = NSApp.modalWindow ?? NSApp.keyWindow ?? NSApp.mainWindow
        let resp = win?.firstResponder
        switch action {
        case .moveUp:
            win?.selectPreviousKeyView(nil)
        case .moveDown:
            win?.selectNextKeyView(nil)
        case .moveLeft, .moveRight:
            let delta = action == .moveRight ? 1.0 : -1.0
            if let slider = resp as? NSSlider {
                let step = max(1.0, (slider.maxValue - slider.minValue) / 20.0)
                slider.doubleValue = min(slider.maxValue, max(slider.minValue, slider.doubleValue + delta * step))
                slider.sendAction(slider.action, to: slider.target)
                return
            }
            if let stepper = resp as? NSStepper {
                stepper.doubleValue = min(stepper.maxValue, max(stepper.minValue, stepper.doubleValue + delta * stepper.increment))
                stepper.sendAction(stepper.action, to: stepper.target)
                return
            }
            if let popup = resp as? NSPopUpButton, popup.numberOfItems > 0 {
                let nxt = min(popup.numberOfItems - 1, max(0, popup.indexOfSelectedItem + Int(delta)))
                popup.selectItem(at: nxt)
                popup.sendAction(popup.action, to: popup.target)
                return
            }
            if let seg = resp as? NSSegmentedControl, seg.segmentCount > 0 {
                let nxt = min(seg.segmentCount - 1, max(0, seg.selectedSegment + Int(delta)))
                seg.selectedSegment = nxt
                seg.sendAction(seg.action, to: seg.target)
                return
            }
            if delta > 0 { win?.selectNextKeyView(nil) } else { win?.selectPreviousKeyView(nil) }
        case .select:
            if resp is NSTextView || resp is NSTextField {
                if ControllerNavProcessor.isSteamGamepadUI(),
                   let url = URL(string: ControllerNavProcessor.steamKeyboardURI) {
                    NSWorkspace.shared.open(url)
                }
                return
            }
            if let btn = resp as? NSButton {
                btn.performClick(nil)
                return
            }
            if let ev = NSEvent.keyEvent(
                with: .keyDown,
                location: .zero,
                modifierFlags: [],
                timestamp: ProcessInfo.processInfo.systemUptime,
                windowNumber: win?.windowNumber ?? 0,
                context: nil,
                characters: " ",
                charactersIgnoringModifiers: " ",
                isARepeat: false,
                keyCode: 49
            ) {
                win?.sendEvent(ev)
            }
        case .back:
            if showingPrep {
                guard prepAllowCancel || prepFinished else { return }
                showingPrep = false
            } else if let modal = NSApp.modalWindow {
                NSApp.abortModal()
                modal.close()
            } else if showingWhatsNew {
                showingWhatsNew = false
            } else if let dismissRebind = rebindDismissHandler {
                dismissRebind()
            } else if activeRebindTitle != nil {
                activeRebindTitle = nil
            } else if activePage != "home" {
                showPage("home")
            }
        case .pagePrev, .pageNext:
            guard !hasActiveModalSheet, activePage != "home" else { return }
            let visibleTabs = manifest.tabs.filter { session.isVisible($0.visibleWhen) && !session.isTabHiddenBySimpleMode($0.id) }.map { $0.id }
            guard !visibleTabs.isEmpty else { return }
            let idx = visibleTabs.firstIndex(of: activePage) ?? 0
            let step = action == .pagePrev ? -1 : 1
            let nxt = visibleTabs[(idx + step + visibleTabs.count) % visibleTabs.count]
            showPage(nxt)
        case .launch:
            guard !hasActiveModalSheet else { return }
            if launchState == .idle {
                launchGame()
            }
        }
    }

    private var discordListener: DiscordJoinListener?

    func startDiscordListenerIfNeeded() {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              (mp["enabled"] as? Bool) == true else { return }
        let discordId = (manifest.product["discordAppId"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !discordId.isEmpty, discordListener == nil else { return }
        let scheme = (manifest.product["uriScheme"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let allowed = scheme.isEmpty ? nil : [scheme]
        let listener = DiscordJoinListener(appId: discordId, allowedSchemes: allowed) { [weak self] inv in
            DispatchQueue.main.async {
                self?.handleIncomingInvite(inv)
            }
        }
        discordListener = listener
        listener.start()
    }

    func handleIncomingInviteRaw(_ raw: String) {
        let scheme = (manifest.product["uriScheme"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let allowed = scheme.isEmpty ? nil : [scheme]
        if let inv = PsyNetClient.parseInvite(raw, allowedSchemes: allowed) {
            handleIncomingInvite(inv)
        }
    }

    func handleIncomingInvite(_ invite: PsyNetInvite) {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              (mp["enabled"] as? Bool) == true else { return }

        let proceed = { [weak self] in
            guard let self = self else { return }
            if let proc = self.gameProcess, proc.isRunning {
                let pv = (mp["protocolVersion"] as? Int) ?? 1
                let gid = (mp["psynetGameId"] as? String) ?? "demo"
                _ = try? PsyNetFiles.writeSession(
                    dataDir: self.session.dataDir,
                    session: JoinIpc.buildJoinSessionPayload(invite: invite, gameId: gid, protocolVersion: pv)
                )
            } else {
                self.launchGame(launchMode: "multiplayer_join", invite: JoinIpc.buildJoinLaunchInvite(invite))
            }
        }

        let configured = PsyNetClient.discoverServer(
            capabilities: manifest.capabilities,
            dataDir: session.dataDir,
            serverOverride: session.getPsyNetServerOverride()
        )
        if JoinIpc.inviteUsesCustomServer(invite, configured: configured) {
            let alert = NSAlert()
            alert.messageText = manifest.productName
            alert.informativeText = ManifestLoader.uiText(manifest.uiStrings, "ui.psynet.server_changed", ["server": invite.server])
            alert.addButton(withTitle: ui("ui.launch.warnings.continue"))
            alert.addButton(withTitle: ui("ui.launch.warnings.cancel"))
            if alert.runModal() == .alertFirstButtonReturn {
                proceed()
            }
        } else {
            proceed()
        }
    }

    private var psynetPollTimer: Timer?

    func startPsyNetPollingIfNeeded() {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              (mp["enabled"] as? Bool) == true else { return }
        guard psynetPollTimer == nil else { return }
        pollPsyNetOnce()
    }

    private func scheduleNextPsyNetPoll() {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              JsonValues.asBool(mp["enabled"]) == true else { return }
        let active = activePage == "home" || manifest.tabs.contains(where: { $0.id == activePage && ($0.kind == "hosting" || $0.kind == "room_browser" || $0.kind == "multiplayer") })
        let interval: TimeInterval = active ? 10.0 : 30.0
        psynetPollTimer?.invalidate()
        psynetPollTimer = Timer.scheduledTimer(withTimeInterval: interval, repeats: false) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.pollPsyNetOnce()
            }
        }
    }

    private func ensureLanScannerIfConfigured() -> LanBeaconScanner? {
        guard !isHeadlessOrDemo,
              let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              JsonValues.asBool(mp["enabled"]) == true,
              let lan = mp["lanDiscovery"] as? [String: Any],
              let port = JsonValues.asInt(lan["port"]), port >= 1, port <= 65535,
              let prefix = lan["prefix"] as? String, !prefix.isEmpty else {
            return nil
        }
        if let existing = lanScanner {
            return existing
        }
        let fmt = (lan["format"] as? String) ?? "version_last"
        let ttl = JsonValues.asNumber(lan["ttlSeconds"]) ?? 6.0
        let pv = JsonValues.asInt(mp["protocolVersion"]) ?? 1
        let scanner = LanBeaconScanner(port: port, prefix: prefix, format: fmt, ttlSeconds: ttl, protocolVersion: pv)
        _ = scanner.start()
        lanScanner = scanner
        return scanner
    }

    func pingBrowserServer() {
        guard !isHeadlessOrDemo, !browserPingInFlight,
              let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              JsonValues.asBool(mp["enabled"]) == true else { return }
        let gameId = ((mp["psynetGameId"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        guard !gameId.isEmpty else {
            browserStatus = ui("ui.psynet.offline")
            return
        }
        let rawOverride = browserServerText.trimmingCharacters(in: .whitespacesAndNewlines)
        let target: (String, Int)?
        if !rawOverride.isEmpty {
            guard let parsed = PsyNetClient.parseHostPort(rawOverride, defaultPort: PsyNetClient.defaultPort) else {
                browserStatus = ui("ui.browser.server_invalid")
                return
            }
            target = parsed
        } else if let ep = PsyNetClient.discoverServer(
            capabilities: manifest.capabilities,
            dataDir: session.dataDir,
            serverOverride: session.getPsyNetServerOverride()
        ) {
            target = (ep.host, ep.port)
        } else {
            target = nil
        }
        guard let hp = target else {
            browserStatus = ui("ui.psynet.offline")
            return
        }
        browserPingInFlight = true
        browserStatus = ui("ui.browser.loading")
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let res = PsyNetClient.pingServer(host: hp.0, port: hp.1, gameId: gameId, timeoutSeconds: 1.5)
            DispatchQueue.main.async {
                guard let self else { return }
                self.browserPingInFlight = false
                if res.ok {
                    var msg = ManifestLoader.uiText(
                        self.manifest.uiStrings,
                        "ui.psynet.server_online",
                        ["latency_ms": String(res.latencyMs), "public_rooms": String(res.publicRooms)]
                    )
                    if !res.serverName.isEmpty {
                        msg = "\(msg) - \(res.serverName)"
                    }
                    self.browserLastStatus = msg
                    self.browserStatus = msg
                } else {
                    let key = res.errorStringKey ?? PsyNetClient.errorKeyForCode(res.errorCode ?? "offline")
                    let msg = self.ui(key)
                    self.browserLastStatus = msg
                    self.browserStatus = msg
                }
            }
        }
    }

    private func updateBrowserList(allLobbies: [PsyNetLobby], statusText: String) {
        browserAllLobbies = allLobbies
        browserLastStatus = statusText
        browserLobbies = HostingIO.filterBrowserLobbies(allLobbies, mode: browserFilterMode)
        if !statusText.isEmpty {
            browserStatus = statusText
        } else if browserLobbies.isEmpty {
            let key = browserFilterMode == "local"
                ? "ui.browser.empty_local"
                : (browserFilterMode == "online" ? "ui.browser.empty_online" : "ui.browser.empty")
            browserStatus = ui(key)
        } else {
            browserStatus = ""
        }
    }

    func setBrowserFilter(_ mode: String) {
        let norm: String
        switch mode.lowercased() {
        case "online": norm = "online"
        case "local": norm = "local"
        default: norm = "all"
        }
        guard browserFilterMode != norm else { return }
        browserFilterMode = norm
        updateBrowserList(allLobbies: browserAllLobbies, statusText: browserLastStatus)
    }

    func applyBrowserServerOverride() {
        do {
            let ok = try session.setPsyNetServerOverride(browserServerText, save: true)
            if !ok {
                browserStatus = ui("ui.browser.server_invalid")
                return
            }
            browserServerText = session.getPsyNetServerOverride()
            browserLastStatus = ""
            refreshBrowser()
        } catch {
            browserStatus = error.localizedDescription
        }
    }

    func resetBrowserServerOverride() {
        do {
            _ = try session.setPsyNetServerOverride("", save: true)
            browserServerText = ""
            browserLastStatus = ""
            refreshBrowser()
        } catch {
            browserStatus = error.localizedDescription
        }
    }

    private func pollPsyNetOnce() {
        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              JsonValues.asBool(mp["enabled"]) == true else { return }
        guard !psynetPollInFlight else { return }
        let isVisible = NSApp.windows.contains { $0.isVisible && !$0.isMiniaturized }
        if launchState != .idle || !isVisible {
            scheduleNextPsyNetPoll()
            return
        }
        let lanRooms = ensureLanScannerIfConfigured()?.poll() ?? []
        guard let gameId = mp["psynetGameId"] as? String, !gameId.isEmpty else {
            playersOnlineText = nil
            if !lanRooms.isEmpty {
                updateBrowserList(allLobbies: lanRooms, statusText: "")
            }
            scheduleNextPsyNetPoll()
            return
        }
        psynetPollInFlight = true
        let pv = JsonValues.asInt(mp["protocolVersion"]) ?? 1
        let localFromAdapter = JsonValues.asBool(mp["localRoomsFromAdapter"]) == true
        let manifestCopy = manifest
        let dataDir = session.dataDir
        let gameDirPath = session.gameDir.path
        let serverOverride = session.getPsyNetServerOverride()
        let runner = adapterRunner
        DispatchQueue.global(qos: .utility).async { [weak self] in
            var localRooms = lanRooms
            if localFromAdapter, let runner {
                if let ares = try? runner.invoke(
                    hook: "list_local_rooms",
                    gameDir: gameDirPath,
                    dataDir: dataDir.path,
                    settings: [:],
                    payload: ["gameId": gameId, "protocolVersion": pv]
                ), ares.ok, let resDict = ares.result {
                    localRooms = HostingIO.mergeLobbies(localRooms, HostingIO.parseLocalRooms(resDict["rooms"], protocolVersion: pv))
                }
            }
            guard let ep = PsyNetClient.discoverServer(
                capabilities: manifestCopy.capabilities,
                dataDir: dataDir,
                serverOverride: serverOverride
            ) else {
                DispatchQueue.main.async {
                    guard let self = self else { return }
                    self.psynetPollInFlight = false
                    self.browserRelayEndpoint = nil
                    self.playersOnlineText = nil
                    self.updateBrowserList(
                        allLobbies: localRooms,
                        statusText: localRooms.isEmpty ? self.ui("ui.psynet.offline") : ""
                    )
                    self.scheduleNextPsyNetPoll()
                }
                return
            }
            let res = PsyNetClient.listLobbies(host: ep.host, port: ep.port, gameId: gameId, timeoutSeconds: 1.5, protocolVersion: pv)
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.psynetPollInFlight = false
                if res.ok {
                    self.browserRelayEndpoint = ep
                    let count = HostingIO.computePlayersOnline(res.lobbies)
                    self.playersOnlineText = HostingIO.formatPlayersOnline(manifest: manifestCopy, count: count)
                    let merged = HostingIO.mergeLobbies(res.lobbies, localRooms)
                    self.updateBrowserList(allLobbies: merged, statusText: "")
                } else {
                    self.browserRelayEndpoint = nil
                    self.playersOnlineText = nil
                    var errStatus = ""
                    if localRooms.isEmpty {
                        let key = res.errorStringKey ?? "ui.psynet.offline"
                        let raw = self.ui(key)
                        errStatus = raw.replacingOccurrences(of: "{min_version}", with: res.minVersion ?? "")
                    }
                    self.updateBrowserList(allLobbies: localRooms, statusText: errStatus)
                }
                self.scheduleNextPsyNetPoll()
            }
        }
    }

    func lobbyKey(_ l: PsyNetLobby) -> String {
        "\(l.code)|\(l.hostIp)|\(l.port)"
    }

    var selectedLobby: PsyNetLobby? {
        guard let k = selectedLobbyKey else { return nil }
        return browserLobbies.first { lobbyKey($0) == k }
    }

    var canJoinSelectedLobby: Bool {
        guard let l = selectedLobby else { return false }
        return l.isCompatible && (l.maxPlayers <= 0 || l.players < l.maxPlayers)
    }

    func refreshBrowser() {
        if CommandLine.arguments.contains("--demo") || CommandLine.arguments.contains("--snapshot") { return }
        browserStatus = ui("ui.browser.loading")
        pollPsyNetOnce()
    }

    func showHostingPage() {
        if let hostingTab = manifest.tabs.first(where: { $0.kind == "hosting" }) {
            showPage(hostingTab.id)
            return
        }
        if let mpTab = manifest.tabs.first(where: { $0.kind == "multiplayer" }) {
            showPage(mpTab.id)
            multiplayerSubView = "host"
            return
        }
        showPage("hosting")
    }

    func hostFromBrowser() {
        if let activeTab, activeTab.kind == "multiplayer", manifest.hosting != nil {
            multiplayerSubView = "host"
            return
        }
        if let hostingTab = manifest.tabs.first(where: { $0.kind == "hosting" }) {
            showPage(hostingTab.id)
            return
        }
        launchGame(launchMode: "multiplayer_host")
    }

    private func promptJoinPassword() -> String? {
        let ask = NSAlert()
        ask.messageText = ui("ui.browser.join")
        ask.informativeText = ui("ui.browser.password_prompt")
        let field = NSSecureTextField(frame: NSRect(x: 0, y: 0, width: 240, height: 24))
        ask.accessoryView = field
        ask.addButton(withTitle: ui("ui.browser.join"))
        ask.addButton(withTitle: ui("ui.launch.warnings.cancel"))
        ask.window.initialFirstResponder = field
        guard ask.runModal() == .alertFirstButtonReturn else { return nil }
        return field.stringValue
    }

    func joinSelectedLobby() {
        guard let lobby = selectedLobby, canJoinSelectedLobby else { return }
        var pw = ""
        if lobby.hasPassword {
            guard let entered = promptJoinPassword() else { return }
            pw = entered
        }
        session.setHostingRoomCode(lobby.code)
        if !pw.isEmpty { session.setHostingPassword(pw) }
        let relayEp = lobby.isLan ? nil : browserRelayEndpoint
        let invHost = relayEp?.host ?? lobby.hostIp
        let invPort = relayEp?.port ?? lobby.port
        let invite: [String: Any] = [
            "code": lobby.code,
            "host": invHost,
            "port": invPort,
            "server": "\(invHost):\(invPort)",
            "source": "room_browser"
        ]
        launchGame(launchMode: "multiplayer_join", invite: invite)
    }

    private func probeStatusMessage(_ statusCode: String, target: String) -> String {
        switch statusCode {
        case "not_found": return ui("ui.psynet.room_not_found")
        case "wrong_game": return ui("ui.psynet.wrong_game")
        case "incompatible": return ui("ui.browser.probe_incompatible")
        case "full": return ui("ui.browser.probe_full")
        case "mods_disallowed": return ui("ui.browser.probe_mods_disallowed")
        case "refused": return ui("ui.browser.probe_refused")
        case "rate_limit": return ui("ui.psynet.rate_limit")
        case "unsupported_game": return ui("ui.psynet.unsupported_game")
        default:
            return ManifestLoader.uiText(manifest.uiStrings, "ui.browser.probe_unreachable", ["target": target])
        }
    }

    func directJoinLobby() {
        let raw = directJoinText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !raw.isEmpty else { return }
        let scheme = ((manifest.product["uriScheme"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let allowed: [String]? = scheme.isEmpty ? nil : [scheme]
        let code: String
        let host: String
        let port: Int
        let server: String
        let invite: [String: Any]
        if let parsed = PsyNetClient.parseInvite(raw, defaultPort: PsyNetClient.defaultPort, allowedSchemes: allowed) {
            var inv = JoinIpc.buildJoinLaunchInvite(parsed)
            inv["source"] = "direct_join"
            invite = inv
            code = parsed.code
            host = parsed.host
            port = parsed.port
            server = "\(parsed.host):\(parsed.port)"
        } else {
            var c = ""
            var h = ""
            var p = 0
            var s = ""
            if raw.contains(":") && !raw.contains("://") && !raw.contains("@"),
               let colonIdx = raw.lastIndex(of: ":") {
                let hStr = String(raw[..<colonIdx]).trimmingCharacters(in: .whitespacesAndNewlines)
                let pStr = String(raw[raw.index(after: colonIdx)...])
                if let pNum = Int(pStr), pNum >= 1, pNum <= 65535 {
                    h = hStr
                    p = pNum
                    s = raw
                } else {
                    c = raw
                }
            } else {
                c = raw
                if let ep = PsyNetClient.discoverServer(
                    capabilities: manifest.capabilities,
                    dataDir: session.dataDir,
                    serverOverride: session.getPsyNetServerOverride()
                ) {
                    h = ep.host
                    p = ep.port
                    s = "\(ep.host):\(ep.port)"
                }
            }
            code = c
            host = h
            port = p
            server = s
            invite = [
                "code": code,
                "host": host,
                "port": port,
                "server": server,
                "source": "direct_join"
            ]
        }

        let doLaunch: (String) -> Void = { [weak self] pw in
            guard let self else { return }
            if !code.isEmpty { self.session.setHostingRoomCode(code) }
            if !pw.isEmpty { self.session.setHostingPassword(pw) }
            self.launchGame(launchMode: "multiplayer_join", invite: invite)
        }

        guard let mp = manifest.capabilities["multiplayer"] as? [String: Any],
              JsonValues.asBool(mp["preJoinProbe"]) == true,
              !isHeadlessOrDemo else {
            doLaunch("")
            return
        }
        guard !directJoinProbeInFlight else { return }
        directJoinProbeInFlight = true
        browserLastStatus = ui("ui.browser.probing")
        browserStatus = browserLastStatus

        let gameId = ((mp["psynetGameId"] as? String) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let pv = JsonValues.asInt(mp["protocolVersion"]) ?? 1
        let hostProbe = mp["hostProbe"] as? [String: Any]
        let rawHooks = (manifest.adapter?["hooks"] as? [String]) ?? []
        let hasProbeHook = rawHooks.contains("probe_host") && adapterRunner != nil
        let runner = adapterRunner
        let gameDirPath = effectiveGameDir.path
        let dataDirPath = session.dataDir.path
        let settingsSnap = session.allSettingsSnapshot(includeSecrets: false)
        let ctrlCtx = session.buildControllerContext()
        let targetLabel = !server.isEmpty ? server : (!code.isEmpty ? code : raw)

        DispatchQueue.global(qos: .utility).async { [weak self] in
            var errMsg = ""
            var needPw = false
            if hasProbeHook, let runner {
                if let ares = try? runner.invoke(
                    hook: "probe_host",
                    gameDir: gameDirPath,
                    dataDir: dataDirPath,
                    settings: settingsSnap,
                    payload: [
                        "host": host,
                        "port": port,
                        "code": code,
                        "server": server,
                        "gameId": gameId,
                        "protocolVersion": pv,
                        "controller": ctrlCtx
                    ]
                ), ares.ok, let dict = ares.result {
                    let sc = (dict["statusCode"] as? String) ?? "unreachable"
                    if sc == "ok" {
                        needPw = JsonValues.asBool(dict["hasPassword"]) == true
                    } else {
                        errMsg = self?.probeStatusMessage(sc, target: targetLabel) ?? sc
                    }
                } else {
                    errMsg = ManifestLoader.uiText(self?.manifest.uiStrings ?? [:], "ui.browser.probe_unreachable", ["target": targetLabel])
                }
            } else if !code.isEmpty && !host.isEmpty && port > 0 && !gameId.isEmpty {
                let lres = PsyNetClient.lookupRoom(host: host, port: port, gameId: gameId, roomCode: code, timeoutSeconds: 1.5, protocolVersion: pv)
                if !lres.ok {
                    if let ec = lres.errorCode, ["wrong_game", "not_found", "unsupported_game", "rate_limit"].contains(ec) {
                        let key = lres.errorStringKey ?? PsyNetClient.errorKeyForCode(ec)
                        errMsg = self?.ui(key) ?? ec
                    } else {
                        errMsg = ManifestLoader.uiText(self?.manifest.uiStrings ?? [:], "ui.browser.probe_unreachable", ["target": targetLabel])
                    }
                } else if let lobby = lres.lobby {
                    if !lobby.isCompatible {
                        errMsg = self?.ui("ui.browser.probe_incompatible") ?? "incompatible"
                    } else if lobby.maxPlayers > 0 && lobby.players >= lobby.maxPlayers {
                        errMsg = self?.ui("ui.browser.probe_full") ?? "full"
                    } else {
                        needPw = lobby.hasPassword
                    }
                }
            } else if let hp = hostProbe, !host.isEmpty && port > 0 {
                let reqHex = (hp["requestHex"] as? String) ?? ""
                let prefHex = (hp["responsePrefixHex"] as? String) ?? ""
                let timeoutMs = JsonValues.asInt(hp["timeoutMs"]) ?? 1500
                let pres = PsyNetClient.probeUdpHost(host: host, port: port, requestHex: reqHex, responsePrefixHex: prefHex, timeoutMs: timeoutMs)
                if pres.statusCode != "ok" {
                    errMsg = self?.probeStatusMessage(pres.statusCode, target: "\(host):\(port)") ?? pres.statusCode
                }
            }

            DispatchQueue.main.async {
                guard let self else { return }
                self.directJoinProbeInFlight = false
                if !errMsg.isEmpty {
                    self.browserLastStatus = errMsg
                    self.browserStatus = errMsg
                    return
                }
                self.browserLastStatus = ""
                self.browserStatus = ""
                if needPw {
                    guard let pw = self.promptJoinPassword() else { return }
                    doLaunch(pw)
                } else {
                    doLaunch("")
                }
            }
        }
    }

    func exportHostingSetup() {
        let ctx = session.buildHostingContext() ?? [:]
        let hasSecrets = !session.getHostingRoomCode().isEmpty || !session.getHostingPassword().isEmpty
        var includeSecrets = false
        if hasSecrets {
            let ask = NSAlert()
            ask.messageText = ui("ui.hosting.export_setup")
            ask.informativeText = ui("ui.hosting.include_secrets_prompt")
            ask.addButton(withTitle: ui("ui.launch.warnings.continue"))
            ask.addButton(withTitle: ui("ui.launch.warnings.cancel"))
            includeSecrets = (ask.runModal() == .alertFirstButtonReturn)
        }
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "hosting-setup.json"
        if panel.runModal() == .OK, let url = panel.url {
            if let data = try? HostingIO.exportSetupData(
                manifest: manifest,
                hostingState: ctx,
                includeSecrets: includeSecrets,
                roomCode: session.getHostingRoomCode(),
                password: session.getHostingPassword()
            ) {
                try? data.write(to: url)
            }
        }
    }

    func importHostingSetup() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            let attrs = try FileManager.default.attributesOfItem(atPath: url.path)
            if let fsize = attrs[.size] as? NSNumber, fsize.intValue > HostingIO.maxBytes {
                statusMessage = ui("ui.hosting.import_failed").replacingOccurrences(of: "{reason}", with: "file_too_large")
                return
            }
            let raw = try Data(contentsOf: url)
            let imp = HostingIO.importSetup(manifest: manifest, rawData: raw)
            guard imp.ok else {
                statusMessage = ui("ui.hosting.import_failed").replacingOccurrences(of: "{reason}", with: imp.error ?? "invalid")
                return
            }
            if let m = imp.mode { try? session.setHostingMode(m, save: false) }
            if let w = imp.world { try? session.setHostingWorld(w, save: false) }
            if let rn = imp.roomName { try? session.setHostingRoomName(rn, save: false) }
            if let vis = imp.visibility { try? session.setHostingVisibility(vis, save: false) }
            if let p = imp.port { try? session.setHostingPort(p, save: false) }
            if let sl = imp.saveSlot { try? session.setHostingSaveSlot(sl, save: false) }
            if let rc = imp.roomCode { session.setHostingRoomCode(rc) }
            if let pw = imp.password { session.setHostingPassword(pw) }
            for (rk, rv) in imp.rules {
                try? session.setHostingRule(rk, value: rv, save: false)
            }
            try? session.jsonStore.save()
            bump()
            if !imp.skippedFields.isEmpty {
                statusMessage = ManifestLoader.uiText(manifest.uiStrings, "ui.hosting.import_skipped", ["fields": imp.skippedFields.joined(separator: ", ")])
            }
        } catch {
            statusMessage = ui("ui.hosting.import_failed").replacingOccurrences(of: "{reason}", with: error.localizedDescription)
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
