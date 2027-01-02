import AppKit
import Foundation
import PsylaunchCore

private var activeLauncherLogger: LauncherLogger? = nil
private var activeLauncherSession: RuntimeSession? = nil

struct CliOptions {
    var manifestPath: String?
    var isDemo = false
    var dataDir: String?
    var gameDir: String?
    var stdCatalog: String?
    var environment = "native"
    var theme: String? = nil
    var locale: String? = nil
    var play = false
    var dryRun = false
    var launchPlanOut: String?
    var dumpUITree: String?
    var snapshotDir: String?
}

func parseArgs(_ argv: [String]) -> CliOptions {
    var opts = CliOptions()
    var i = 1
    func nextValue() -> String? {
        guard i + 1 < argv.count else { return nil }
        i += 1
        return argv[i]
    }
    while i < argv.count {
        let arg = argv[i]
        switch arg {
        case "--manifest": opts.manifestPath = nextValue()
        case "--demo":
            opts.manifestPath = nextValue()
            opts.isDemo = true
        case "--data-dir": opts.dataDir = nextValue()
        case "--game-dir": opts.gameDir = nextValue()
        case "--std-catalog": opts.stdCatalog = nextValue()
        case "--environment": opts.environment = nextValue() ?? "native"
        case "--theme": opts.theme = nextValue() ?? "system"
        case "--locale": opts.locale = nextValue()
        case "--light": opts.theme = "light"
        case "--dark": opts.theme = "dark"
        case "--play": opts.play = true
        case "--dry-run": opts.dryRun = true
        case "--launch-plan-out": opts.launchPlanOut = nextValue()
        case "--dump-ui-tree": opts.dumpUITree = nextValue()
        case "--snapshot": opts.snapshotDir = nextValue()
        case "--join": _ = nextValue()
        default: break
        }
        i += 1
    }
    return opts
}

func findRepoRoot() -> URL {
    var cur = URL(fileURLWithPath: FileManager.default.currentDirectoryPath, isDirectory: true)
    for _ in 0..<8 {
        if FileManager.default.fileExists(atPath: cur.appendingPathComponent("demo-game/launcher.json").path) {
            return cur
        }
        let parent = cur.deletingLastPathComponent()
        if parent.path == cur.path { break }
        cur = parent
    }
    let exeURL = URL(fileURLWithPath: CommandLine.arguments[0]).standardizedFileURL.deletingLastPathComponent()
    cur = exeURL
    for _ in 0..<8 {
        if FileManager.default.fileExists(atPath: cur.appendingPathComponent("demo-game/launcher.json").path) {
            return cur
        }
        let parent = cur.deletingLastPathComponent()
        if parent.path == cur.path { break }
        cur = parent
    }
    return URL(fileURLWithPath: FileManager.default.currentDirectoryPath, isDirectory: true)
}

func writeJSON(_ obj: [String: Any], to path: String) throws {
    let url = URL(fileURLWithPath: path)
    try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
    let data = try JSONSerialization.data(withJSONObject: obj, options: [.prettyPrinted, .sortedKeys])
    let text = String(decoding: data, as: UTF8.self) + "\n"
    try text.write(to: url, atomically: true, encoding: .utf8)
}

func runHeadlessPlay(
    session: RuntimeSession,
    runner: GameAdapterRunner?,
    dryRun: Bool,
    planOut: String?,
    onLaunched: (() -> Void)? = nil
) throws -> Int32 {
    let plan = try session.assembleLaunchPlan(adapterRunner: runner)
    let payload: [String: Any] = [
        "executable": plan.executable,
        "args": plan.args,
        "cwd": plan.cwd,
        "env": plan.env,
        "preflightWarnings": plan.preflightWarnings,
    ]
    if let planOut {
        try writeJSON(payload, to: planOut)
    }
    if dryRun {
        if planOut == nil {
            let data = try JSONSerialization.data(withJSONObject: payload, options: [.prettyPrinted, .sortedKeys])
            print(String(decoding: data, as: UTF8.self))
        }
        return 0
    }
    for warning in plan.preflightWarnings {
        FileHandle.standardError.write(Data("Warning: \(warning)\n".utf8))
    }
    let exeURL = RuntimeSession.resolveLaunchExecutable(plan.executable, cwd: plan.cwd)
    guard FileManager.default.isExecutableFile(atPath: exeURL.path) else {
        let msg = ManifestLoader.uiText(session.manifest.uiStrings, "ui.launch.exe_not_found", ["executable": plan.executable])
        FileHandle.standardError.write(Data((msg + "\n").utf8))
        return 1
    }
    let proc = Process()
    proc.executableURL = exeURL
    proc.arguments = plan.args
    proc.currentDirectoryURL = URL(fileURLWithPath: plan.cwd)
    var env = ProcessInfo.processInfo.environment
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
    try proc.run()
    onLaunched?()
    proc.waitUntilExit()
    return proc.terminationStatus
}

var opts = parseArgs(CommandLine.arguments)
let repoRoot = findRepoRoot()
let manifestDir: URL
if let mp = opts.manifestPath {
    manifestDir = URL(fileURLWithPath: mp, isDirectory: true)
} else {
    let exeDir = URL(fileURLWithPath: CommandLine.arguments.first ?? "").deletingLastPathComponent()
    var candidates: [URL] = []
    if let resURL = Bundle.main.resourceURL { candidates.append(resURL) }
    candidates.append(Bundle.main.bundleURL.appendingPathComponent("Contents/Resources", isDirectory: true))
    candidates.append(exeDir)
    candidates.append(exeDir.appendingPathComponent("resources", isDirectory: true))
    if let found = candidates.first(where: { FileManager.default.fileExists(atPath: $0.appendingPathComponent("launcher.json").path) }) {
        manifestDir = found
    } else {
        fputs("Error: packaged launcher.json not found. Pass --manifest <dir> or --demo <dir>.\n", stderr)
        exit(1)
    }
}
let stdURL: URL
if let sc = opts.stdCatalog {
    stdURL = URL(fileURLWithPath: sc)
} else {
    let stdCandidates = [
        manifestDir.appendingPathComponent("std_controls.json"),
        manifestDir.appendingPathComponent("core/std_controls.json"),
        repoRoot.appendingPathComponent("core/std_controls.json")
    ]
    stdURL = stdCandidates.first(where: { FileManager.default.fileExists(atPath: $0.path) })
        ?? repoRoot.appendingPathComponent("core/std_controls.json")
}

final class AppleUrlHandler: NSObject {
    private let handler: (String) -> Void
    init(handler: @escaping (String) -> Void) { self.handler = handler }
    @objc func handleGetURL(_ event: NSAppleEventDescriptor, withReplyEvent reply: NSAppleEventDescriptor) {
        if let urlStr = event.paramDescriptor(forKeyword: AEKeyword(keyDirectObject))?.stringValue {
            handler(urlStr)
        }
    }
}

func runCLI() -> Int32 {
    do {
        var reqLocale = opts.locale
        if reqLocale == nil {
            if let dd = opts.dataDir {
                reqLocale = LauncherState(dataDir: URL(fileURLWithPath: dd)).language
            } else if !opts.isDemo,
                      let rawData = try? Data(contentsOf: manifestDir.appendingPathComponent("launcher.json")),
                      let rawObj = try? JSONSerialization.jsonObject(with: rawData) as? [String: Any],
                      let prod = rawObj["product"] as? [String: Any],
                      let pid = prod["id"] as? String, !pid.isEmpty,
                      let appSup = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first {
                let defaultDd = appSup.appendingPathComponent("Psylaunch/\(pid)", isDirectory: true)
                if FileManager.default.fileExists(atPath: defaultDd.path) {
                    reqLocale = LauncherState(dataDir: defaultDd).language
                }
            }
        }
        let manifest = try ManifestLoader.load(
            manifestDir: manifestDir,
            platform: "macos",
            environment: opts.environment,
            stdCatalogURL: stdURL,
            locale: reqLocale
        )
        var runner: GameAdapterRunner? = nil
        if let adapter = manifest.adapter,
           let cmd = adapter["command"] as? [String],
           !cmd.isEmpty {
            let timeoutMs = JsonValues.asInt(adapter["timeoutMs"]) ?? 15000
            runner = try GameAdapterRunner(
                command: cmd,
                manifestDir: manifest.manifestDir,
                platform: manifest.platform,
                environment: manifest.environment,
                timeoutMs: timeoutMs
            )
        }

        var tempToRemove: URL? = nil
        defer {
            if let tmp = tempToRemove { try? FileManager.default.removeItem(at: tmp) }
        }

        let dataDir: URL
        if let dd = opts.dataDir {
            dataDir = URL(fileURLWithPath: dd, isDirectory: true)
        } else if opts.isDemo {
            let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("psylaunch-demo-\(UUID().uuidString)", isDirectory: true)
            tempToRemove = tmp
            dataDir = tmp
        } else {
            let pid = (manifest.product["id"] as? String) ?? "psylaunch"
            let appSup = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
            dataDir = appSup.appendingPathComponent("Psylaunch/\(pid)", isDirectory: true)
        }
        try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)

        let nonInteractive = opts.play || opts.dumpUITree != nil || opts.snapshotDir != nil
        let gameDir: URL
        if let gd = opts.gameDir {
            gameDir = URL(fileURLWithPath: gd, isDirectory: true)
        } else if opts.isDemo {
            gameDir = dataDir.appendingPathComponent("synthetic_game", isDirectory: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            if let inst = manifest.capabilities["installer"] as? [String: Any],
               let markers = inst["fileMarkers"] as? [String] {
                for m in markers {
                    let mp = gameDir.appendingPathComponent(m)
                    try FileManager.default.createDirectory(at: mp.deletingLastPathComponent(), withIntermediateDirectories: true)
                    if !FileManager.default.fileExists(atPath: mp.path) {
                        try Data().write(to: mp)
                    }
                }
            }
        } else {
            let state = LauncherState(dataDir: dataDir)
            if !state.gameDir.isEmpty {
                gameDir = URL(fileURLWithPath: state.gameDir, isDirectory: true)
            } else if nonInteractive {
                let verified = GameInstaller.discoverGameInstalls(manifest: manifest, adapterRunner: runner, dataDir: dataDir)
                if verified.count == 1 {
                    gameDir = verified[0].url
                    state.setGameDir(gameDir.path)
                } else {
                    gameDir = dataDir.appendingPathComponent("game", isDirectory: true)
                }
            } else {
                gameDir = dataDir.appendingPathComponent("game", isDirectory: true)
            }
        }

        let effectiveTheme = opts.theme ?? LauncherState(dataDir: dataDir).appearance
        let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir, adapterRunner: runner)
        let logger = LauncherLogger(dataDir: dataDir, gameDir: gameDir, extraSecrets: session.collectSecretValues())
        activeLauncherLogger = logger
        activeLauncherSession = session
        logger.info("launcher.startup platform=macos version=\(manifest.productVersion) demo=\(opts.isDemo)")
        NSSetUncaughtExceptionHandler { exception in
            activeLauncherLogger?.setContext(
                gameDir: activeLauncherSession?.gameDir,
                extraSecrets: activeLauncherSession?.collectSecretValues() ?? []
            )
            let msg = "\(exception.name.rawValue): \(exception.reason ?? "")\n\(exception.callStackSymbols.joined(separator: "\n"))"
            activeLauncherLogger?.logCrash(context: "NSException", detail: msg)
        }
        let txManager = UpdateTransactionManager(dataDir: dataDir)
        if !opts.isDemo {
            txManager.confirmWatchdogStarted()
            let failedNote = txManager.takeFailedUpdateNote()
            let txStatus = txManager.onStartupCheck()
            if txStatus == "rolled_back" || failedNote != nil {
                FileHandle.standardError.write(Data((ManifestLoader.uiText(manifest.uiStrings, "ui.update.rolled_back") + "\n").utf8))
            } else if txStatus == "rollback_failed" {
                let repo = (manifest.product["repository"] as? String) ?? "coreydwillis/Psylaunch"
                let msg = ManifestLoader.uiText(manifest.uiStrings, "ui.update.rollback_failed", ["repo": repo, "state_path": txManager.stateURL.path])
                FileHandle.standardError.write(Data((msg + "\n").utf8))
                if !opts.play && opts.dumpUITree == nil && opts.snapshotDir == nil {
                    MainActor.assumeIsolated {
                        let alert = NSAlert()
                        alert.alertStyle = .critical
                        alert.messageText = manifest.productName
                        alert.informativeText = msg
                        alert.runModal()
                    }
                }
                return 1
            }
        }

        if opts.play {
            return try runHeadlessPlay(
                session: session,
                runner: runner,
                dryRun: opts.dryRun,
                planOut: opts.launchPlanOut,
                onLaunched: opts.isDemo ? nil : { txManager.markStartupHealthy() }
            )
        }

        return try MainActor.assumeIsolated { () -> Int32 in
            let app = NSApplication.shared
            let headless = (opts.dumpUITree != nil || opts.snapshotDir != nil)
            app.setActivationPolicy(headless ? .accessory : .regular)
            SnapshotRenderer.applyAppearance(theme: effectiveTheme)

            let vm = LauncherViewModel(manifest: manifest, session: session, adapterRunner: runner, theme: effectiveTheme)

            if let dumpPath = opts.dumpUITree {
                let window = SnapshotRenderer.makeWindow(vm: vm)
                window.makeKeyAndOrderFront(nil)
                let tree = SnapshotRenderer.buildVerifiedUITree(vm: vm, window: window)
                window.close()
                try writeJSON(tree, to: dumpPath)
                return 0
            }

            if let snapDir = opts.snapshotDir {
                return try SnapshotRenderer.capture(vm: vm, into: URL(fileURLWithPath: snapDir, isDirectory: true), theme: effectiveTheme)
            }

            if !opts.isDemo {
                session.enableSystemDynamicChoices()
            }
            let window = SnapshotRenderer.makeWindow(vm: vm)
            window.makeKeyAndOrderFront(nil)
            app.activate(ignoringOtherApps: true)
            let urlHandler = AppleUrlHandler { raw in
                DispatchQueue.main.async {
                    vm.handleIncomingInviteRaw(raw)
                }
            }
            NSAppleEventManager.shared().setEventHandler(
                urlHandler,
                andSelector: #selector(AppleUrlHandler.handleGetURL(_:withReplyEvent:)),
                forEventClass: AEEventClass(kInternetEventClass),
                andEventID: AEEventID(kAEGetURL)
            )
            if !opts.isDemo {
                DispatchQueue.main.asyncAfter(deadline: .now() + .seconds(1)) {
                    txManager.markStartupHealthy()
                }
                vm.startBackgroundDiscoveryIfNeeded()
                vm.checkUpdatesOnStartupIfNeeded()
                vm.startDiscordListenerIfNeeded()
                vm.startPsyNetPollingIfNeeded()
                let scheme = (manifest.product["uriScheme"] as? String ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let allowed = scheme.isEmpty ? nil : [scheme]
                if let inv = JoinIpc.extractInviteArg(Array(CommandLine.arguments.dropFirst()), allowedSchemes: allowed) {
                    DispatchQueue.main.async {
                        vm.handleIncomingInvite(inv)
                    }
                }
            }
            withExtendedLifetime(urlHandler) {
                app.run()
            }
            return 0
        }
    } catch {
        FileHandle.standardError.write(Data("PsylaunchMac error: \(error.localizedDescription)\n".utf8))
        return 1
    }
}

exit(runCLI())
