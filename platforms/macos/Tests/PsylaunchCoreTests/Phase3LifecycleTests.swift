import CryptoKit
import Foundation
import XCTest
@testable import PsylaunchCore

final class Phase3LifecycleTests: XCTestCase {
    private var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private var showcaseDir: URL { repoRoot.appendingPathComponent("examples/starlight-odyssey") }
    private var stdURL: URL { repoRoot.appendingPathComponent("core/std_controls.json") }

    private func loadGolden(_ name: String) throws -> [String: Any] {
        let data = try Data(contentsOf: repoRoot.appendingPathComponent("tests/golden/\(name)"))
        return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    private func withTempDir(_ body: (URL) throws -> Void) throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("psylaunch-p3-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        try body(dir)
    }

    func testMultiStoreDiscoveryAndGogChecks() throws {
        let manifest = try ManifestLoader.load(manifestDir: showcaseDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        try withTempDir { td in
            let home = td.appendingPathComponent("home")
            let steam = home.appendingPathComponent("Library/Application Support/Steam")
            let altSteam = td.appendingPathComponent("AltSteam")
            let game = altSteam.appendingPathComponent("steamapps/common/StarlightCustom")
            try FileManager.default.createDirectory(at: game, withIntermediateDirectories: true)
            try Data("ok".utf8).write(to: game.appendingPathComponent("starlight_core.pak"))

            try FileManager.default.createDirectory(at: steam.appendingPathComponent("steamapps"), withIntermediateDirectories: true)
            try "\"libraryfolders\" { \"1\" { \"path\" \"\(altSteam.path)\" } }\n".write(
                to: steam.appendingPathComponent("steamapps/libraryfolders.vdf"),
                atomically: true,
                encoding: .utf8
            )
            try "\"AppState\" { \"installdir\" \"StarlightCustom\" }\n".write(
                to: altSteam.appendingPathComponent("steamapps/appmanifest_999042.acf"),
                atomically: true,
                encoding: .utf8
            )

            let crossover = home.appendingPathComponent("Library/Application Support/CrossOver/Bottles/Gaming/drive_c/GOG Games/Starlight Odyssey")
            try FileManager.default.createDirectory(at: crossover, withIntermediateDirectories: true)
            try Data("ok".utf8).write(to: crossover.appendingPathComponent("starlight_core.pak"))

            let found = GameInstaller.discoverGameInstalls(manifest: manifest, roots: SearchRoots(homeDir: home, platform: "macos", steamRoots: [steam]))
            let sources = Set(found.map { $0.source })
            XCTAssertTrue(sources.contains("steam"))
            XCTAssertTrue(sources.contains("crossover"))

            let dl = td.appendingPathComponent("dl")
            try FileManager.default.createDirectory(at: dl, withIntermediateDirectories: true)
            try Data("exe".utf8).write(to: dl.appendingPathComponent("setup_starlight_odyssey_1.0.exe"))
            try Data("p1".utf8).write(to: dl.appendingPathComponent("setup_starlight_odyssey_1.0-1.bin"))
            let info = GameInstaller.inspectGogInstaller(at: dl, manifest: manifest)
            XCTAssertTrue(info.found)
            XCTAssertFalse(info.complete)
            XCTAssertEqual(info.missingParts, ["setup_starlight_odyssey_1.0-2.bin"])
            XCTAssertThrowsError(try GameInstaller.validateArchiveEntryPath(destRoot: td, entryPath: "../evil"))

            // Single-file installer with gogBinParts omitted/0 must not trap on 1...0
            let singleManifestDir = td.appendingPathComponent("single_manifest")
            try FileManager.default.createDirectory(at: singleManifestDir, withIntermediateDirectories: true)
            var launcherDict = try XCTUnwrap(
                JSONSerialization.jsonObject(with: Data(contentsOf: showcaseDir.appendingPathComponent("launcher.json"))) as? [String: Any]
            )
            var caps = launcherDict["capabilities"] as! [String: Any]
            var inst = caps["installer"] as! [String: Any]
            inst["gogBinParts"] = 0
            caps["installer"] = inst
            launcherDict["capabilities"] = caps
            try JSONSerialization.data(withJSONObject: launcherDict).write(to: singleManifestDir.appendingPathComponent("launcher.json"))
            for name in ["strings.json", "hosting-options.json", "psylaunch.lock.json"] {
                try FileManager.default.copyItem(at: showcaseDir.appendingPathComponent(name), to: singleManifestDir.appendingPathComponent(name))
            }
            let singleManifest = try ManifestLoader.load(manifestDir: singleManifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let singleDl = td.appendingPathComponent("single_dl")
            try FileManager.default.createDirectory(at: singleDl, withIntermediateDirectories: true)
            let singleExe = singleDl.appendingPathComponent("setup_starlight_odyssey_single.exe")
            try Data("exe".utf8).write(to: singleExe)
            let singleInfo = GameInstaller.inspectGogInstaller(at: singleDl, manifest: singleManifest)
            XCTAssertTrue(singleInfo.found)
            XCTAssertTrue(singleInfo.complete)
            XCTAssertEqual(singleInfo.expectedParts, [])

            // unar path must validate entries via lsar -j and reject escaping link targets before running unar
            var unarCalled = false
            XCTAssertThrowsError(
                try GameInstaller.extractGogInstaller(
                    at: singleExe,
                    manifest: singleManifest,
                    destDir: td.appendingPathComponent("Games/starlight_unar"),
                    whichFn: { name in (name == "unar" || name == "lsar") ? "/usr/bin/\(name)" : nil },
                    runCmd: { args in
                        if args[0].hasSuffix("lsar") {
                            return (0, "{\"lsarContents\":[{\"XADFileName\":\"app/link\",\"XADIsLink\":true,\"XADLinkTarget\":\"../../etc/passwd\"}]}", "")
                        }
                        unarCalled = true
                        return (0, "", "")
                    }
                )
            )
            XCTAssertFalse(unarCalled)

            let unknownGame = td.appendingPathComponent("unknown_game")
            try FileManager.default.createDirectory(at: unknownGame, withIntermediateDirectories: true)
            try Data("unknown-bytes".utf8).write(to: unknownGame.appendingPathComponent("starlight_core.pak"))
            let edRes = GameInstaller.verifyGameEdition(gameDir: unknownGame, manifest: manifest, invokeAdapter: false)
            XCTAssertEqual(edRes.status, "unknown")

            let hugeDl = td.appendingPathComponent("huge_dl")
            try FileManager.default.createDirectory(at: hugeDl, withIntermediateDirectories: true)
            try Data("exe".utf8).write(to: hugeDl.appendingPathComponent("setup_starlight_odyssey_1.0.exe"))
            try Data("bad".utf8).write(to: hugeDl.appendingPathComponent("setup_starlight_odyssey_1.0-2147483647.bin"))
            let hugeInfo = GameInstaller.inspectGogInstaller(at: hugeDl, manifest: manifest)
            XCTAssertTrue(hugeInfo.found)
            XCTAssertFalse(hugeInfo.complete)
            XCTAssertEqual(hugeInfo.expectedParts, [])
        }
    }

    func testProblemReportGoldenRedaction() throws {
        let fixture = try loadGolden("problem_report.json")
        for c in (fixture["redactionCases"] as? [[String: Any]]) ?? [] {
            let out = ProblemReportGenerator.redact(
                c["input"] as! String,
                home: c["home"] as! String,
                gameDir: c["gameDir"] as! String,
                dataDir: c["dataDir"] as! String,
                extraSecrets: c["extraSecrets"] as! [String],
                customPatterns: c["customPatterns"] as! [String]
            )
            for req in c["mustContain"] as! [String] { XCTAssertTrue(out.contains(req), "Missing \(req) in \(out)") }
            for bad in c["mustNotContain"] as! [String] { XCTAssertFalse(out.contains(bad), "Leaked \(bad) in \(out)") }
        }
        let manifest = try ManifestLoader.load(
            manifestDir: repoRoot.appendingPathComponent("examples/starlight-odyssey"),
            platform: "macos",
            stdCatalogURL: repoRoot.appendingPathComponent("core/std_controls.json")
        )
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            let report = ProblemReportGenerator.generate(
                manifest: manifest,
                dataDir: dataDir,
                gameDir: td.appendingPathComponent("game"),
                editionStatus: "supported",
                settings: [
                    "subtitles": true,
                    "access_token": "never_show_me",
                    "room_code": "MYSECRETROOM",
                    "roomcode": "MYROOM2",
                    "invite": "INV999",
                ],
                extraSecrets: ["never_show_me"]
            )
            XCTAssertFalse(report.contains("never_show_me"))
            XCTAssertFalse(report.contains("MYSECRETROOM"))
            XCTAssertFalse(report.contains("MYROOM2"))
            XCTAssertFalse(report.contains("INV999"))
        }
    }

    func testUpdaterGoldenContractsRedirectBlockSha256AndRollback() throws {
        let fixture = try loadGolden("updater.json")
        for c in (fixture["semverComparisons"] as? [[String: Any]]) ?? [] {
            XCTAssertEqual(SelfUpdater.compareSemver(c["a"] as! String, c["b"] as! String), JsonValues.asInt(c["expected"]))
        }
        for c in (fixture["singleOsTestTags"] as? [[String: Any]]) ?? [] {
            XCTAssertEqual(SelfUpdater.isSingleOsTestTag(c["tag"] as! String), JsonValues.asBool(c["isSingleOs"]))
        }
        for c in (fixture["trustedUrls"] as? [[String: Any]]) ?? [] {
            XCTAssertEqual(SelfUpdater.isTrustedGitHubURL(c["url"] as! String), JsonValues.asBool(c["trusted"]))
        }
        let sums = SelfUpdater.parseSha256Sums(fixture["sha256Sums"] as! String)
        XCTAssertEqual(sums["starlight_odyssey_macos.dmg"], String(repeating: "b", count: 64))

        let sel = fixture["releaseSelection"] as! [String: Any]
        let releases = sel["releases"] as! [[String: Any]]
        let stable = try XCTUnwrap(SelfUpdater.selectLatestRelease(releases, currentTag: sel["currentTag"] as! String, assetPrefix: sel["assetPrefix"] as! String, includePrereleases: false))
        XCTAssertEqual(stable.tag, sel["expectedStableTag"] as? String)
        let pre = try XCTUnwrap(SelfUpdater.selectLatestRelease(releases, currentTag: sel["currentTag"] as! String, assetPrefix: sel["assetPrefix"] as! String, includePrereleases: true))
        XCTAssertEqual(pre.tag, sel["expectedPrereleaseTag"] as? String)

        XCTAssertThrowsError(try SelfUpdater.checkForUpdates(repository: "coreydwillis/Psylaunch", currentTag: "v1.2.0") { _, _ in
            (Data("[]".utf8), "https://evil.example.com/releases")
        })

        let asset = try XCTUnwrap(SelfUpdater.selectPlatformAsset(update: stable, platform: "macos", assetPrefix: sel["assetPrefix"] as! String))
        try withTempDir { td in
            let dest = td.appendingPathComponent("app.dmg")
            XCTAssertThrowsError(try SelfUpdater.verifyAndDownloadAsset(update: stable, asset: asset, destURL: dest, expectedSha256: String(repeating: "f", count: 64)) { url, _ in
                (Data("bad".utf8), url)
            })
            XCTAssertFalse(FileManager.default.fileExists(atPath: dest.path))
        }

        XCTAssertFalse(SelfUpdater.detectInstallMode(installURL: URL(fileURLWithPath: "/Volumes/Starlight/Starlight.app")).canSelfInstall)

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let instDir = td.appendingPathComponent("App.app")
            let bakDir = td.appendingPathComponent("App.app.bak")
            try FileManager.default.createDirectory(at: instDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: bakDir, withIntermediateDirectories: true)
            try "bad".write(to: instDir.appendingPathComponent("v.txt"), atomically: true, encoding: .utf8)
            try "good".write(to: bakDir.appendingPathComponent("v.txt"), atomically: true, encoding: .utf8)
            let mgr = UpdateTransactionManager(dataDir: dataDir)
            try mgr.recordPendingBootVerify(version: "v2.0.0", installPath: instDir, backupPath: bakDir, maxBootAttempts: 2)
            XCTAssertEqual(mgr.onStartupCheck(), "verifying")
            XCTAssertEqual(mgr.onStartupCheck(), "rolled_back")
            XCTAssertEqual(try String(contentsOf: instDir.appendingPathComponent("v.txt"), encoding: .utf8), "good")
        }

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let targetApp = td.appendingPathComponent("Starlight.app")
            let stagedApp = td.appendingPathComponent("staged/Starlight.app")
            try FileManager.default.createDirectory(at: targetApp.appendingPathComponent("Contents"), withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: stagedApp.appendingPathComponent("Contents"), withIntermediateDirectories: true)
            try "v1".write(to: targetApp.appendingPathComponent("Contents/Info.plist"), atomically: true, encoding: .utf8)
            try "v2".write(to: stagedApp.appendingPathComponent("Contents/Info.plist"), atomically: true, encoding: .utf8)
            let mgr = UpdateTransactionManager(dataDir: dataDir)
            try mgr.applyAppBundleSwap(stagedAppURL: stagedApp, targetAppURL: targetApp, newVersion: "v2.0.0")
            XCTAssertEqual(try String(contentsOf: targetApp.appendingPathComponent("Contents/Info.plist"), encoding: .utf8), "v2")
            let bakApp = td.appendingPathComponent(".Starlight.app.bak")
            XCTAssertTrue(FileManager.default.fileExists(atPath: bakApp.path))
            XCTAssertEqual(mgr.onStartupCheck(), "verifying")
            mgr.markStartupHealthy()
            XCTAssertFalse(FileManager.default.fileExists(atPath: bakApp.path))
            XCTAssertEqual(mgr.onStartupCheck(), "none")

            let mgrMissing = UpdateTransactionManager(dataDir: td.appendingPathComponent("data_missing"))
            try mgrMissing.recordPendingBootVerify(
                version: "v2.0.0",
                installPath: targetApp,
                backupPath: td.appendingPathComponent("missing.app.bak"),
                maxBootAttempts: 1
            )
            XCTAssertEqual(mgrMissing.onStartupCheck(), "rollback_failed")

            let mgrBad = UpdateTransactionManager(dataDir: td.appendingPathComponent("data_bad"))
            try FileManager.default.createDirectory(at: mgrBad.stateURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            try "{truncated".write(to: mgrBad.stateURL, atomically: true, encoding: .utf8)
            XCTAssertEqual(mgrBad.onStartupCheck(), "rollback_failed")
        }
    }

    func testPreparationCancelAndCleanup() throws {
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            try Data("ok".utf8).write(to: gameDir.appendingPathComponent("starlight_core.pak"))
            try Data("partial".utf8).write(to: dataDir.appendingPathComponent("tmp.new"))

            let runner = try GameAdapterRunner(command: ["python3", "adapter.py"], manifestDir: showcaseDir, platform: "macos")
            let coord = PreparationCoordinator(dataDir: dataDir, gameDir: gameDir)
            DispatchQueue.global().asyncAfter(deadline: .now() + .milliseconds(150)) { coord.cancel() }
            let res = coord.run(runner: runner, payload: ["stepDelaySec": 0.4])
            XCTAssertFalse(res.ok)
            XCTAssertTrue(res.canceled)
            XCTAssertFalse(FileManager.default.fileExists(atPath: dataDir.appendingPathComponent("tmp.new").path))
            let logURL = td.appendingPathComponent("prep.log")
            try coord.exportFailureLog(to: logURL)
            XCTAssertTrue(FileManager.default.fileExists(atPath: logURL.path))
        }
    }

    func testLauncherStateAndSettingsPersistence() throws {
        let manifest = try ManifestLoader.load(
            manifestDir: repoRoot.appendingPathComponent("demo-game"),
            platform: "macos",
            stdCatalogURL: repoRoot.appendingPathComponent("core/std_controls.json")
        )
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)

            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            session.setGameDir(gameDir)
            try session.setValue("show_fps", value: true)
            try session.setValue("appearance", value: "dark")
            try session.setValue("update_channel", value: "prerelease")

            let state = LauncherState(dataDir: dataDir)
            XCTAssertEqual(state.gameDir, session.gameDir.path)
            let reloaded = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: URL(fileURLWithPath: state.gameDir, isDirectory: true))
            XCTAssertEqual(JsonValues.asBool(reloaded.getValue("show_fps")), true)
            XCTAssertEqual(reloaded.getValue("appearance") as? String, "dark")
            XCTAssertEqual(reloaded.getValue("update_channel") as? String, "prerelease")

            XCTAssertTrue(try reloaded.restoreTabDefaults("display"))
            XCTAssertEqual(JsonValues.asBool(reloaded.getValue("show_fps")), false)
        }
    }
}
