import Compression
import CryptoKit
import Foundation
#if canImport(AppKit)
import AppKit
#endif
import XCTest
@testable import PsylaunchCore

final class GoldenContractTests: XCTestCase {
    private var repoRoot: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent() // PsylaunchCoreTests
            .deletingLastPathComponent() // Tests
            .deletingLastPathComponent() // macos
            .deletingLastPathComponent() // platforms
            .deletingLastPathComponent() // repo root
    }

    private var demoDir: URL { repoRoot.appendingPathComponent("demo-game") }
    private var stdURL: URL { repoRoot.appendingPathComponent("core/std_controls.json") }

    private func loadGolden(_ name: String) throws -> [String: Any] {
        let url = repoRoot.appendingPathComponent("tests/golden/\(name)")
        let data = try Data(contentsOf: url)
        return try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
    }

    private func withTempDir(_ body: (URL) throws -> Void) throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("psylaunch-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }
        try body(dir)
    }

    func testMigrationsAndSecretExclusion() throws {
        let fixture = try loadGolden("migrations.json")
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let demoMigs = (manifest.settingsSchema["migrations"] as? [[String: Any]]) ?? []

        for c in (fixture["cases"] as? [[String: Any]]) ?? [] {
            let mode = c["mode"] as? String
            if mode == "demo_manifest" {
                let got = try JsonStoreDriver.applyMigrations(
                    c["input"] as! [String: Any],
                    targetVersion: JsonValues.asInt(manifest.settingsSchema["version"]) ?? 1,
                    migrations: demoMigs
                )
                XCTAssertTrue(JsonValues.equals(got, c["expected"]))
            } else if mode == "inline_migrations" {
                let got = try JsonStoreDriver.applyMigrations(
                    c["input"] as! [String: Any],
                    targetVersion: JsonValues.asInt(c["targetVersion"]) ?? 1,
                    migrations: c["migrations"] as! [[String: Any]]
                )
                XCTAssertTrue(JsonValues.equals(got, c["expected"]))
            } else if mode == "demo_persistence" {
                try withTempDir { td in
                    let session = try RuntimeSession(
                        manifest: manifest,
                        dataDir: td.appendingPathComponent("data"),
                        gameDir: td.appendingPathComponent("game")
                    )
                    let setValues = c["setValues"] as! [String: Any]
                    for (k, v) in setValues { try session.setValue(k, value: v) }
                    session.jsonStore.set(c["ephemeralKey"] as! String, value: c["ephemeralValue"], ephemeral: true)
                    try session.jsonStore.save()
                    let raw = try String(contentsOf: td.appendingPathComponent("data/settings.json"), encoding: .utf8)
                    let parsed = try JSONSerialization.jsonObject(with: Data(raw.utf8))
                    XCTAssertTrue(JsonValues.equals(parsed, c["expectedPersisted"]))
                    for forbidden in c["forbiddenSubstrings"] as! [String] {
                        XCTAssertFalse(raw.contains(forbidden))
                    }
                    XCTAssertTrue(JsonValues.equals(session.getValue("access_token"), setValues["access_token"]))
                    XCTAssertTrue(JsonValues.equals(session.jsonStore.get(c["ephemeralKey"] as! String), c["ephemeralValue"]))
                }
            }
        }
    }

    func testIniDriverFormatsCommentsEndingsAndMtimeReload() throws {
        let fixture = try loadGolden("ini_driver.json")
        try withTempDir { td in
            let lf = td.appendingPathComponent("lf.ini")
            try (fixture["initialLf"] as! String).write(to: lf, atomically: true, encoding: .utf8)
            let drvLf = try IniDriver(url: lf)
            drvLf.setTyped(section: "Display", key: "VSync", value: false, format: "bool_01")
            try drvLf.save()
            XCTAssertEqual(try String(contentsOf: lf, encoding: .utf8), fixture["expectedAfterVsyncFalseLf"] as? String)

            let crlf = td.appendingPathComponent("crlf.ini")
            try (fixture["initialCrlf"] as! String).write(to: crlf, atomically: true, encoding: .utf8)
            let drvCrlf = try IniDriver(url: crlf)
            drvCrlf.setTyped(section: "Display", key: "VSync", value: false, format: "bool_01")
            try drvCrlf.save()
            XCTAssertEqual(try String(contentsOf: crlf, encoding: .utf8), fixture["expectedAfterVsyncFalseCrlf"] as? String)

            let insEx = fixture["insertExistingSection"] as! [String: Any]
            let ex = td.appendingPathComponent("ex.ini")
            try (fixture["initialLf"] as! String).write(to: ex, atomically: true, encoding: .utf8)
            let drvEx = try IniDriver(url: ex)
            drvEx.setTyped(section: insEx["section"] as! String, key: insEx["key"] as! String, value: insEx["value"], format: insEx["format"] as! String)
            try drvEx.save()
            XCTAssertEqual(try String(contentsOf: ex, encoding: .utf8), insEx["expectedLf"] as? String)

            let insNew = fixture["insertNewSection"] as! [String: Any]
            let newFile = td.appendingPathComponent("new.ini")
            try (fixture["initialLf"] as! String).write(to: newFile, atomically: true, encoding: .utf8)
            let drvNew = try IniDriver(url: newFile)
            drvNew.setTyped(section: insNew["section"] as! String, key: insNew["key"] as! String, value: insNew["value"], format: insNew["format"] as! String)
            try drvNew.save()
            XCTAssertEqual(try String(contentsOf: newFile, encoding: .utf8), insNew["expectedLf"] as? String)

            let fmtDrv = try IniDriver(url: td.appendingPathComponent("fmt.ini"))
            for (idx, fc) in (fixture["formatCases"] as! [[String: Any]]).enumerated() {
                let scale = JsonValues.asNumber(fc["scale"]) ?? 1.0
                let fmt = fc["format"] as! String
                let key = "K\(idx)"
                fmtDrv.setTyped(section: "Types", key: key, value: fc["value"], format: fmt, scale: scale)
                XCTAssertEqual(fmtDrv.getRaw(section: "Types", key: key), fc["raw"] as? String)
                for alias in fc["readAliases"] as! [String] {
                    fmtDrv.setRaw(section: "Types", key: key, value: alias)
                    XCTAssertTrue(JsonValues.equals(fmtDrv.getTyped(section: "Types", key: key, format: fmt, scale: scale), fc["value"]))
                }
            }

            XCTAssertFalse(try drvLf.reloadIfModified())
            let updated = (fixture["expectedAfterVsyncFalseLf"] as! String).replacingOccurrences(of: "FovPercent=100", with: "FovPercent=120")
            let future = Date().addingTimeInterval(3)
            try updated.write(to: lf, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.modificationDate: future], ofItemAtPath: lf.path)
            XCTAssertTrue(try drvLf.reloadIfModified())
            XCTAssertEqual(JsonValues.asInt(drvLf.getTyped(section: "Camera", key: "FovPercent", format: "int")), 120)
        }
    }

    func testSettingsSearchGolden() throws {
        let fixture = try loadGolden("settings_search.json")
        for c in (fixture["cases"] as? [[String: Any]]) ?? [] {
            let query = c["query"] as! String
            let plat = c["platform"] as! String
            let env = c["environment"] as! String
            let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: plat, environment: env, stdCatalogURL: stdURL)
            let actual: [[String: Any]] = SettingsSearch.search(manifest: manifest, query: query).map { hit in
                ["tabId": hit.tabId, "sectionId": hit.sectionId, "controlId": hit.controlId, "title": hit.title]
            }
            XCTAssertTrue(JsonValues.equals(actual, c["expected"]), "Search mismatch for '\(query)' on \(plat): \(actual)")
        }
    }

    func testVisibilityDefaultsAndLaunchPlan() throws {
        let fixture = try loadGolden("launch_plan_and_defaults.json")
        for (plat, rawExp) in fixture["platformVisibility"] as! [String: [String: Any]] {
            let m = try ManifestLoader.load(manifestDir: demoDir, platform: plat, environment: "native", stdCatalogURL: stdURL)
            XCTAssertEqual(m.tabs.map(\.id), rawExp["tabs"] as? [String])
            XCTAssertEqual(m.tabs[0].sections[0].controls.map(\.id), rawExp["screenControls"] as? [String])
            let wm = m.controlsById["window_mode"]!.choices.map(\.value)
            XCTAssertTrue(JsonValues.equals(wm, rawExp["windowModeChoices"]))
        }

        try withTempDir { td in
            let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "linux", environment: "native", stdCatalogURL: stdURL)
            let session = try RuntimeSession(manifest: manifest, dataDir: td.appendingPathComponent("data"), gameDir: td.appendingPathComponent("game"))

            let pred = fixture["enabledPredicate"] as! [String: Any]
            let target = manifest.controlsById[pred["target"] as! String]!
            try session.setValue(pred["setting"] as! String, value: true)
            XCTAssertEqual(session.isControlEnabled(target), JsonValues.asBool(pred["whenTrue"]))
            try session.setValue(pred["setting"] as! String, value: false)
            XCTAssertEqual(session.isControlEnabled(target), JsonValues.asBool(pred["whenFalse"]))

            let rd = fixture["restoreDefaults"] as! [String: Any]
            for (k, v) in rd["mutations"] as! [String: Any] { try session.setValue(k, value: v) }
            XCTAssertTrue(try session.restoreTabDefaults(rd["tabId"] as! String))
            for (k, v) in rd["expectedAfterRestore"] as! [String: Any] {
                XCTAssertTrue(JsonValues.equals(session.getValue(k), v), "Restore mismatch for \(k)")
            }
            for (k, v) in rd["disabledTabMutation"] as! [String: Any] { try session.setValue(k, value: v) }
            XCTAssertFalse(try session.restoreTabDefaults(rd["disabledTabId"] as! String))
            for (k, v) in rd["disabledTabExpected"] as! [String: Any] {
                XCTAssertTrue(JsonValues.equals(session.getValue(k), v))
            }

            let lp = fixture["launchPlan"] as! [String: Any]
            let cmd = manifest.adapter!["command"] as! [String]
            let runner = try GameAdapterRunner(command: cmd, manifestDir: demoDir, platform: "linux", environment: "native")
            for (k, v) in lp["settingsWhenTrue"] as! [String: Any] { try session.setValue(k, value: v) }
            let pTrue = try session.assembleLaunchPlan(adapterRunner: runner)
            XCTAssertEqual(pTrue.args, lp["expectedArgsWhenTrue"] as? [String])
            XCTAssertEqual(pTrue.env, lp["expectedEnvWhenTrue"] as? [String: String])

            for (k, v) in lp["settingsWhenFalse"] as! [String: Any] { try session.setValue(k, value: v) }
            let pFalse = try session.assembleLaunchPlan(adapterRunner: runner)
            XCTAssertEqual(pFalse.args, lp["expectedArgsWhenFalse"] as? [String])
            XCTAssertEqual(pFalse.env, lp["expectedEnvWhenFalse"] as? [String: String])
        }
    }

    func testAdapterAndSafePaths() throws {
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let cmd = manifest.adapter!["command"] as! [String]
        let runner = try GameAdapterRunner(command: cmd, manifestDir: demoDir, platform: "macos", environment: "native")

        try withTempDir { td in
            let det = try runner.invoke(hook: "detect_game", dataDir: td.path)
            XCTAssertTrue(det.ok)
            XCTAssertFalse(((det.result?["candidates"] as? [Any]) ?? []).isEmpty)

            let ver = try runner.invoke(hook: "verify_edition", gameDir: td.path, dataDir: td.path)
            XCTAssertTrue(ver.ok)
            XCTAssertEqual(ver.result?["status"] as? String, "unsupported")

            var steps: [String] = []
            let done = try runner.streamPrepareInstall(dataDir: td.path) { _, _, step in
                steps.append(step)
            }
            XCTAssertTrue(done.ok)
            XCTAssertEqual(steps, ["check", "prepare", "finish"])

            let secret = "top-secret-abc123"
            let secRes = try runner.invoke(
                hook: "on_setting_changed",
                dataDir: td.path,
                payload: ["settingKey": "session.accessToken", "value": secret],
                secrets: [secret]
            )
            XCTAssertTrue(secRes.ok)
            XCTAssertEqual(GameAdapterRunner.redactText("err=\(secret)", secrets: [secret]), "err=[REDACTED]")

            let leaky = td.appendingPathComponent("leaky.py")
            let leakyScript = """
            import json, sys
            hook = sys.argv[sys.argv.index('--json') + 1]
            s = '\(secret)'
            if hook == 'prepare_install':
                print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'step': 'tok-' + s, 'message': 'msg-' + s}), flush=True)
                print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'prepared': True}}), flush=True)
            elif hook == 'build_launch_plan':
                print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'preflightWarnings': ['warn-' + s]}}), flush=True)
            """
            try leakyScript.write(to: leaky, atomically: true, encoding: .utf8)
            let leakyRunner = try GameAdapterRunner(command: ["python3", leaky.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 10000)
            var seenSteps: [String] = []
            var seenMsgs: [String] = []
            let leakyDone = try leakyRunner.streamPrepareInstall(dataDir: td.path, secrets: [secret]) { _, msg, step in
                seenMsgs.append(msg)
                seenSteps.append(step)
            }
            XCTAssertTrue(leakyDone.ok)
            XCTAssertEqual(seenSteps, ["tok-[REDACTED]"])
            XCTAssertEqual(seenMsgs, ["msg-[REDACTED]"])
            let lpRes = try leakyRunner.invoke(hook: "build_launch_plan", dataDir: td.path, secrets: [secret])
            XCTAssertTrue(lpRes.ok)
            XCTAssertEqual(lpRes.result?["preflightWarnings"] as? [String], ["warn-[REDACTED]"])

            let slow = td.appendingPathComponent("slow_adapter.py")
            try "import signal, time\nsignal.signal(signal.SIGTERM, signal.SIG_IGN)\ntime.sleep(5)\n".write(to: slow, atomically: true, encoding: .utf8)
            let slowRunner = try GameAdapterRunner(command: ["python3", slow.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 250)
            XCTAssertThrowsError(try slowRunner.invoke(hook: "detect_game", dataDir: td.path))

            for bad in ["../secret.json", "/etc/passwd", "sub\\file.json", "C:/foo.json"] {
                XCTAssertThrowsError(try ManifestLoader.resolveSafePath(baseDir: td, relPath: bad, fieldName: "test"))
            }

            let outside = td.deletingLastPathComponent().appendingPathComponent("\(td.lastPathComponent)-outside.ini")
            try "secret=1\n".write(to: outside, atomically: true, encoding: .utf8)
            let link = td.appendingPathComponent("escape.ini")
            defer {
                try? FileManager.default.removeItem(at: link)
                try? FileManager.default.removeItem(at: outside)
            }
            try FileManager.default.createSymbolicLink(at: link, withDestinationURL: outside)
            XCTAssertThrowsError(try ManifestLoader.resolveSafePath(baseDir: td, relPath: "escape.ini", fieldName: "test"))
        }
    }

    func testStrictStoreInlineAndReload() throws {
        let iniFixture = try loadGolden("ini_driver.json")
        let ic = iniFixture["inlineComment"] as! [String: String]
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let migs = (manifest.settingsSchema["migrations"] as? [[String: Any]]) ?? []

        try withTempDir { td in
            let inlineURL = td.appendingPathComponent("inline.ini")
            try ic["initial"]!.write(to: inlineURL, atomically: true, encoding: .utf8)
            let idrv = try IniDriver(url: inlineURL)
            XCTAssertEqual(idrv.getRaw(section: "Display", key: "VSync"), "1")
            XCTAssertEqual(idrv.getRaw(section: "Display", key: "SubtitleColor"), "#FFAA00")
            idrv.setTyped(section: "Display", key: "VSync", value: false, format: "bool_01")
            try idrv.save()
            XCTAssertEqual(try String(contentsOf: inlineURL, encoding: .utf8), ic["expectedAfterVsyncFalse"])

            let badIniURL = td.appendingPathComponent("bad.ini")
            var lossyBytes = Data([0xFF, 0xFE])
            lossyBytes.append(Data("\n[Display]\nVSync=1\n".utf8))
            try lossyBytes.write(to: badIniURL)
            let badDrv = try IniDriver(url: badIniURL)
            XCTAssertEqual(badDrv.getRaw(section: "Display", key: "VSync"), "1")

            let storeURL = td.appendingPathComponent("settings.json")
            try "{\"schemaVersion\":1,\"display.fpsCap\":144}\n".write(to: storeURL, atomically: true, encoding: .utf8)
            let sdrv = try JsonStoreDriver(url: storeURL, targetVersion: 2, migrations: migs)
            let persistedData = try Data(contentsOf: storeURL)
            let persisted = try XCTUnwrap(JSONSerialization.jsonObject(with: persistedData) as? [String: Any])
            XCTAssertEqual(JsonValues.asInt(persisted["schemaVersion"]), 2)
            XCTAssertEqual(JsonValues.asInt(persisted["display.frameRateCap"]), 144)
            XCTAssertEqual(JsonValues.asBool(sdrv.get("display.showFps")), false)

            let futureURL = td.appendingPathComponent("future.json")
            try "{\"schemaVersion\":99}\n".write(to: futureURL, atomically: true, encoding: .utf8)
            XCTAssertThrowsError(try JsonStoreDriver(url: futureURL, targetVersion: 2, migrations: migs))

            let badURL = td.appendingPathComponent("bad.json")
            try "{bad".write(to: badURL, atomically: true, encoding: .utf8)
            XCTAssertThrowsError(try JsonStoreDriver(url: badURL, targetVersion: 2, migrations: migs))
            XCTAssertEqual(try String(contentsOf: badURL, encoding: .utf8), "{bad")

            let mDir = td.appendingPathComponent("manifest")
            try FileManager.default.createDirectory(at: mDir, withIntermediateDirectories: true)
            try "{\"strings\":{\"t\":\"Tab\",\"s\":\"Sec\",\"c\":\"Ctrl\"}}\n".write(to: mDir.appendingPathComponent("strings.json"), atomically: true, encoding: .utf8)
            let launcherJson = "{\"schemaVersion\":1,\"stringsFile\":\"strings.json\",\"tabs\":[{\"id\":\"main\",\"titleKey\":\"t\",\"kind\":\"settings\",\"sections\":[{\"id\":\"sec\",\"titleKey\":\"s\",\"controls\":[{\"id\":\"fov\",\"type\":\"slider\",\"titleKey\":\"c\",\"default\":90,\"bind\":{\"driver\":\"ini\",\"file\":\"game.ini\",\"section\":\"Camera\",\"key\":\"Fov\",\"format\":\"int\",\"reloadOnExternalEdit\":false}}]}]}]}\n"
            try launcherJson.write(to: mDir.appendingPathComponent("launcher.json"), atomically: true, encoding: .utf8)
            let noReloadManifest = try ManifestLoader.load(manifestDir: mDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let iniURL = gameDir.appendingPathComponent("game.ini")
            try "[Camera]\nFov=95\n".write(to: iniURL, atomically: true, encoding: .utf8)
            let sess = try RuntimeSession(manifest: noReloadManifest, dataDir: td.appendingPathComponent("data"), gameDir: gameDir)
            XCTAssertEqual(JsonValues.asInt(sess.getValue("fov")), 95)
            try sess.setValue("fov", value: 110, save: false)
            let future = Date().addingTimeInterval(3)
            try "[Camera]\nFov=70\n".write(to: iniURL, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.modificationDate: future], ofItemAtPath: iniURL.path)
            XCTAssertFalse(try sess.reloadExternalEdits())
            XCTAssertEqual(JsonValues.asInt(sess.getValue("fov")), 110)

            XCTAssertFalse(ManifestLoader.evaluatePredicate(["setting": "flag", "equals": 1], getSetting: { _ in true }, getCapability: { _ in false }))
            XCTAssertTrue(ManifestLoader.evaluatePredicate(["setting": "flag", "notEquals": 1], getSetting: { _ in true }, getCapability: { _ in false }))
            XCTAssertEqual(IniDriver.formatValue(95.9, format: "int"), "95")

            let badArr = td.appendingPathComponent("bad_arr.py")
            try "print('[]')\n".write(to: badArr, atomically: true, encoding: .utf8)
            let badArrRunner = try GameAdapterRunner(command: ["python3", badArr.path], manifestDir: td, platform: "macos", environment: "native")
            XCTAssertThrowsError(try badArrRunner.invoke(hook: "detect_game", dataDir: td.path))

            let badOk = td.appendingPathComponent("bad_ok.py")
            try "import json\nprint(json.dumps({'protocolVersion': 1, 'ok': 'false'}))\n".write(to: badOk, atomically: true, encoding: .utf8)
            let badOkRunner = try GameAdapterRunner(command: ["python3", badOk.path], manifestDir: td, platform: "macos", environment: "native")
            XCTAssertThrowsError(try badOkRunner.invoke(hook: "detect_game", dataDir: td.path))

            let relAdapter = td.appendingPathComponent("rel_adapter.py")
            try "#!/usr/bin/env python3\nimport json, sys\n_ = sys.stdin.read()\nprint(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'candidates': []}}))\n".write(to: relAdapter, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: relAdapter.path)
            let relRunner = try GameAdapterRunner(command: ["./rel_adapter.py"], manifestDir: td, platform: "macos", environment: "native")
            let relRes = try relRunner.invoke(hook: "detect_game", dataDir: td.path)
            XCTAssertTrue(relRes.ok)

            let secret = "swift-adapter-secret-42"
            let recURL = td.appendingPathComponent("recorded.json")
            let recScript = td.appendingPathComponent("recorder.py")
            let recBody = "import json, sys\nreq = json.loads(sys.stdin.read())\nopen('\(recURL.path)', 'w', encoding='utf-8').write(json.dumps(req['payload']))\nprint(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'applied': True, 'message': 'ok', 'needsRestart': False}}))\n"
            try recBody.write(to: recScript, atomically: true, encoding: .utf8)
            let recRunner = try GameAdapterRunner(command: ["python3", recScript.path], manifestDir: td, platform: "macos", environment: "native")
            let secDataDir = td.appendingPathComponent("sec-data")
            let secGameDir = td.appendingPathComponent("sec-game")
            let secSess = try RuntimeSession(manifest: manifest, dataDir: secDataDir, gameDir: secGameDir)
            try secSess.setValue("access_token", value: secret, adapterRunner: recRunner)
            let recData = try Data(contentsOf: recURL)
            let recObj = try XCTUnwrap(JSONSerialization.jsonObject(with: recData) as? [String: Any])
            XCTAssertEqual(recObj["settingKey"] as? String, "session.accessToken")
            XCTAssertEqual(recObj["value"] as? String, secret)
            XCTAssertFalse(FileManager.default.fileExists(atPath: secDataDir.appendingPathComponent("settings.json").path))
        }
    }

    func testUITreeAndHosting() throws {
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            try Data().write(to: gameDir.appendingPathComponent("skyline_data.pak"))
            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            try session.setValue("access_token", value: "swift-secret-xyz", save: false)

            let tree = UITreeBuilder.buildUITree(session: session, theme: "light")
            let raw = String(decoding: try JSONSerialization.data(withJSONObject: tree), as: UTF8.self)
            XCTAssertFalse(raw.contains("swift-secret-xyz"))
            let home = try XCTUnwrap(tree["home"] as? [String: Any])
            let footer = try XCTUnwrap(home["gameCopyFooter"] as? [String: Any])
            XCTAssertEqual(footer["statusSubtitle"] as? String, "Synthetic Demo Build")

            let tabs = try XCTUnwrap(tree["tabs"] as? [[String: Any]])
            let displayTab = try XCTUnwrap(tabs.first { ($0["id"] as? String) == "display" })
            let screenSec = try XCTUnwrap((displayTab["sections"] as? [[String: Any]])?.first)
            let resCtrl = try XCTUnwrap((screenSec["controls"] as? [[String: Any]])?.first { ($0["id"] as? String) == "resolution" })
            XCTAssertEqual(resCtrl["formattedValue"] as? String, "Automatic")
            XCTAssertGreaterThanOrEqual(((resCtrl["choices"] as? [[String: Any]]) ?? []).count, 5)

            let hostingTab = try XCTUnwrap(tabs.first { ($0["id"] as? String) == "hosting" })
            let matchSec = try XCTUnwrap((hostingTab["sections"] as? [[String: Any]])?.first { ($0["id"] as? String) == "match" })
            let ff1 = try XCTUnwrap((matchSec["controls"] as? [[String: Any]])?.first { ($0["id"] as? String) == "hosting_rule_friendly_fire" })
            XCTAssertEqual(JsonValues.asBool(ff1["visible"]), true)

            try session.setHostingMode("time_trial")
            let tree2 = UITreeBuilder.buildUITree(session: session, theme: "dark")
            let tabs2 = try XCTUnwrap(tree2["tabs"] as? [[String: Any]])
            let hostingTab2 = try XCTUnwrap(tabs2.first { ($0["id"] as? String) == "hosting" })
            let matchSec2 = try XCTUnwrap((hostingTab2["sections"] as? [[String: Any]])?.first { ($0["id"] as? String) == "match" })
            let ff2 = try XCTUnwrap((matchSec2["controls"] as? [[String: Any]])?.first { ($0["id"] as? String) == "hosting_rule_friendly_fire" })
            let rs2 = try XCTUnwrap((matchSec2["controls"] as? [[String: Any]])?.first { ($0["id"] as? String) == "hosting_rule_round_seconds" })
            XCTAssertEqual(JsonValues.asBool(ff2["visible"]), false)
            XCTAssertEqual(JsonValues.asBool(rs2["visible"]), true)

            try session.restoreTabDefaults("hosting")
            XCTAssertEqual(session.getHostingMode(), "coop")

            let otherGame = td.appendingPathComponent("other_game")
            try FileManager.default.createDirectory(at: otherGame, withIntermediateDirectories: true)
            session.setGameDir(otherGame)
            XCTAssertEqual(session.gameDir.path, otherGame.standardizedFileURL.resolvingSymlinksInPath().path)
            XCTAssertFalse(UITreeBuilder.detectGameEditionStatus(session: session).ready)

            let localExe = otherGame.appendingPathComponent("local-bin")
            try "#!/bin/sh\nexit 0\n".write(to: localExe, atomically: true, encoding: .utf8)
            try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: localExe.path)
            let resolved = RuntimeSession.resolveLaunchExecutable("local-bin", cwd: otherGame.path)
            XCTAssertEqual(resolved.path, localExe.path)
        }
    }

    #if canImport(AppKit)
    @MainActor
    func testAppKitOverlapDetector() {
        let container = NSView(frame: NSRect(x: 0, y: 0, width: 300, height: 120))
        let b1 = NSButton(frame: NSRect(x: 10, y: 10, width: 100, height: 30))
        let b2 = NSButton(frame: NSRect(x: 50, y: 10, width: 100, height: 30))
        container.addSubview(b1)
        container.addSubview(b2)
        let overlapProblems = UITreeBuilder.findAppKitLayoutProblems(in: container, pageId: "test")
        XCTAssertTrue(overlapProblems.contains { $0.contains("overlapping controls") }, "\(overlapProblems)")
        b2.frame = NSRect(x: 130, y: 10, width: 100, height: 30)
        let cleanProblems = UITreeBuilder.findAppKitLayoutProblems(in: container, pageId: "test")
        XCTAssertEqual(cleanProblems, [])
    }
    #endif

    func testLaunchContextSecretsAndUpdateCheckThrottle() throws {
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let cmd = manifest.adapter!["command"] as! [String]
        let runner = try GameAdapterRunner(command: cmd, manifestDir: demoDir, platform: "macos", environment: "native")
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)

            let secret = "super-secret-token-xyz"
            try session.setValue("access_token", value: secret)
            try session.setHostingMode("coop")
            try session.setHostingRule("friendly_fire", value: true)
            try session.setHostingRule("lap_count", value: 7)

            let pDef = try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "default")
            XCTAssertFalse(pDef.args.contains("--join"))
            XCTAssertFalse(pDef.args.contains("--host"))

            let pJoin = try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "multiplayer_join", invite: ["code": "INV-42"])
            XCTAssertTrue(pJoin.args.contains("--join"))
            XCTAssertTrue(pJoin.args.contains("INV-42"))

            let pHost = try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "multiplayer_host")
            XCTAssertTrue(pHost.args.contains("--host"))
            XCTAssertTrue(pHost.args.contains("coop"))
            XCTAssertTrue(pHost.args.contains("--rule-friendly_fire=True"))
            XCTAssertFalse(pHost.args.contains { $0.hasPrefix("--rule-lap_count=") })
            XCTAssertEqual(pHost.env["SKYLINE_HAS_SECRET"], "1")
            XCTAssertEqual(pHost.preflightWarnings, ["Friendly fire is enabled for this session."])
            XCTAssertFalse(pHost.args.joined(separator: " ").contains(secret))
            XCTAssertFalse(pHost.env.values.joined(separator: " ").contains(secret))

            let report = ProblemReportGenerator.generate(
                manifest: manifest,
                dataDir: dataDir,
                gameDir: gameDir,
                editionStatus: "supported",
                editionLabel: "Verified",
                settings: session.allSettingsSnapshot(includeSecrets: false),
                extraSecrets: session.collectSecretValues()
            )
            XCTAssertFalse(report.contains(secret))

            let st = session.launcherState
            XCTAssertTrue(st.checkUpdatesOnStart)
            XCTAssertTrue(st.shouldAutoCheckUpdates())
            try st.setLastUpdateCheckUtc()
            XCTAssertFalse(st.shouldAutoCheckUpdates())
            try session.setValue("check_updates_on_start", value: false)
            XCTAssertEqual(session.getValue("check_updates_on_start") as? Bool, false)
            XCTAssertFalse(st.shouldAutoCheckUpdates(now: Date().addingTimeInterval(100000)))

            let leakyPlan = td.appendingPathComponent("leaky_plan.py")
            let leakyCode = """
            import json, sys
            req = json.loads(sys.stdin.read())
            s = req['payload']['secrets']['access_token']
            print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [s], 'cwd': '.', 'env': {}, 'preflightWarnings': []}}))
            """
            try leakyCode.write(to: leakyPlan, atomically: true, encoding: .utf8)
            let leakyRunner = try GameAdapterRunner(command: ["python3", leakyPlan.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 10000)
            XCTAssertThrowsError(try session.assembleLaunchPlan(adapterRunner: leakyRunner))
        }
    }

    func testDisplayModesAndControllerPrompts() throws {
        let uw = [
            MonitorInfo(width: 1920, height: 1080, scaleFactor: 1.0, isPrimary: false),
            MonitorInfo(width: 3440, height: 1440, scaleFactor: 1.0, isPrimary: true, modes: [(1920, 1080), (3440, 1440)]),
        ]
        XCTAssertEqual(DisplayModes.buildChoices(monitors: uw).compactMap { $0.value as? String }, ["auto", "3440x1440", "1920x1080"])

        let scaled = [MonitorInfo(width: 1280, height: 720, scaleFactor: 1.5, isPrimary: true)]
        let scaledVals = DisplayModes.buildChoices(monitors: scaled).compactMap { $0.value as? String }
        XCTAssertTrue(scaledVals.contains("1920x1080"))
        XCTAssertFalse(scaledVals.contains("3840x2160"))

        let deckVals = DisplayModes.buildChoices(monitors: [], environment: "steam_deck", gamescopeSize: (1280, 800)).compactMap { $0.value as? String }
        XCTAssertEqual(deckVals, ["auto", "1280x800"])

        XCTAssertEqual(DisplayModes.buildChoices(monitors: []).compactMap { $0.value as? String }, ["auto"])

        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            try session.setValue("resolution", value: "3440x1440")
            session.enableSystemDynamicChoices(monitors: [MonitorInfo(width: 1920, height: 1080, scaleFactor: 1.0, isPrimary: true)])
            let resChoices = session.resolveChoices(manifest.controlsById["resolution"]!)
            XCTAssertEqual(session.getValue("resolution") as? String, "3440x1440")
            XCTAssertEqual(resChoices.last?.value as? String, "3440x1440")
            XCTAssertTrue(resChoices.last?.label.contains("unavailable on this display") == true)
        }
    }

    func testPsyNetFilesAndProductTheme() throws {
        let goldenDir = repoRoot.appendingPathComponent("tests/golden")
        let fmt = ISO8601DateFormatter()
        fmt.formatOptions = [.withInternetDateTime]
        let now = fmt.date(from: "2027-01-01T05:01:00Z")!

        func loadGolden(_ name: String) throws -> [String: Any] {
            let data = try Data(contentsOf: goldenDir.appendingPathComponent(name))
            return try JSONSerialization.jsonObject(with: data, options: []) as! [String: Any]
        }

        let validSession = try loadGolden("psynet_session_valid.json")
        let oldSession = try loadGolden("psynet_session_old.json")
        let validStatus = try loadGolden("psynet_status_valid.json")
        let incompleteStatus = try loadGolden("psynet_status_incomplete.json")
        let unknownVerStatus = try loadGolden("psynet_status_unknown_version.json")

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)

            let written = try PsyNetFiles.writeSession(dataDir: dataDir, session: validSession)
            XCTAssertTrue(FileManager.default.fileExists(atPath: written.path))
            let loaded = PsyNetFiles.readSession(dataDir: dataDir, now: now)
            XCTAssertEqual(loaded?["gameId"] as? String, "skyline")
            XCTAssertTrue(PsyNetFiles.deleteSession(dataDir: dataDir))
            XCTAssertFalse(PsyNetFiles.deleteSession(dataDir: dataDir))

            try JSONSerialization.data(withJSONObject: oldSession).write(to: dataDir.appendingPathComponent(PsyNetFiles.sessionFilename))
            XCTAssertNil(PsyNetFiles.readSession(dataDir: dataDir, now: now))

            var badPw = validSession
            badPw["room"] = ["name": "Room", "password": "secret"]
            XCTAssertThrowsError(try PsyNetFiles.writeSession(dataDir: dataDir, session: badPw))
            try JSONSerialization.data(withJSONObject: badPw).write(to: dataDir.appendingPathComponent(PsyNetFiles.sessionFilename))
            XCTAssertNil(PsyNetFiles.readSession(dataDir: dataDir, now: now))

            let oversized = "{" + String(repeating: " ", count: PsyNetFiles.maxBytes) + "}"
            try oversized.data(using: .utf8)!.write(to: dataDir.appendingPathComponent(PsyNetFiles.sessionFilename))
            XCTAssertNil(PsyNetFiles.readSession(dataDir: dataDir, now: now))

            try JSONSerialization.data(withJSONObject: validStatus).write(to: dataDir.appendingPathComponent(PsyNetFiles.statusFilename))
            let st = PsyNetFiles.readStatus(dataDir: dataDir, now: now)
            XCTAssertEqual(st?["state"] as? String, "hosting")
            XCTAssertNil(PsyNetFiles.readStatus(dataDir: dataDir, now: fmt.date(from: "2027-01-01T05:03:00Z")!))

            for bad in [incompleteStatus, unknownVerStatus] {
                try JSONSerialization.data(withJSONObject: bad).write(to: dataDir.appendingPathComponent(PsyNetFiles.statusFilename))
                XCTAssertNil(PsyNetFiles.readStatus(dataDir: dataDir, now: now))
            }

            let gameDir = td.appendingPathComponent("themed")
            try FileManager.default.copyItem(at: demoDir, to: gameDir)
            let launcherURL = gameDir.appendingPathComponent("launcher.json")
            var launcher = try JSONSerialization.jsonObject(with: Data(contentsOf: launcherURL), options: []) as! [String: Any]
            var product = launcher["product"] as! [String: Any]
            product["theme"] = [
                "accent": "#2563eb",
                "heroStart": "#1b2838",
                "heroEnd": "#0f172a",
                "pillBackground": "#431407",
                "pillForeground": "#ffedd5"
            ]
            launcher["product"] = product
            try JSONSerialization.data(withJSONObject: launcher, options: [.prettyPrinted]).write(to: launcherURL)
            let themed = try ManifestLoader.load(manifestDir: gameDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            XCTAssertEqual(themed.productTheme["accent"], "#2563eb")
            XCTAssertEqual(themed.productTheme["pillForeground"], "#ffedd5")
        }
    }

    func testI18nLocaleFallbackAndSearch() throws {
        let ja = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL, locale: "ja")
        XCTAssertEqual(ja.locale, "ja")
        XCTAssertEqual(ja.home.launchTitle, "起動")
        XCTAssertEqual(ja.uiStrings["ui.nav.back"], "戻る")

        let deAt = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL, locale: "de-AT")
        XCTAssertEqual(deAt.locale, "de")
        XCTAssertEqual(deAt.home.launchTitle, "Starten")
        XCTAssertEqual(deAt.uiStrings["ui.nav.back"], "Zurück")

        let hitsEnKw = SettingsSearch.search(manifest: ja, query: "dark mode")
        XCTAssertTrue(hitsEnKw.contains { $0.controlId == "appearance" })
        let hitsJa = SettingsSearch.search(manifest: ja, query: "外観")
        XCTAssertTrue(hitsJa.contains { $0.controlId == "appearance" })

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let sess = try RuntimeSession(manifest: ja, dataDir: dataDir, gameDir: gameDir)
            let choices = sess.resolveChoices(ja.controlsById["language"]!)
            XCTAssertEqual(choices.compactMap { $0.value as? String }, ["auto", "en", "de", "ja"])
            XCTAssertEqual(choices.last?.label, "日本語")
            try sess.setValue("language", value: "ja")
            XCTAssertEqual(sess.getValue("language") as? String, "ja")
            XCTAssertEqual(LauncherState(dataDir: dataDir).language, "ja")
        }
    }

    func testCanonicalInputNamesAndRebindConflicts() {
        XCTAssertEqual(InputNames.fromMacKeyCode(13), "KeyW")
        XCTAssertEqual(InputNames.fromMacKeyCode(49), "Space")
        XCTAssertEqual(InputNames.fromMacMouseButton(0), "MouseLeft")
        XCTAssertEqual(InputNames.fromMacScroll(deltaY: 1.0), "WheelUp")
        XCTAssertEqual(InputNames.fromGamepadButton("south"), "GamepadSouth")

        let actions = [
            RebindActionSpec(id: "jump", label: "Jump", group: "movement", allowedDevices: ["keyboard", "mouse", "gamepad"], defaultBindings: ["keyboard": "Space", "gamepad": "GamepadSouth"], allowEmpty: true),
            RebindActionSpec(id: "crouch", label: "Crouch", group: "movement", allowedDevices: ["keyboard", "mouse", "gamepad"], defaultBindings: ["keyboard": "ControlLeft"], allowEmpty: false),
            RebindActionSpec(id: "fire", label: "Fire", group: "combat", allowedDevices: ["keyboard", "mouse"], defaultBindings: ["keyboard": "MouseLeft"], allowEmpty: true),
        ]
        var cur = InputNames.normalizeBindingsMap(nil, actions: actions)
        let r1 = InputNames.applyBinding(cur, actions: actions, actionId: "crouch", canonical: "Space")
        XCTAssertNil(r1.error)
        XCTAssertEqual(r1.swappedWith, "jump")
        cur = r1.bindings
        XCTAssertEqual(cur["crouch"]?["keyboard"], "Space")
        XCTAssertEqual(cur["jump"]?["keyboard"], "ControlLeft")

        let r2 = InputNames.applyBinding(cur, actions: actions, actionId: "fire", canonical: "Space")
        XCTAssertNil(r2.error)
        XCTAssertNil(r2.swappedWith)
        cur = r2.bindings

        let r3 = InputNames.applyBinding(cur, actions: actions, actionId: "fire", canonical: "GamepadEast")
        XCTAssertEqual(r3.error, "disallowed")

        cur = InputNames.clearBinding(cur, actions: actions, actionId: "crouch", slot: "keyboard")
        XCTAssertEqual(cur["crouch"]?["keyboard"], "Space")
        cur = InputNames.clearBinding(cur, actions: actions, actionId: "jump", slot: "keyboard")
        XCTAssertNil(cur["jump"]?["keyboard"])

        let preset = RebindPresetSpec(id: "alt", label: "Alt", bindings: ["jump": ["keyboard": "KeyW", "gamepad": "GamepadNorth"]])
        let applied = InputNames.applyPreset(actions, preset: preset)
        XCTAssertEqual(applied["jump"]?["keyboard"], "KeyW")
        XCTAssertEqual(InputNames.defaultBindingsMap(actions)["jump"]?["keyboard"], "Space")
    }

    func testControllerNavProcessor() {
        let nav = ControllerNavProcessor()
        XCTAssertEqual(nav.poll(state: ControllerState(connected: false, buttons: ["a"]), nowMs: 0), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["a"]), nowMs: 10, isFocused: false), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["a"]), nowMs: 20, isGameRunning: true), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["a"]), nowMs: 30, isCapturingBinding: true), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: []), nowMs: 50), [])

        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["a"]), nowMs: 100), [.select])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["a"]), nowMs: 130), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, lx: 0.3, ly: 0.8), nowMs: 200), [.moveDown])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, lx: 0.3, ly: 0.8), nowMs: 400), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, lx: 0.3, ly: 0.8), nowMs: 600), [.moveDown])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: ["lb", "start"]), nowMs: 700), [.pagePrev, .launch])

        XCTAssertTrue(ControllerNavProcessor.isSteamGamepadUI(env: ["SteamDeck": "1"]))
        XCTAssertFalse(ControllerNavProcessor.isSteamGamepadUI(env: [:]))

        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Sony DualSense Wireless Controller"), "playstation")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Generic Pad", vendorId: 0x054C), "playstation")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Xbox Wireless Controller"), "xbox")
    }

    func testPsyNetProtocolAndClient() throws {
        let golden = try loadGolden("psynet_protocol.json")

        let validLobbies = try XCTUnwrap(golden["valid_lobbies"] as? [[String: Any]])
        for item in validLobbies {
            let packet = try XCTUnwrap(item["packet"] as? String)
            let exp = try XCTUnwrap(item["expected"] as? [String: Any])
            let lobby = try XCTUnwrap(PsyNetClient.parseLobbyPacket(packet), "Failed lobby: \(packet)")
            XCTAssertEqual(lobby.code, exp["code"] as? String)
            XCTAssertEqual(lobby.hostIp, exp["host_ip"] as? String)
            XCTAssertEqual(lobby.port, exp["port"] as? Int)
            XCTAssertEqual(lobby.players, exp["players"] as? Int)
            XCTAssertEqual(lobby.maxPlayers, exp["max_players"] as? Int)
            XCTAssertEqual(lobby.mode, exp["mode"] as? String)
            XCTAssertEqual(lobby.level, exp["level"] as? String)
            XCTAssertEqual(lobby.hostName, exp["host_name"] as? String)
            XCTAssertEqual(lobby.hasPassword, exp["has_password"] as? Bool)
            XCTAssertEqual(lobby.serverName, exp["server_name"] as? String)
            XCTAssertEqual(lobby.version, exp["version"] as? Int)
            XCTAssertEqual(lobby.pingMs, exp["ping_ms"] as? Int)
        }

        let invalidPackets = try XCTUnwrap(golden["invalid_packets"] as? [String])
        for raw in invalidPackets {
            XCTAssertEqual(PsyNetClient.parseServerPacket(raw), .invalid, raw)
        }

        let errorPackets = try XCTUnwrap(golden["error_packets"] as? [[String: Any]])
        for item in errorPackets {
            let packet = try XCTUnwrap(item["packet"] as? String)
            let kind = try XCTUnwrap(item["kind"] as? String)
            let parsed = PsyNetClient.parseServerPacket(packet)
            switch kind {
            case "UNSUPPORTED_GAME":
                if case .unsupportedGame = parsed { } else { XCTFail("Expected unsupportedGame") }
            case "UPDATE_REQUIRED":
                if case .updateRequired(_, let minVer) = parsed {
                    XCTAssertEqual(minVer, item["min_version"] as? String)
                } else {
                    XCTFail("Expected updateRequired")
                }
            case "RATE_LIMIT":
                XCTAssertEqual(parsed, .rateLimit)
            case "ROOM_CLOSED":
                XCTAssertEqual(parsed, .roomClosed)
            case "INVALID_ROOM":
                XCTAssertEqual(parsed, .invalidRoom)
            case "BLOCKED_NAME":
                XCTAssertEqual(parsed, .blockedName)
            default:
                XCTFail("Unexpected kind \(kind)")
            }
            if let expectedKey = item["error_key"] as? String {
                XCTAssertEqual(PsyNetClient.errorKeyForCode(kind.lowercased()), expectedKey)
            }
        }

        let validInvites = try XCTUnwrap(golden["valid_invites"] as? [[String: Any]])
        for item in validInvites {
            let raw = try XCTUnwrap(item["raw"] as? String)
            let inv = try XCTUnwrap(PsyNetClient.parseInvite(raw, allowedSchemes: ["braintumbler"]), raw)
            XCTAssertEqual(inv.code, item["code"] as? String)
            XCTAssertEqual(inv.host, item["host"] as? String)
            XCTAssertEqual(inv.port, item["port"] as? Int)
            XCTAssertEqual(inv.fingerprint, item["fingerprint"] as? String)
            XCTAssertEqual(inv.scheme, item["scheme"] as? String)
            XCTAssertEqual(inv.server, item["server"] as? String)
        }

        let invalidInvites = try XCTUnwrap(golden["invalid_invites"] as? [String])
        for raw in invalidInvites {
            XCTAssertNil(PsyNetClient.parseInvite(raw, allowedSchemes: ["braintumbler"]), raw)
        }
        XCTAssertNil(PsyNetClient.parseInvite(String(repeating: "A", count: 513)))
        XCTAssertEqual(PsyNetClient.errorKeyForCode("rate_limit"), "ui.psynet.rate_limit")

        let td = FileManager.default.temporaryDirectory.appendingPathComponent("psynet-cli-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: td, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: td) }

        let caps: [String: Any] = [
            "multiplayer": [
                "enabled": true,
                "uiMode": "launcher_room_browser",
                "psynetGameId": "demo",
                "defaultServer": "relay.example.com:27779",
                "serverEnvVar": "DEMO_RELAY"
            ]
        ]
        let epDefault = try XCTUnwrap(PsyNetClient.discoverServer(capabilities: caps, dataDir: td, env: [:]))
        XCTAssertEqual(epDefault.source, "default")
        XCTAssertFalse(epDefault.isCustom)

        try "# comment\n127.0.0.1:27780\n".write(to: td.appendingPathComponent("psynet.txt"), atomically: true, encoding: .utf8)
        let epFile = try XCTUnwrap(PsyNetClient.discoverServer(capabilities: caps, dataDir: td, env: [:]))
        XCTAssertEqual(epFile.source, "file")
        XCTAssertEqual(epFile.formatted, "127.0.0.1:27780")
        XCTAssertTrue(epFile.isCustom)

        let epEnv = try XCTUnwrap(PsyNetClient.discoverServer(capabilities: caps, dataDir: td, env: ["DEMO_RELAY": "[::1]:27781"]))
        XCTAssertEqual(epEnv.source, "env")
        XCTAssertEqual(epEnv.formatted, "[::1]:27781")
        XCTAssertTrue(epEnv.isCustom)

        try? FileManager.default.removeItem(at: td.appendingPathComponent("psynet.txt"))
        var capsWithUrl = caps
        var mpWithUrl = (caps["multiplayer"] as? [String: Any]) ?? [:]
        mpWithUrl["serverListUrl"] = "https://example.com/psynet.txt"
        capsWithUrl["multiplayer"] = mpWithUrl
        let epUrl = try XCTUnwrap(PsyNetClient.discoverServer(capabilities: capsWithUrl, dataDir: td, env: [:], fetchUrl: { _ in "192.0.2.5:27782\n" }))
        XCTAssertEqual(epUrl.source, "url")
        XCTAssertEqual(epUrl.formatted, "192.0.2.5:27782")
        XCTAssertTrue(epUrl.isCustom)

        let disabledCaps: [String: Any] = ["multiplayer": ["enabled": false, "serverListUrl": "https://example.com/psynet.txt"]]
        XCTAssertNil(PsyNetClient.discoverServer(capabilities: disabledCaps, dataDir: td, env: [:], fetchUrl: { _ in XCTFail("should not fetch"); return nil }))

        // Mock UDP server verifying challenge-response, missing-room retry, and protocolVersion mismatch
        let srvFd = socket(AF_INET, SOCK_DGRAM, 0)
        XCTAssertGreaterThanOrEqual(srvFd, 0)
        defer { close(srvFd) }

        var bindAddr = sockaddr_in()
        bindAddr.sin_family = sa_family_t(AF_INET)
        bindAddr.sin_port = 0
        bindAddr.sin_addr.s_addr = inet_addr("127.0.0.1")
        let bound = withUnsafePointer(to: &bindAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.bind(srvFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        XCTAssertEqual(bound, 0)

        var actualAddr = sockaddr_in()
        var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &actualAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                getsockname(srvFd, sa, &addrLen)
            }
        }
        let srvPort = Int(UInt16(bigEndian: actualAddr.sin_port))

        let serverDone = expectation(description: "UDP mock server finished")
        DispatchQueue.global().async {
            var buf = [UInt8](repeating: 0, count: 1024)
            var attempt = 0
            while attempt < 2 {
                var remote = sockaddr_storage()
                var remoteLen = socklen_t(MemoryLayout<sockaddr_storage>.size)
                let n = withUnsafeMutablePointer(to: &remote) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        recvfrom(srvFd, &buf, buf.count, 0, sa, &remoteLen)
                    }
                }
                if n <= 0 { break }
                let msg = String(decoding: buf[0..<n], as: UTF8.self)
                let sendPkt: (String) -> Void = { pkt in
                    let bytes = Array(pkt.utf8)
                    _ = bytes.withUnsafeBytes { bptr in
                        withUnsafePointer(to: &remote) { rptr in
                            rptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                                sendto(srvFd, bptr.baseAddress, bytes.count, 0, sa, remoteLen)
                            }
                        }
                    }
                }
                if msg == "PSYRELAY1|LIST3|demo" {
                    sendPkt("PSYRELAY1|LIST_CHALLENGE|12345-67890")
                } else if msg == "PSYRELAY1|LIST3|demo|12345-67890" {
                    attempt += 1
                    sendPkt("PSYRELAY1|LOBBY|ROOM1|198.51.100.1|27777|1|4|coop|lv1|Host1|0|Srv|1|10")
                    if attempt == 1 {
                        sendPkt("PSYRELAY1|LIST_END|2")
                    } else {
                        sendPkt("PSYRELAY1|LOBBY|ROOM2|198.51.100.2|27777|2|4|vs|lv2|Host2|1|Srv|2|20")
                        sendPkt("PSYRELAY1|LIST_END|2")
                    }
                }
            }
            serverDone.fulfill()
        }

        let listRes = PsyNetClient.listLobbies(host: "127.0.0.1", port: srvPort, gameId: "demo", timeoutSeconds: 1.5, protocolVersion: 1)
        wait(for: [serverDone], timeout: 3.0)
        XCTAssertTrue(listRes.ok)
        XCTAssertTrue(listRes.retried)
        XCTAssertEqual(listRes.lobbies.map { $0.code }, ["ROOM1", "ROOM2"])
        XCTAssertEqual(listRes.lobbies.map { $0.isCompatible }, [true, false])
        XCTAssertEqual(listRes.expectedCount, 2)
    }

    func testJoinIpcAndDiscordFraming() throws {
        let inv = try XCTUnwrap(JoinIpc.extractInviteArg(["--foo", "braintumbler://198.51.100.9:27779/JOIN99#FP123"], allowedSchemes: ["braintumbler"]))
        XCTAssertEqual(inv.code, "JOIN99")
        XCTAssertEqual(inv.fingerprint, "FP123")
        XCTAssertTrue(JoinIpc.inviteUsesCustomServer(inv, configured: PsyNetEndpoint(host: "127.0.0.1", port: 27779, source: "default", isCustom: false)))
        XCTAssertFalse(JoinIpc.inviteUsesCustomServer(inv, configured: PsyNetEndpoint(host: "198.51.100.9", port: 27779, source: "default", isCustom: false)))

        let payload = JoinIpc.buildJoinSessionPayload(invite: inv, protocolVersion: 2)
        XCTAssertNotNil(PsyNetFiles.validateSession(payload))
        var badFp = payload
        badFp["room"] = ["code": "JOIN99", "fingerprint": "bad fp!"]
        XCTAssertNil(PsyNetFiles.validateSession(badFp))
        XCTAssertEqual(payload["role"] as? String, "join")
        let launchInv = JoinIpc.buildJoinLaunchInvite(inv)
        XCTAssertEqual(launchInv["code"] as? String, "JOIN99")

        let frame = try JoinIpc.encodeDiscordFrame(
            opcode: JoinIpc.discordOpFrame,
            payload: ["cmd": "DISPATCH", "evt": "ACTIVITY_JOIN", "data": ["secret": "ABCD@127.0.0.1:27779"]]
        )
        let decoded = try XCTUnwrap(JoinIpc.decodeDiscordFrame(frame))
        XCTAssertEqual(decoded.opcode, JoinIpc.discordOpFrame)
        XCTAssertEqual(decoded.consumed, frame.count)
        let parsed = try XCTUnwrap(JoinIpc.parseDiscordActivityJoin(decoded.payload))
        XCTAssertEqual(parsed.code, "ABCD")
    }

    func testHostingIOAndPlayerCount() throws {
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            try session.setHostingRoomName("Campfire", save: false)
            try session.setHostingVisibility("friends", save: false)
            try session.setHostingPort(28000, save: false)
            try session.setHostingSaveSlot("slot2", save: true)
            session.setHostingRoomCode("CODE99")
            session.setHostingPassword("s3cr3tPw!")

            let settingsRaw = try String(contentsOf: dataDir.appendingPathComponent("settings.json"), encoding: .utf8)
            XCTAssertFalse(settingsRaw.contains("s3cr3tPw!"))
            XCTAssertFalse(settingsRaw.contains("CODE99"))
            let secrets = session.collectSecretMap()
            XCTAssertEqual(secrets["hosting_password"], "s3cr3tPw!")
            XCTAssertEqual(secrets["hosting_room_code"], "CODE99")

            let ctx = try XCTUnwrap(session.buildHostingContext())
            var scrubbed = HostingIO.exportSetup(manifest: manifest, hostingState: ctx, includeSecrets: false, roomCode: "CODE99", password: "s3cr3tPw!")
            XCTAssertNil(scrubbed["password"])
            XCTAssertNil(scrubbed["roomCode"])
            let withSec = HostingIO.exportSetup(manifest: manifest, hostingState: ctx, includeSecrets: true, roomCode: "CODE99", password: "s3cr3tPw!")
            XCTAssertEqual(withSec["password"] as? String, "s3cr3tPw!")
            XCTAssertEqual(withSec["roomCode"] as? String, "CODE99")

            scrubbed["port"] = 99999
            scrubbed["visibility"] = "public_invalid"
            let raw = try JSONSerialization.data(withJSONObject: scrubbed)
            let imp = HostingIO.importSetup(manifest: manifest, rawData: raw)
            XCTAssertTrue(imp.ok)
            XCTAssertEqual(imp.roomName, "Campfire")
            XCTAssertTrue(imp.skippedFields.contains("port"))
            XCTAssertTrue(imp.skippedFields.contains("visibility"))
            XCTAssertFalse(HostingIO.importSetup(manifest: manifest, rawData: Data(repeating: 0x20, count: HostingIO.maxBytes + 1)).ok)
        }

        let lobbies = [
            PsyNetLobby(code: "A", hostIp: "127.0.0.1", port: 27777, players: 2, maxPlayers: 4, mode: "coop", level: "lv1", hostName: "H1", hasPassword: false, serverName: "S1", version: 1),
            PsyNetLobby(code: "B", hostIp: "127.0.0.1", port: 27778, players: 3, maxPlayers: 4, mode: "coop", level: "lv2", hostName: "H2", hasPassword: true, serverName: "S2", version: 1)
        ]
        XCTAssertEqual(HostingIO.computePlayersOnline(lobbies), 5)
        XCTAssertTrue(HostingIO.formatPlayersOnline(manifest: manifest, count: 5).contains("5"))
    }

    func testRoomBrowserAndLocalRooms() throws {
        let raw: [[String: Any]] = [
            ["code": "LAN1\n", "hostIp": "192.168.1.50", "port": 27777, "players": 2, "maxPlayers": 4, "hostName": "Alice\u{0007}", "version": 2],
            ["code": "LAN2", "hostIp": "192.168.1.51", "port": 27778, "players": 1, "maxPlayers": 4, "hostName": "Bob", "version": 1],
            ["code": "BAD", "hostIp": "192.168.1.52", "port": 99999]
        ]
        let parsed = HostingIO.parseLocalRooms(raw, protocolVersion: 2)
        XCTAssertEqual(parsed.count, 2)
        XCTAssertEqual(parsed[0].code, "LAN1")
        XCTAssertEqual(parsed[0].hostName, "Alice")
        XCTAssertTrue(parsed[0].isCompatible)
        XCTAssertFalse(parsed[1].isCompatible)

        let relay = [PsyNetLobby(code: "LAN1", hostIp: "192.168.1.50", port: 27777, players: 2, maxPlayers: 4, mode: "coop", level: "lv1", hostName: "Alice", hasPassword: false, serverName: "Relay", version: 2)]
        let merged = HostingIO.mergeLobbies(relay, parsed)
        XCTAssertEqual(merged.count, 2)
        XCTAssertEqual(HostingIO.sampleBrowserLobbies(protocolVersion: 2).count, 2)

        let upd = ReleaseUpdate(
            tag: "v1.2.0",
            title: "v1.2.0",
            notes: "",
            htmlURL: "https://github.com/coreydwillis/Psylaunch/releases/tag/v1.2.0",
            prerelease: false,
            assets: [
                ReleaseAsset(name: "demo-1.2.0-macos-x64.dmg", url: "https://github.com/a/b/1", sha256: nil),
                ReleaseAsset(name: "demo-1.2.0-macos-arm64.dmg", url: "https://github.com/a/b/2", sha256: nil)
            ]
        )
        XCTAssertEqual(SelfUpdater.selectPlatformAsset(update: upd, platform: "macos", assetPrefix: "demo-", arch: "arm64")?.name, "demo-1.2.0-macos-arm64.dmg")
        XCTAssertEqual(SelfUpdater.selectPlatformAsset(update: upd, platform: "macos", assetPrefix: "demo-", arch: "x64")?.name, "demo-1.2.0-macos-x64.dmg")
    }

    func testMockConsumerContracts() throws {
        let mockBtDir = repoRoot.appendingPathComponent("tests/fixtures/mock-brain-tumbler")
        let mockDcoteDir = repoRoot.appendingPathComponent("tests/fixtures/mock-dcote")

        let btManifest = try ManifestLoader.load(manifestDir: mockBtDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        XCTAssertEqual(btManifest.tabs.count, 10)
        XCTAssertEqual(btManifest.hosting?.modes.count, 15)
        XCTAssertEqual(btManifest.hosting?.worlds.count, 48)
        XCTAssertEqual(btManifest.hosting?.rules.count, 73)
        XCTAssertEqual(btManifest.hosting?.sessionFields.showSaveSlot, false)
        XCTAssertEqual(btManifest.hosting?.sessionFields.defaultPort, 27777)

        func hostingMap(_ session: RuntimeSession) -> [String: SynthesizedControl] {
            var out: [String: SynthesizedControl] = [:]
            for sec in UITreeBuilder.synthesizeHostingSections(session: session) {
                for c in sec.controls { out[c.id] = c }
            }
            return out
        }

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            try Data([1]).write(to: gameDir.appendingPathComponent("mock_bt.pak"))

            let runner = try GameAdapterRunner(command: ["python3", "adapter.py"], manifestDir: mockBtDir, platform: "macos", environment: "native", timeoutMs: 10000)
            let session = try RuntimeSession(manifest: btManifest, dataDir: dataDir, gameDir: gameDir, adapterRunner: runner)

            try session.setValue("master_volume", value: 75)
            let audioIni = try String(contentsOf: gameDir.appendingPathComponent("AudioSettings.ini"), encoding: .utf8)
            XCTAssertTrue(audioIni.replacingOccurrences(of: " ", with: "").contains("MasterVolume=0.75"))
            session.reloadAllStores()
            XCTAssertEqual(JsonValues.asInt(session.getValue("master_volume")), 75)

            session.enableSystemDynamicChoices(monitors: [MonitorInfo(width: 1920, height: 1080, scaleFactor: 1.0, isPrimary: true)])
            try session.setValue("resolution", value: "custom")
            let customOpt = session.resolveChoices(btManifest.controlsById["resolution"]!).first { ($0.value as? String) == "custom" }
            XCTAssertNotNil(customOpt)
            XCTAssertFalse(customOpt?.label.lowercased().contains("unavailable") == true)

            let initItems = session.getValue("cut_content_items") as? [Any]
            XCTAssertEqual(initItems?.count, 2)
            let actRes = try runner.invoke(hook: "run_action", gameDir: gameDir.path, dataDir: dataDir.path, settings: [:], payload: ["actionId": "refresh_cut_content"])
            XCTAssertTrue(actRes.ok)
            XCTAssertEqual(JsonValues.asBool(actRes.result?["refreshSettings"]), true)
            session.reloadAllStores()
            XCTAssertEqual((session.getValue("cut_content_items") as? [Any])?.count, 3)

            try session.setValue("check_updates_on_start", value: false)
            _ = try session.restoreTabDefaults("launcher")
            XCTAssertEqual(session.getValue("check_updates_on_start") as? Bool, true)

            try session.setValue("rebind_table", value: ["jump": ["keyboard": "K"]])
            _ = try session.restoreTabDefaults("controls")
            let rb = session.getValue("rebind_table") as? [String: Any]
            let jump = rb?["jump"] as? [String: Any]
            XCTAssertEqual(jump?["keyboard"] as? String, "Space")

            try session.setHostingMode("coop")
            var hc = hostingMap(session)
            XCTAssertNil(hc["hosting_save_slot"])
            XCTAssertEqual(hc["hosting_room_code"]?.visible, true)
            XCTAssertEqual(hc["hosting_world"]?.visible, false)
            try session.setHostingRule("coop_save_slot", value: "none")
            hc = hostingMap(session)
            XCTAssertEqual(hc["hosting_world"]?.visible, true)
            try session.setHostingVisibility("local")
            hc = hostingMap(session)
            XCTAssertEqual(hc["hosting_room_code"]?.visible, false)
            try session.setHostingVisibility("friends")

            XCTAssertEqual(session.getHostingRule("enemies_attack") as? Bool, true)
            try session.setHostingRule("attack_passive_animals", value: false)
            try session.setHostingMode("freeroam")
            XCTAssertEqual(session.getHostingRule("enemies_attack") as? Bool, false)
            XCTAssertEqual(session.getHostingRule("peaceful_aggressive_animals") as? Bool, true)
            XCTAssertEqual(session.getHostingRule("attack_passive_animals") as? Bool, false)
            try session.setHostingRule("enemies_attack", value: true)
            try session.setHostingMode("coop")
            XCTAssertEqual(session.getHostingRule("enemies_attack") as? Bool, true)
            XCTAssertEqual(session.getHostingRule("peaceful_aggressive_animals") as? Bool, false)
            XCTAssertEqual(session.getHostingRule("attack_passive_animals") as? Bool, true)
        }

        let dcMac = try ManifestLoader.load(manifestDir: mockDcoteDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let dcWin = try ManifestLoader.load(manifestDir: mockDcoteDir, platform: "windows", environment: "native", stdCatalogURL: stdURL)
        XCTAssertEqual(dcMac.tabs.count, 12)
        XCTAssertEqual(dcWin.tabs.count, 14)
        XCTAssertEqual(dcMac.controlsById["window_mode"]?.bind?["file"] as? String, "Enhancements.cfg")
        XCTAssertEqual(dcMac.controlsById["window_mode"]?.bind?["base"] as? String, "data_dir")
        XCTAssertEqual(dcWin.controlsById["window_mode"]?.bind?["file"] as? String, "CoCHD.ini")

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            try Data([1]).write(to: gameDir.appendingPathComponent("mock_dcote.pak"))
            let cfgURL = dataDir.appendingPathComponent("Enhancements.cfg")
            try "[Other]\nExisting=1\n".write(to: cfgURL, atomically: true, encoding: .utf8)

            let runner = try GameAdapterRunner(command: ["python3", "adapter.py"], manifestDir: mockDcoteDir, platform: "macos", environment: "native", timeoutMs: 10000)
            let session = try RuntimeSession(manifest: dcMac, dataDir: dataDir, gameDir: gameDir, adapterRunner: runner)
            try session.setValue("film_grain", value: true)
            let rawCfg = try String(contentsOf: cfgURL, encoding: .utf8)
            let fgRange = try XCTUnwrap(rawCfg.range(of: "NoFilmGrain"))
            let secRange = try XCTUnwrap(rawCfg.range(of: "[Other]"))
            XCTAssertTrue(fgRange.lowerBound < secRange.lowerBound)
            XCTAssertTrue(rawCfg.replacingOccurrences(of: " ", with: "").contains("NoFilmGrain=0"))
            XCTAssertEqual(session.getValue("film_grain") as? Bool, true)
            XCTAssertEqual(session.getValue("controller_status") as? String, "Ready (Synthetic XInput)")
            XCTAssertEqual(session.getHostingPort(), 39741)

            let winRunner = try GameAdapterRunner(command: ["python3", "adapter.py"], manifestDir: mockDcoteDir, platform: "windows", environment: "native", timeoutMs: 10000)
            let winSession = try RuntimeSession(manifest: dcWin, dataDir: dataDir, gameDir: gameDir, adapterRunner: winRunner)
            try winSession.setValue("controller_status", value: "stale")
            try winSession.setValue("reshade_preset", value: "crisp")
            XCTAssertEqual(winSession.getValue("controller_status") as? String, "Ready (Synthetic XInput)")
        }
    }

    func testNintendoAndControllerFramework() throws {
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Nintendo Switch Pro Controller"), "nintendo")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Joy-Con (L/R)"), "nintendo")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Generic Pad", vendorId: 0x057E), "nintendo")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Xbox Pro Controller"), "xbox")

        let ninEast = ControllerNavProcessor()
        XCTAssertEqual(
            ninEast.poll(state: ControllerState(connected: true, buttons: ["b"], style: "nintendo"), nowMs: 100, nintendoConfirmEast: true),
            [.select]
        )
        XCTAssertEqual(
            ninEast.poll(state: ControllerState(connected: true, buttons: ["a"], style: "nintendo"), nowMs: 150, nintendoConfirmEast: true),
            [.back]
        )

        let ninSouth = ControllerNavProcessor()
        XCTAssertEqual(
            ninSouth.poll(state: ControllerState(connected: true, buttons: ["a"], style: "nintendo"), nowMs: 100, nintendoConfirmEast: false),
            [.select]
        )
        XCTAssertEqual(
            ninSouth.poll(state: ControllerState(connected: true, buttons: ["b"], style: "nintendo"), nowMs: 150, nintendoConfirmEast: false),
            [.back]
        )

        XCTAssertEqual(InputNames.displayLabel("GamepadEast", style: "nintendo"), "A")
        XCTAssertEqual(InputNames.displayLabel("GamepadSouth", style: "nintendo"), "B")
        XCTAssertEqual(InputNames.displayLabel("GamepadL2", style: "nintendo"), "ZL")
        XCTAssertEqual(InputNames.displayLabel("GamepadR2", style: "nintendo"), "ZR")
        XCTAssertEqual(InputNames.displayLabel("GamepadSouth", style: "playstation"), "Cross")
        XCTAssertEqual(InputNames.displayLabel("GamepadEast", style: "xbox"), "B")
        XCTAssertEqual(InputNames.fromGamepadButton("nintendo_a"), "GamepadEast")
        XCTAssertEqual(InputNames.fromGamepadButton("nintendo_b"), "GamepadSouth")
        XCTAssertEqual(InputNames.fromGamepadButton("zl"), "GamepadL2")
        XCTAssertEqual(InputNames.fromGamepadButton("zr"), "GamepadR2")
        XCTAssertEqual(InputNames.fromGamepadButton("padplus"), "GamepadStart")
        XCTAssertEqual(InputNames.fromGamepadButton("padminus"), "GamepadSelect")

        let mockDcoteDir = repoRoot.appendingPathComponent("tests/fixtures/mock-dcote")
        try withTempDir { td in
            let copyDir = td.appendingPathComponent("mock_copy")
            try FileManager.default.copyItem(at: mockDcoteDir, to: copyDir)
            let lp = copyDir.appendingPathComponent("launcher.json")
            let smManifest = try ManifestLoader.load(manifestDir: copyDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let smSession = try RuntimeSession(manifest: smManifest, dataDir: td.appendingPathComponent("sm_data"), gameDir: td.appendingPathComponent("sm_game"))
            XCTAssertTrue(smSession.simpleModeSupported)
            XCTAssertFalse(smSession.getSimpleMode())
            try smSession.setSimpleMode(true, save: true)
            XCTAssertTrue(smSession.isTabHiddenBySimpleMode("graphics"))
            let smTree = UITreeBuilder.buildUITree(session: smSession)
            let smNav = (smTree["navigation"] as? [[String: Any]]) ?? []
            XCTAssertEqual(smNav.first(where: { ($0["id"] as? String) == "graphics" })?["visible"] as? Bool, false)
            try smSession.setSimpleMode(false, save: true)
            XCTAssertFalse(smSession.isTabHiddenBySimpleMode("graphics"))
            var doc = try JSONSerialization.jsonObject(with: Data(contentsOf: lp)) as! [String: Any]
            var caps = doc["capabilities"] as! [String: Any]
            var cc = caps["controller"] as! [String: Any]
            cc["supportedTypes"] = ["xbox", "nintendo"]
            caps["controller"] = cc
            doc["capabilities"] = caps
            var tabs = doc["tabs"] as! [[String: Any]]
            for ti in 0..<tabs.count {
                guard var sections = tabs[ti]["sections"] as? [[String: Any]] else { continue }
                for si in 0..<sections.count {
                    var controls = sections[si]["controls"] as! [[String: Any]]
                    for ci in 0..<controls.count {
                        if (controls[ci]["id"] as? String) == "controller_status" {
                            controls[ci].removeValue(forKey: "bind")
                            controls[ci].removeValue(forKey: "default")
                        }
                    }
                    sections[si]["controls"] = controls
                }
                tabs[ti]["sections"] = sections
            }
            doc["tabs"] = tabs
            let outData = try JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted])
            try outData.write(to: lp)

            let cm = try ManifestLoader.load(manifestDir: copyDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            XCTAssertEqual(cm.supportedControllerTypes, ["xbox", "nintendo"])
            XCTAssertTrue(cm.capabilityEnabled("controller_xbox"))
            XCTAssertTrue(cm.capabilityEnabled("controller_nintendo"))
            XCTAssertFalse(cm.capabilityEnabled("controller_playstation"))

            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let cs = try RuntimeSession(manifest: cm, dataDir: dataDir, gameDir: gameDir)
            let promptOpts = cs.resolveChoices(cm.controlsById["prompt_icons"]!).compactMap { $0.value as? String }
            XCTAssertEqual(promptOpts, ["auto", "xbox", "nintendo"])
            XCTAssertEqual(cs.getValue("controller_status") as? String, cm.uiStrings["ui.controller.detected_none"])
            XCTAssertTrue(cs.setDetectedController(connected: true, style: "nintendo", deviceName: "Switch Pro"))
            XCTAssertEqual(cs.getValue("controller_status") as? String, "Switch Pro")
            XCTAssertTrue(cs.setDetectedController(connected: true, style: "playstation", deviceName: "DualSense"))
            XCTAssertTrue((cs.getValue("controller_status") as? String ?? "").contains("not enabled"))

            let diag = try XCTUnwrap(cm.controlsById["controller_diagram"])
            let before = cs.resolveDiagramCallouts(diag)
            XCTAssertTrue((before["L2"] ?? "").contains("Aim"))
            XCTAssertTrue((before["LeftStick"] ?? "").contains("Move"))
            try cs.setValue("rebind_table", value: ["reload": ["keyboard": "R", "gamepad": "GamepadL2"]])
            XCTAssertTrue((cs.resolveDiagramCallouts(diag)["L2"] ?? "").contains("Reload"))
            _ = try cs.restoreTabDefaults("mouse_keyboard")
            XCTAssertTrue((cs.resolveDiagramCallouts(diag)["L2"] ?? "").contains("Aim"))
        }

        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Wireless Controller"), "playstation")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "wireless controller bt"), "playstation")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Wireless Controller (Xbox)"), "xbox")
        XCTAssertEqual(ControllerNavProcessor.detectControllerStyle(name: "Microsoft Wireless Controller"), "xbox")

        try withTempDir { td in
            let slotCopy = td.appendingPathComponent("slot_copy")
            try FileManager.default.copyItem(at: mockDcoteDir, to: slotCopy)
            let lp = slotCopy.appendingPathComponent("launcher.json")
            let sp = slotCopy.appendingPathComponent("strings.json")
            var sdoc = try JSONSerialization.jsonObject(with: Data(contentsOf: sp)) as! [String: Any]
            var sMap = sdoc["strings"] as! [String: Any]
            sMap["hint.touchpad"] = "Touchpad: {left} / {right}"
            sdoc["strings"] = sMap
            try JSONSerialization.data(withJSONObject: sdoc, options: [.prettyPrinted]).write(to: sp)

            var doc = try JSONSerialization.jsonObject(with: Data(contentsOf: lp)) as! [String: Any]
            var tabs = doc["tabs"] as! [[String: Any]]
            var t0Sections = tabs[0]["sections"] as! [[String: Any]]
            var t0Ctrls = t0Sections[0]["controls"] as! [[String: Any]]
            t0Ctrls.append([
                "id": "tp_mode", "use": "std.controls.controller_touchpad_mode", "default": "buttons",
                "bind": ["driver": "launcher_json", "key": "controller.tpMode"],
            ])
            t0Ctrls.append([
                "id": "tp_left", "use": "std.controls.controller_touchpad_left",
                "bind": ["driver": "launcher_json", "key": "controller.tpLeft"],
            ])
            t0Ctrls.append([
                "id": "tp_right", "use": "std.controls.controller_touchpad_right",
                "bind": ["driver": "launcher_json", "key": "controller.tpRight"],
            ])
            t0Sections[0]["controls"] = t0Ctrls
            tabs[0]["sections"] = t0Sections
            for ti in 0..<tabs.count {
                guard var sections = tabs[ti]["sections"] as? [[String: Any]] else { continue }
                for si in 0..<sections.count {
                    var controls = sections[si]["controls"] as! [[String: Any]]
                    for ci in 0..<controls.count {
                        if (controls[ci]["type"] as? String) == "controller_diagram" || (controls[ci]["use"] as? String) == "std.controls.controller_diagram" {
                            controls[ci]["slotControls"] = [
                                "GamepadL2": "tp_left",
                                "GamepadL3": "tp_right",
                                "GamepadSouth": "tp_left",
                                "GamepadDpadUp": "tp_right",
                            ]
                            controls[ci]["extraHints"] = [[
                                "templateKey": "hint.touchpad",
                                "layouts": ["playstation"],
                                "visibleWhen": ["setting": "tp_mode", "equals": "buttons"],
                                "vars": ["left": "tp_left", "right": "tp_right"],
                            ]]
                        }
                    }
                    sections[si]["controls"] = controls
                }
                tabs[ti]["sections"] = sections
            }
            doc["tabs"] = tabs
            try JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted]).write(to: lp)

            let sm = try ManifestLoader.load(manifestDir: slotCopy, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let dataDir = td.appendingPathComponent("sdata")
            let gameDir = td.appendingPathComponent("sgame")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let ss = try RuntimeSession(manifest: sm, dataDir: dataDir, gameDir: gameDir)
            let sdiag = try XCTUnwrap(sm.controlsById["controller_diagram"])
            let sc = ss.resolveDiagramCallouts(sdiag)
            XCTAssertEqual(sc["L2"], "Back / Share")
            XCTAssertTrue((sc["LeftStick"] ?? "").contains("Move") && (sc["LeftStick"] ?? "").contains("Start / Options"))
            XCTAssertTrue((sc["Face"] ?? "").contains("Back / Share"))
            XCTAssertTrue((sc["Dpad"] ?? "").contains("Start / Options"))
            XCTAssertEqual(ss.resolveDiagramExtraHints(sdiag, layout: "playstation"), ["Touchpad: Back / Share / Start / Options"])
            XCTAssertEqual(ss.resolveDiagramExtraHints(sdiag, layout: "xbox"), [])
            try ss.setValue("tp_mode", value: "cursor")
            XCTAssertEqual(ss.resolveDiagramExtraHints(sdiag, layout: "playstation"), [])
            try ss.setValue("tp_mode", value: "buttons")
            try ss.setValue("tp_left", value: "north")
            XCTAssertEqual(ss.resolveDiagramExtraHints(sdiag, layout: "playstation"), ["Touchpad: Y / Triangle / Start / Options"])
        }
    }

    func testWave1AuditRegressions() throws {
        // 1. InputNames leftshift/rightcontrol/leftalt aliases
        XCTAssertEqual(InputNames.toCanonical("LeftShift"), "ShiftLeft")
        XCTAssertEqual(InputNames.toCanonical("RightControl"), "ControlRight")
        XCTAssertEqual(InputNames.toCanonical("LeftAlt"), "AltLeft")

        // 2. parseLocalRooms sets isLan=true and falls back to protocolVersion
        let rooms = HostingIO.parseLocalRooms(
            [["code": "LN9", "hostIp": "192.168.1.9", "port": 27777, "players": 1, "maxPlayers": 4, "protocolVersion": 2]],
            protocolVersion: 2
        )
        XCTAssertEqual(rooms.count, 1)
        XCTAssertTrue(rooms[0].isLan)
        XCTAssertEqual(rooms[0].version, 2)
        XCTAssertTrue(rooms[0].isCompatible)

        // 3. Out-of-order LIST_END followed by late LOBBY packet
        let srvFd = socket(AF_INET, SOCK_DGRAM, 0)
        XCTAssertGreaterThanOrEqual(srvFd, 0)
        defer { close(srvFd) }
        var bindAddr = sockaddr_in()
        bindAddr.sin_family = sa_family_t(AF_INET)
        bindAddr.sin_port = 0
        bindAddr.sin_addr.s_addr = inet_addr("127.0.0.1")
        let bindRc = withUnsafePointer(to: &bindAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.bind(srvFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        XCTAssertEqual(bindRc, 0)
        var actualAddr = sockaddr_in()
        var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &actualAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                getsockname(srvFd, sa, &addrLen)
            }
        }
        let srvPort = Int(UInt16(bigEndian: actualAddr.sin_port))
        let done = DispatchSemaphore(value: 0)
        DispatchQueue.global().async {
            defer { done.signal() }
            var buf = [UInt8](repeating: 0, count: 1024)
            for _ in 0..<2 {
                var remote = sockaddr_in()
                var rlen = socklen_t(MemoryLayout<sockaddr_in>.size)
                let n = withUnsafeMutablePointer(to: &remote) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        recvfrom(srvFd, &buf, buf.count, 0, sa, &rlen)
                    }
                }
                if n <= 0 { break }
                let msg = String(decoding: buf[0..<n], as: UTF8.self)
                let sendStr: (String) -> Void = { s in
                    let bytes = Array(s.utf8)
                    _ = withUnsafePointer(to: &remote) { ptr in
                        ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                            sendto(srvFd, bytes, bytes.count, 0, sa, rlen)
                        }
                    }
                }
                if msg == "PSYRELAY1|LIST3|demo" {
                    sendStr("PSYRELAY1|LIST_CHALLENGE|99999-11111")
                } else if msg == "PSYRELAY1|LIST3|demo|99999-11111" {
                    sendStr("PSYRELAY1|LIST_END|1")
                    Thread.sleep(forTimeInterval: 0.02)
                    sendStr("PSYRELAY1|LOBBY|ORD1|198.51.100.5|27777|1|4|coop|10_AIR_FILLED_TUNNELS|Host|0|US|2|15")
                }
            }
        }
        let listRes = PsyNetClient.listLobbies(host: "127.0.0.1", port: srvPort, gameId: "demo", timeoutSeconds: 1.5, protocolVersion: 2)
        _ = done.wait(timeout: .now() + 2.0)
        XCTAssertTrue(listRes.ok)
        XCTAssertEqual(listRes.lobbies.map(\.code), ["ORD1"])
        XCTAssertEqual(listRes.lobbies.first?.level, "10_AIR_FILLED_TUNNELS")

        try withTempDir { td in
            // 4. IniDriver strips UTF-8 BOM
            let iniURL = td.appendingPathComponent("bom.ini")
            var bomBytes = Data([0xEF, 0xBB, 0xBF])
            bomBytes.append(Data("[Display]\nWidth=1280\n".utf8))
            try bomBytes.write(to: iniURL)
            let ini = try IniDriver(url: iniURL)
            XCTAssertEqual(ini.getRaw(section: "Display", key: "Width"), "1280")

            // 5. GOG installer picks descending (newest) setup exe
            let gogDir = td.appendingPathComponent("gog")
            try FileManager.default.createDirectory(at: gogDir, withIntermediateDirectories: true)
            try Data().write(to: gogDir.appendingPathComponent("setup_skyline_sample_1.0.exe"))
            try Data().write(to: gogDir.appendingPathComponent("setup_skyline_sample_2.0.exe"))
            try Data().write(to: gogDir.appendingPathComponent("setup_skyline_sample_2.0-1.bin"))
            let baseManifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let gogInfo = GameInstaller.inspectGogInstaller(at: gogDir, manifest: baseManifest)
            XCTAssertTrue(gogInfo.found)
            XCTAssertEqual(gogInfo.installerExe?.lastPathComponent, "setup_skyline_sample_2.0.exe")

            // 6. argTemplate shell splitting, short-secret leak check, and adapter rollback
            let copyDir = td.appendingPathComponent("demo_copy")
            try FileManager.default.copyItem(at: demoDir, to: copyDir)
            let lp = copyDir.appendingPathComponent("launcher.json")
            var doc = try JSONSerialization.jsonObject(with: Data(contentsOf: lp)) as! [String: Any]
            var tabs = doc["tabs"] as! [[String: Any]]
            var sections = tabs[0]["sections"] as! [[String: Any]]
            var controls = sections[0]["controls"] as! [[String: Any]]
            controls.append(["id": "w1_multi_arg", "type": "text", "titleKey": "tab.display", "default": "1280x720", "bind": ["driver": "launch_plan", "argTemplate": "--res {value} --about"]])
            controls.append(["id": "w1_short_secret", "type": "secret", "titleKey": "tab.display", "default": "", "bind": ["driver": "launch_plan", "env": "W1_PIN"]])
            controls.append(["id": "w1_adapter_json", "type": "text", "titleKey": "tab.display", "default": "orig", "bind": ["driver": "adapter", "storage": "launcher_json", "settingKey": "w1_adp"]])
            sections[0]["controls"] = controls
            tabs[0]["sections"] = sections
            doc["tabs"] = tabs
            try JSONSerialization.data(withJSONObject: doc).write(to: lp)

            let m2 = try ManifestLoader.load(manifestDir: copyDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let sess = try RuntimeSession(manifest: m2, dataDir: dataDir, gameDir: gameDir)
            try sess.setValue("w1_multi_arg", value: "1920x1080")
            try sess.setValue("w1_short_secret", value: "ab")
            let plan = try sess.assembleLaunchPlan(adapterRunner: nil)
            XCTAssertTrue(plan.args.contains("--res"))
            XCTAssertTrue(plan.args.contains("1920x1080"))
            XCTAssertTrue(plan.args.contains("--about"))

            try sess.setValue("w1_adapter_json", value: "before")
            let failing = try GameAdapterRunner(command: ["nonexistent_psylaunch_adapter_bin_xyz"], manifestDir: copyDir, platform: "macos", environment: "native")
            XCTAssertThrowsError(try sess.setValue("w1_adapter_json", value: "after", adapterRunner: failing))
            XCTAssertEqual(sess.getValue("w1_adapter_json") as? String, "before")
        }
    }

    func testPsyNetTerminalRepliesUdp() throws {
        let cases: [(String, String, String)] = [
            ("ROOM_CLOSED", "room_closed", "ui.psynet.room_closed"),
            ("INVALID_ROOM", "invalid_room", "ui.psynet.invalid_room"),
            ("BLOCKED_NAME", "blocked_name", "ui.psynet.blocked_name"),
        ]
        for (reply, expectedCode, expectedKey) in cases {
            for postChallenge in [false, true] {
                let srvFd = socket(AF_INET, SOCK_DGRAM, 0)
                XCTAssertGreaterThanOrEqual(srvFd, 0)
                defer { close(srvFd) }
                var bindAddr = sockaddr_in()
                bindAddr.sin_family = sa_family_t(AF_INET)
                bindAddr.sin_port = 0
                bindAddr.sin_addr.s_addr = inet_addr("127.0.0.1")
                let bindRc = withUnsafePointer(to: &bindAddr) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        Darwin.bind(srvFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                    }
                }
                XCTAssertEqual(bindRc, 0)
                var actualAddr = sockaddr_in()
                var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
                _ = withUnsafeMutablePointer(to: &actualAddr) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        getsockname(srvFd, sa, &addrLen)
                    }
                }
                let srvPort = Int(UInt16(bigEndian: actualAddr.sin_port))
                let done = DispatchSemaphore(value: 0)
                DispatchQueue.global().async {
                    defer { done.signal() }
                    var buf = [UInt8](repeating: 0, count: 1024)
                    for _ in 0..<(postChallenge ? 2 : 1) {
                        var remote = sockaddr_in()
                        var rlen = socklen_t(MemoryLayout<sockaddr_in>.size)
                        let n = withUnsafeMutablePointer(to: &remote) { ptr in
                            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                                recvfrom(srvFd, &buf, buf.count, 0, sa, &rlen)
                            }
                        }
                        if n <= 0 { break }
                        let msg = String(decoding: buf[0..<n], as: UTF8.self)
                        let sendStr: (String) -> Void = { s in
                            let bytes = Array(s.utf8)
                            _ = withUnsafePointer(to: &remote) { ptr in
                                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                                    sendto(srvFd, bytes, bytes.count, 0, sa, rlen)
                                }
                            }
                        }
                        if msg == "PSYRELAY1|LIST3|demo" {
                            if postChallenge {
                                sendStr("PSYRELAY1|LIST_CHALLENGE|22222-33333")
                            } else {
                                sendStr("PSYRELAY1|\(reply)")
                                break
                            }
                        } else if msg == "PSYRELAY1|LIST3|demo|22222-33333" {
                            sendStr("PSYRELAY1|\(reply)")
                            break
                        }
                    }
                }
                let res = PsyNetClient.listLobbies(host: "127.0.0.1", port: srvPort, gameId: "demo", timeoutSeconds: 1.5, protocolVersion: 2)
                _ = done.wait(timeout: .now() + 2.0)
                XCTAssertFalse(res.ok)
                XCTAssertEqual(res.errorCode, expectedCode)
                XCTAssertEqual(res.errorStringKey, expectedKey)
            }
        }
    }

    func testWave1PsyNetContractsAndSecretEnv() throws {
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let now = Date(timeIntervalSince1970: 1798779600)
        let nowUnix = 1798779600
        let ep = PsyNetEndpoint(host: "127.0.0.1", port: 27779, source: "default", isCustom: false)

        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            let sess = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            try sess.setHostingRoomName("Co-op Test")
            try sess.setHostingVisibility("anyone")
            try sess.setHostingPort(27780)
            try sess.setHostingSaveSlot("slot_2")

            guard let hostPayload = sess.buildLaunchSessionPayload(launchMode: "multiplayer_host", invite: nil, endpoint: ep, now: now) else {
                return XCTFail("hostPayload nil")
            }
            let hostRoom = hostPayload["room"] as? [String: Any]
            XCTAssertEqual(hostRoom?["public"] as? Bool, true)
            XCTAssertEqual(hostPayload["createdAtUnix"] as? Int, nowUnix)
            XCTAssertEqual(hostPayload["ttlSeconds"] as? Int, Int(PsyNetFiles.sessionTtlSeconds))
            let hdoc = hostPayload["hosting"] as? [String: Any]
            XCTAssertEqual(hdoc?["visibility"] as? String, "anyone")
            XCTAssertEqual(hdoc?["port"] as? Int, 27780)
            XCTAssertEqual(hdoc?["saveSlot"] as? String, "slot_2")
            XCTAssertNotNil(PsyNetFiles.validateSession(hostPayload, maxAgeSeconds: 300, now: now))

            for vis in ["friends", "local"] {
                try sess.setHostingVisibility(vis)
                let vp = sess.buildLaunchSessionPayload(launchMode: "multiplayer_host", invite: nil, endpoint: ep, now: now)
                XCTAssertEqual((vp?["room"] as? [String: Any])?["public"] as? Bool, false)
            }

            guard let menuPayload = sess.buildLaunchSessionPayload(launchMode: "multiplayer_menu", invite: nil, endpoint: ep, now: now) else {
                return XCTFail("menuPayload nil")
            }
            XCTAssertEqual(menuPayload["role"] as? String, "menu")
            XCTAssertNil(menuPayload["server"])
            XCTAssertNil(menuPayload["room"])
            XCTAssertNotNil(PsyNetFiles.validateSession(menuPayload, maxAgeSeconds: 300, now: now))

            guard let norm = PsyNetFiles.validateStatus([
                "schemaVersion": 1,
                "game_id": "skyline_demo",
                "state": "connected",
                "room_code": "ROOM9",
                "players": 0,
                "max_players": 0,
                "error_code": "",
                "updated_at_unix": nowUnix
            ], maxAgeSeconds: 60, now: now) else {
                return XCTFail("snake_case status should validate")
            }
            XCTAssertEqual(norm["gameId"] as? String, "skyline_demo")
            XCTAssertEqual(norm["roomCode"] as? String, "ROOM9")
            XCTAssertEqual(JsonValues.asInt(norm["maxPlayers"]), 0)
            XCTAssertEqual(JsonValues.asInt(norm["updatedAtUnix"]), nowUnix)

            XCTAssertNil(PsyNetFiles.validateStatus(["schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": -1, "updatedAtUnix": nowUnix], now: now))
            XCTAssertNil(PsyNetFiles.validateStatus(["schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": 0, "updated_at_unix": nowUnix - 120], maxAgeSeconds: 60, now: now))
            XCTAssertNil(PsyNetFiles.validateStatus(["schemaVersion": 1, "state": "connected", "players": 0, "maxPlayers": 0, "token": "x", "updatedAtUnix": nowUnix], now: now))

            let ui = manifest.uiStrings
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "connecting"], uiStrings: ui).contains("Connecting"))
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "hosting", "roomCode": "ABCD", "players": 1, "maxPlayers": 4], uiStrings: ui).contains("ABCD"))
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "in_room", "roomCode": "ABCD", "players": 2, "maxPlayers": 4], uiStrings: ui).contains("ABCD"))
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "connected", "players": 2, "maxPlayers": 4], uiStrings: ui).contains("2/4"))
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "error", "errorCode": "timeout"], uiStrings: ui).contains("timeout"))
            XCTAssertTrue(PsyNetFiles.formatStatus(["state": "failed"], uiStrings: ui).contains("failed"))
            XCTAssertEqual(PsyNetFiles.formatStatus(["state": "idle"], uiStrings: ui), "")
            XCTAssertEqual(PsyNetFiles.formatStatus(["state": "disconnected"], uiStrings: ui), "")
            XCTAssertEqual(PsyNetFiles.formatStatus(nil, uiStrings: ui), "")

            try sess.setValue("access_token", value: "top-secret-wave1")
            let secScript = td.appendingPathComponent("sec_env.py")
            try """
            import json, sys
            req = json.loads(sys.stdin.read())
            s = req['payload']['secrets']['access_token']
            print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'secretEnv': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))
            """.write(to: secScript, atomically: true, encoding: .utf8)
            let secRunner = try GameAdapterRunner(command: ["python3", secScript.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 10000)
            let plan = try sess.assembleLaunchPlan(adapterRunner: secRunner)
            XCTAssertEqual(plan.secretEnv["GAME_TOKEN"], "top-secret-wave1")
            XCTAssertNil(plan.env["GAME_TOKEN"])

            let leakScript = td.appendingPathComponent("leak_env.py")
            try """
            import json, sys
            req = json.loads(sys.stdin.read())
            s = req['payload']['secrets']['access_token']
            print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))
            """.write(to: leakScript, atomically: true, encoding: .utf8)
            let leakRunner = try GameAdapterRunner(command: ["python3", leakScript.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 10000)
            XCTAssertThrowsError(try sess.assembleLaunchPlan(adapterRunner: leakRunner))
        }
    }

    func testJoinBrowserAndPrepCompletion() throws {
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            let gameDir = td.appendingPathComponent("game")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: gameDir, withIntermediateDirectories: true)
            try Data([1]).write(to: gameDir.appendingPathComponent("skyline_data.pak"))

            let caps: [String: Any] = [
                "multiplayer": [
                    "enabled": true,
                    "serverEnvVar": "TEST_PSYNET_ENV",
                    "serverListUrl": "https://example.invalid/psynet.txt",
                    "defaultServer": "127.0.0.1:27779"
                ]
            ]
            let psynetFile = dataDir.appendingPathComponent("psynet.txt")
            try "203.0.113.10:27781\n".write(to: psynetFile, atomically: true, encoding: .utf8)
            let epEnv = PsyNetClient.discoverServer(
                capabilities: caps,
                dataDir: dataDir,
                env: ["TEST_PSYNET_ENV": "198.51.100.1:27780"],
                fetchUrl: { _ in "203.0.113.20:27782" },
                serverOverride: "198.51.100.2:27783"
            )
            XCTAssertEqual(epEnv?.host, "198.51.100.1")
            XCTAssertEqual(epEnv?.port, 27780)
            XCTAssertEqual(epEnv?.source, "env")
            let epOv = PsyNetClient.discoverServer(
                capabilities: caps,
                dataDir: dataDir,
                env: [:],
                fetchUrl: { _ in "203.0.113.20:27782" },
                serverOverride: "198.51.100.2:27783"
            )
            XCTAssertEqual(epOv?.host, "198.51.100.2")
            XCTAssertEqual(epOv?.port, 27783)
            XCTAssertEqual(epOv?.source, "override")
            XCTAssertEqual(epOv?.isCustom, true)
            let epFile = PsyNetClient.discoverServer(
                capabilities: caps,
                dataDir: dataDir,
                env: [:],
                fetchUrl: { _ in "203.0.113.20:27782" },
                serverOverride: "bad server"
            )
            XCTAssertEqual(epFile?.host, "203.0.113.10")
            XCTAssertEqual(epFile?.port, 27781)
            XCTAssertEqual(epFile?.source, "file")
            try FileManager.default.removeItem(at: psynetFile)
            let epUrl = PsyNetClient.discoverServer(capabilities: caps, dataDir: dataDir, env: [:], fetchUrl: { _ in "203.0.113.20:27782" })
            XCTAssertEqual(epUrl?.host, "203.0.113.20")
            XCTAssertEqual(epUrl?.source, "url")
            let epDef = PsyNetClient.discoverServer(capabilities: caps, dataDir: dataDir, env: [:], fetchUrl: { _ in nil })
            XCTAssertEqual(epDef?.host, "127.0.0.1")
            XCTAssertEqual(epDef?.source, "default")

            let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let sess = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            XCTAssertEqual(sess.getPsyNetServerOverride(), "")
            XCTAssertTrue(try sess.setPsyNetServerOverride("198.51.100.7:27780", save: true))
            XCTAssertEqual(sess.getPsyNetServerOverride(), "198.51.100.7:27780")
            XCTAssertFalse(try sess.setPsyNetServerOverride("bad server", save: true))
            XCTAssertEqual(sess.getPsyNetServerOverride(), "198.51.100.7:27780")
            let reloaded = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
            XCTAssertEqual(reloaded.getPsyNetServerOverride(), "198.51.100.7:27780")
            let sessPayload = reloaded.buildLaunchSessionPayload(launchMode: "multiplayer_host")
            let srvDict = sessPayload?["server"] as? [String: Any]
            XCTAssertEqual(srvDict?["host"] as? String, "198.51.100.7")
            XCTAssertEqual(JsonValues.asInt(srvDict?["port"]), 27780)
            XCTAssertTrue(try reloaded.setPsyNetServerOverride("[::1]:27779", save: true))
            XCTAssertEqual(reloaded.getPsyNetServerOverride(), "[::1]:27779")
            XCTAssertTrue(try reloaded.setPsyNetServerOverride("", save: true))
            XCTAssertEqual(reloaded.getPsyNetServerOverride(), "")

            let samples = HostingIO.sampleBrowserLobbies(protocolVersion: 1)
            XCTAssertEqual(samples.count, 2)
            XCTAssertEqual(HostingIO.filterBrowserLobbies(samples, mode: "all").count, 2)
            let onlineOnly = HostingIO.filterBrowserLobbies(samples, mode: "online")
            XCTAssertEqual(onlineOnly.count, 1)
            XCTAssertEqual(onlineOnly.first?.isLan, false)
            let localOnly = HostingIO.filterBrowserLobbies(samples, mode: "local")
            XCTAssertEqual(localOnly.count, 1)
            XCTAssertEqual(localOnly.first?.isLan, true)

            let mockDcoteDir = repoRoot.appendingPathComponent("tests/fixtures/mock-dcote")
            let dcManifest = try ManifestLoader.load(manifestDir: mockDcoteDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let dcData = td.appendingPathComponent("dc_data")
            let dcGame = td.appendingPathComponent("dc_game")
            try FileManager.default.createDirectory(at: dcData, withIntermediateDirectories: true)
            try FileManager.default.createDirectory(at: dcGame, withIntermediateDirectories: true)
            let dcSess = try RuntimeSession(manifest: dcManifest, dataDir: dcData, gameDir: dcGame)
            _ = try dcSess.setPsyNetServerOverride("198.51.100.9:27788", save: true)
            let tree = UITreeBuilder.buildUITree(session: dcSess)
            let pages = (tree["tabs"] as? [[String: Any]]) ?? []
            let joinPage = try XCTUnwrap(pages.first(where: { ($0["id"] as? String) == "multiplayer_join" }))
            var ctrls: [String: [String: Any]] = [:]
            for sec in (joinPage["sections"] as? [[String: Any]]) ?? [] {
                for c in (sec["controls"] as? [[String: Any]]) ?? [] {
                    if let cid = c["id"] as? String { ctrls[cid] = c }
                }
            }
            XCTAssertEqual(ctrls["browser_filter"]?["type"] as? String, "segmented")
            XCTAssertEqual((ctrls["browser_filter"]?["choices"] as? [[String: Any]])?.count, 3)
            XCTAssertEqual(ctrls["browser_server"]?["type"] as? String, "text")
            XCTAssertEqual(ctrls["browser_server"]?["value"] as? String, "198.51.100.9:27788")

            XCTAssertTrue(manifest.preparationSupportsCancel())
            XCTAssertTrue(manifest.preparationSupportsHide())
            let customDir = td.appendingPathComponent("custom_manifest")
            try FileManager.default.copyItem(at: demoDir, to: customDir)
            let lp = customDir.appendingPathComponent("launcher.json")
            var doc = try JSONSerialization.jsonObject(with: Data(contentsOf: lp)) as! [String: Any]
            var mCaps = doc["capabilities"] as! [String: Any]
            mCaps["installer"] = ["enabled": true, "supportsCancel": false, "supportsHide": false]
            mCaps["recomp"] = ["enabled": true, "supportsCancel": true, "supportsHide": false]
            doc["capabilities"] = mCaps
            try JSONSerialization.data(withJSONObject: doc, options: [.prettyPrinted]).write(to: lp)
            let cm = try ManifestLoader.load(manifestDir: customDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            XCTAssertFalse(cm.preparationSupportsCancel(actionId: "prepare_install"))
            XCTAssertFalse(cm.preparationSupportsHide(actionId: "prepare_install"))
            XCTAssertTrue(cm.preparationSupportsCancel(actionId: "prepare_recomp"))
            XCTAssertFalse(cm.preparationSupportsHide(actionId: "prepare_recomp"))

            let stub = td.appendingPathComponent("prep_nocancel.py")
            try """
            import json, sys, time
            sys.stdin.read()
            print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'message': 'half', 'step': 'Step'}), flush=True)
            time.sleep(0.15)
            print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'message': 'Done'}}), flush=True)
            """.write(to: stub, atomically: true, encoding: .utf8)
            let coord = PreparationCoordinator(dataDir: dataDir, gameDir: gameDir, allowCancel: false)
            DispatchQueue.global().asyncAfter(deadline: .now() + 0.05) { coord.cancel() }
            let runner = try GameAdapterRunner(command: ["python3", stub.path], manifestDir: td, platform: "macos", environment: "native", timeoutMs: 10000)
            let prepRes = coord.run(runner: runner)
            XCTAssertTrue(prepRes.ok)
            XCTAssertFalse(prepRes.canceled)

            let validDir = td.appendingPathComponent("installed_valid")
            try FileManager.default.createDirectory(at: validDir, withIntermediateDirectories: true)
            try Data([1]).write(to: validDir.appendingPathComponent("skyline_data.pak"))
            let badDir = td.appendingPathComponent("installed_bad")
            try FileManager.default.createDirectory(at: badDir, withIntermediateDirectories: true)
            let cOk = PreparationCoordinator.resolveCompletion(
                PreparationResult(ok: true, canceled: false, errorMessage: "", result: ["gameDir": validDir.path, "message": "  Ready!  ", "refreshSettings": true], logText: ""),
                manifest: manifest
            )
            XCTAssertNotNil(cOk.validatedGameDir)
            XCTAssertFalse(cOk.invalidGameDir)
            XCTAssertEqual(cOk.message, "Ready!")
            XCTAssertTrue(cOk.refreshSettings)
            let cFb = PreparationCoordinator.resolveCompletion(
                PreparationResult(ok: true, canceled: false, errorMessage: "", result: ["installedGameDir": validDir.path], logText: ""),
                manifest: manifest
            )
            XCTAssertNotNil(cFb.validatedGameDir)
            let cBad = PreparationCoordinator.resolveCompletion(
                PreparationResult(ok: true, canceled: false, errorMessage: "", result: ["gameDir": badDir.path], logText: ""),
                manifest: manifest
            )
            XCTAssertNil(cBad.validatedGameDir)
            XCTAssertTrue(cBad.invalidGameDir)
            let cCtrl = PreparationCoordinator.resolveCompletion(
                PreparationResult(ok: true, canceled: false, errorMessage: "", result: ["gameDir": validDir.path + "\n"], logText: ""),
                manifest: manifest
            )
            XCTAssertNil(cCtrl.validatedGameDir)
            XCTAssertTrue(cCtrl.invalidGameDir)
            let cWs = PreparationCoordinator.resolveCompletion(
                PreparationResult(ok: true, canceled: false, errorMessage: "", result: ["gameDir": "   "], logText: ""),
                manifest: manifest
            )
            XCTAssertNil(cWs.validatedGameDir)
            XCTAssertTrue(cWs.invalidGameDir)
        }
    }

    func testLoggingPrereleaseAndGitHubAuth() throws {
        let root = repoRoot
        let demoDir = root.appendingPathComponent("demo-game")
        let stdPath = root.appendingPathComponent("core/std_controls.json")
        try withTempDir { td in
            let dataDir = td.appendingPathComponent("data")
            try FileManager.default.createDirectory(at: dataDir, withIntermediateDirectories: true)

            let logger = LauncherLogger(dataDir: dataDir, extraSecrets: ["ghp_supersecret123"], maxBytes: 1024)
            for idx in 0..<25 {
                logger.info("tick \(idx): " + String(repeating: "x", count: 60))
            }
            logger.info("startup token=ghp_supersecret123")
            XCTAssertTrue(FileManager.default.fileExists(atPath: dataDir.appendingPathComponent("launcher.log").path))
            XCTAssertTrue(FileManager.default.fileExists(atPath: dataDir.appendingPathComponent("launcher.log.1").path))
            let combined = (try String(contentsOf: dataDir.appendingPathComponent("launcher.log"), encoding: .utf8))
                + (try String(contentsOf: dataDir.appendingPathComponent("launcher.log.1"), encoding: .utf8))
            XCTAssertFalse(combined.contains("ghp_supersecret123"))
            XCTAssertTrue(combined.contains("startup "))

            logger.logCrash(context: "unhandled", detail: "boom ghp_supersecret123")
            let crashText = try String(contentsOf: dataDir.appendingPathComponent("crash.log"), encoding: .utf8)
            XCTAssertTrue(crashText.contains("unhandled"))
            XCTAssertFalse(crashText.contains("ghp_supersecret123"))

            let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdPath)
            let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: td.appendingPathComponent("game"))
            let report = ProblemReportGenerator.generate(
                manifest: manifest,
                dataDir: dataDir,
                gameDir: td.appendingPathComponent("game"),
                editionStatus: "supported",
                editionLabel: "Supported",
                settings: session.allSettingsSnapshot(includeSecrets: false)
            )
            XCTAssertTrue(report.contains("launcher.log"))
            XCTAssertTrue(report.contains("crash.log"))
            XCTAssertFalse(report.contains("ghp_supersecret123"))

            XCTAssertEqual(LauncherState.defaultUpdateChannel(productVersion: "0.1.0-alpha.1"), "prerelease")
            XCTAssertEqual(LauncherState.defaultUpdateChannel(productVersion: "0.2.0-beta.2"), "prerelease")
            XCTAssertEqual(LauncherState.defaultUpdateChannel(productVersion: "1.0.0-rc.1"), "prerelease")
            XCTAssertEqual(LauncherState.defaultUpdateChannel(productVersion: "1.0.0"), "stable")

            let preDir = td.appendingPathComponent("pre_manifest")
            try FileManager.default.copyItem(at: demoDir, to: preDir)
            let mPath = preDir.appendingPathComponent("launcher.json")
            var mObj = (try JSONSerialization.jsonObject(with: Data(contentsOf: mPath))) as! [String: Any]
            var prod = mObj["product"] as! [String: Any]
            prod["version"] = "0.1.0-alpha.1"
            mObj["product"] = prod
            if var tabs = mObj["tabs"] as? [[String: Any]] {
                for i in tabs.indices {
                    if (tabs[i]["id"] as? String) == "launcher" {
                        tabs[i]["restoreDefaults"] = true
                    }
                }
                mObj["tabs"] = tabs
            }
            try JSONSerialization.data(withJSONObject: mObj, options: [.prettyPrinted]).write(to: mPath)
            let preManifest = try ManifestLoader.load(manifestDir: preDir, platform: "macos", environment: "native", stdCatalogURL: stdPath)
            let preData = td.appendingPathComponent("pre_data")
            let preSession = try RuntimeSession(manifest: preManifest, dataDir: preData, gameDir: td.appendingPathComponent("pre_game"))
            XCTAssertEqual(preSession.launcherState.updateChannel, "prerelease")
            try preSession.setValue("update_channel", value: "stable")
            let reloaded = try RuntimeSession(manifest: preManifest, dataDir: preData, gameDir: td.appendingPathComponent("pre_game"))
            XCTAssertEqual(reloaded.launcherState.updateChannel, "stable")
            try reloaded.restoreTabDefaults("launcher")
            XCTAssertEqual(reloaded.launcherState.updateChannel, "prerelease")

            XCTAssertTrue(SelfUpdater.isGitHubAPIURL("https://api.github.com/repos/a/b/releases"))
            XCTAssertFalse(SelfUpdater.isGitHubAPIURL("https://api.github.com:8443/repos/a/b/releases"))
            XCTAssertFalse(SelfUpdater.isGitHubAPIURL("https://objects.githubusercontent.com/file"))
            XCTAssertEqual(
                SelfUpdater.resolveGitHubToken(env: ["PSYLAUNCH_GITHUB_TOKEN": "tok_psy", "GH_TOKEN": "tok_gh"], ghTokenRunner: { "tok_cli" }),
                "tok_psy"
            )
            XCTAssertEqual(
                SelfUpdater.resolveGitHubToken(env: ["GITHUB_TOKEN": "tok_ghb"], ghTokenRunner: { "tok_cli" }),
                "tok_ghb"
            )
            XCTAssertEqual(SelfUpdater.resolveGitHubToken(env: [:], ghTokenRunner: { "tok_cli" }), "tok_cli")
            XCTAssertNil(SelfUpdater.resolveGitHubToken(env: [:], ghTokenRunner: { nil }))

            var capturedHeaders: [String: String] = [:]
            _ = try SelfUpdater.checkForUpdates(
                repository: "coreydwillis/Psylaunch",
                currentTag: "v0.1.0",
                fetcher: { url, headers in
                    capturedHeaders = headers
                    return (Data("[]".utf8), url)
                },
                env: ["GH_TOKEN": "tok_test"]
            )
            XCTAssertEqual(capturedHeaders["Authorization"], "Bearer tok_test")

            let payload = Data("hello".utf8)
            var dlHeaders: [String: String] = [:]
            let sha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824"
            _ = try SelfUpdater.verifyAndDownloadAsset(
                update: ReleaseUpdate(tag: "v0.2.0", title: "0.2.0", notes: "", htmlURL: "https://github.com/coreydwillis/Psylaunch/releases/tag/v0.2.0", prerelease: false, assets: []),
                asset: ReleaseAsset(name: "app.bin", url: "https://objects.githubusercontent.com/a/app.bin", sha256: sha),
                destURL: td.appendingPathComponent("dl.bin"),
                fetcher: { url, headers in
                    dlHeaders = headers
                    return (payload, url)
                }
            )
            XCTAssertNil(dlHeaders["Authorization"])
        }
    }

    func testStreamingUpdaterWatchdogAndBundleVerify() throws {
        let fm = FileManager.default
        let td = fm.temporaryDirectory.appendingPathComponent("psylaunch-upd-stream-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: td, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: td) }

        // 1. LauncherState persistence for dismissed tag, ETag, and rate limit
        let state = LauncherState(dataDir: td)
        state.setDismissedUpdateTag("v9.9.9")
        state.setUpdateEtag("W/\"etag-123\"")
        let futureISO = ISO8601DateFormatter().string(from: Date().addingTimeInterval(600))
        state.setUpdateRateLimitResetUtc(futureISO)
        XCTAssertTrue(state.isUpdateRateLimited())
        let reloadedState = LauncherState(dataDir: td)
        XCTAssertEqual(reloadedState.dismissedUpdateTag, "v9.9.9")
        XCTAssertEqual(reloadedState.updateEtag, "W/\"etag-123\"")
        XCTAssertEqual(reloadedState.updateRateLimitResetUtc, futureISO)

        // 2. Streaming download progress, cancel, maxBytes, and size mismatch
        let payload = Data(repeating: 0x41, count: 150_000)
        let sha = "12a6c9cc4fc2d2219e8474c24598d840560d4f9200e0f5d424028492e792fb8d"
        // Compute exact SHA-256 via verify mismatch or test asset helper:
        // Verify maxBytes rejection
        let rel = ReleaseUpdate(tag: "v0.2.0", title: "0.2.0", notes: "", htmlURL: "https://github.com/coreydwillis/Psylaunch/releases/tag/v0.2.0", prerelease: false, assets: [])
        let overAsset = ReleaseAsset(name: "app.dmg", url: "https://objects.githubusercontent.com/a/app.dmg", sha256: sha, size: 1024)
        XCTAssertThrowsError(try SelfUpdater.verifyAndDownloadAsset(
            update: rel,
            asset: overAsset,
            destURL: td.appendingPathComponent("over.dmg"),
            maxBytes: 100,
            fetcher: { u, _ in (Data(count: 1024), u) }
        ))
        // Cancel mid-stream removes partial file
        let cancelToken = UpdateCancelToken()
        let cancelDest = td.appendingPathComponent("cancel.dmg")
        var progressCalls = 0
        XCTAssertThrowsError(try SelfUpdater.streamTrustedFile(
            url: overAsset.url,
            destURL: cancelDest,
            expectedSize: Int64(payload.count),
            maxBytes: 1_000_000,
            cancelToken: cancelToken,
            onProgress: { _, _ in
                progressCalls += 1
                cancelToken.cancel()
            },
            fetcher: { u, _ in (payload, u) }
        )) { err in
            XCTAssertTrue(err is UpdateCanceledError)
        }
        XCTAssertGreaterThanOrEqual(progressCalls, 1)
        XCTAssertFalse(fm.fileExists(atPath: cancelDest.path))

        // Size mismatch rejected
        XCTAssertThrowsError(try SelfUpdater.streamTrustedFile(
            url: overAsset.url,
            destURL: td.appendingPathComponent("mismatch.dmg"),
            expectedSize: 10,
            maxBytes: 1_000_000,
            fetcher: { u, _ in (Data(repeating: 0x42, count: 20), u) }
        ))

        // Streaming happy path
        let smallPayload = Data("hello".utf8)
        let helloSha = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824"
        let smallAsset = ReleaseAsset(name: "app.dmg", url: "https://objects.githubusercontent.com/a/app.dmg", sha256: helloSha, size: Int64(smallPayload.count))
        var sawComplete = false
        let actualSha = try SelfUpdater.verifyAndDownloadAsset(
            update: rel,
            asset: smallAsset,
            destURL: td.appendingPathComponent("ok.dmg"),
            onProgress: { w, t in if w == t && t == Int64(smallPayload.count) { sawComplete = true } },
            fetcher: { u, _ in (smallPayload, u) }
        )
        XCTAssertEqual(actualSha, helloSha)
        XCTAssertTrue(sawComplete)

        // 3. checkForUpdatesDetailed: 200 caches repo-scoped JSON, 304 reuses cache, 429 backs off
        let cacheURL = td.appendingPathComponent("updates/releases-cache.json")
        let relJson = #"[{"tag_name":"v2.0.0","name":"Release 2","body":"notes","html_url":"https://github.com/coreydwillis/Psylaunch/releases/tag/v2.0.0","draft":false,"prerelease":false,"assets":[{"name":"Psylaunch-macos-arm64.dmg","browser_download_url":"https://objects.githubusercontent.com/a/p.dmg","size":5,"digest":"sha256:2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824"}]}]"#
        let nowFixed = Date(timeIntervalSince1970: 1_800_000_000)
        let res200 = try SelfUpdater.checkForUpdatesDetailed(
            repository: "coreydwillis/Psylaunch",
            currentTag: "v0.1.0",
            cacheURL: cacheURL,
            nowUTC: nowFixed,
            fetcher: { u, _ in
                HttpFetchResult(statusCode: 200, data: Data(relJson.utf8), finalURL: u, headers: ["ETag": "\"e1\""])
            }
        )
        XCTAssertEqual(res200.update?.tag, "v2.0.0")
        XCTAssertEqual(res200.etag, "\"e1\"")
        XCTAssertEqual(res200.update?.assets.first?.size, 5)

        var sawIfNoneMatch: String? = nil
        let res304 = try SelfUpdater.checkForUpdatesDetailed(
            repository: "coreydwillis/Psylaunch",
            currentTag: "v0.1.0",
            etag: "\"e1\"",
            cacheURL: cacheURL,
            nowUTC: nowFixed,
            fetcher: { u, h in
                sawIfNoneMatch = h["If-None-Match"]
                return HttpFetchResult(statusCode: 304, data: Data(), finalURL: u, headers: ["ETag": "\"e1\""], notModified: true)
            }
        )
        XCTAssertEqual(sawIfNoneMatch, "\"e1\"")
        XCTAssertTrue(res304.notModified)
        XCTAssertEqual(res304.update?.tag, "v2.0.0")

        // Mismatched repo does not send If-None-Match
        var otherIfNoneMatch: String? = "unexpected"
        _ = try SelfUpdater.checkForUpdatesDetailed(
            repository: "other/repo",
            currentTag: "v0.1.0",
            etag: "\"e1\"",
            cacheURL: cacheURL,
            nowUTC: nowFixed,
            fetcher: { u, h in
                otherIfNoneMatch = h["If-None-Match"]
                return HttpFetchResult(statusCode: 200, data: Data("[]".utf8), finalURL: u, headers: [:])
            }
        )
        XCTAssertNil(otherIfNoneMatch)

        let res429 = try SelfUpdater.checkForUpdatesDetailed(
            repository: "coreydwillis/Psylaunch",
            currentTag: "v0.1.0",
            nowUTC: nowFixed,
            fetcher: { u, _ in
                HttpFetchResult(statusCode: 429, data: Data(), finalURL: u, headers: ["Retry-After": "120"])
            }
        )
        XCTAssertTrue(res429.rateLimited)
        XCTAssertEqual(res429.retryAfterSec, 120)
        XCTAssertFalse(res429.rateLimitResetUTC.isEmpty)

        // Short-circuit while rate-limited without hitting fetcher
        let resSkipped = try SelfUpdater.checkForUpdatesDetailed(
            repository: "coreydwillis/Psylaunch",
            currentTag: "v0.1.0",
            rateLimitResetUTC: res429.rateLimitResetUTC,
            nowUTC: nowFixed,
            fetcher: { _, _ in
                XCTFail("Should not call fetcher while rate-limited")
                return HttpFetchResult(statusCode: 200, data: Data("[]".utf8), finalURL: "https://api.github.com/repos/a/b/releases")
            }
        )
        XCTAssertTrue(resSkipped.rateLimited)

        // 4. verifyStagedAppBundle + clearQuarantine + atomicSwap
        let appV1 = td.appendingPathComponent("Test.app", isDirectory: true)
        let appV2 = td.appendingPathComponent("TestV2.app", isDirectory: true)
        let bakApp = td.appendingPathComponent(".Test.app.bak", isDirectory: true)
        try fm.createDirectory(at: appV1.appendingPathComponent("Contents"), withIntermediateDirectories: true)
        try fm.createDirectory(at: appV2.appendingPathComponent("Contents"), withIntermediateDirectories: true)
        let plist1: [String: Any] = ["CFBundleIdentifier": "io.test.app", "CFBundleShortVersionString": "1.0.0"]
        let plist2: [String: Any] = ["CFBundleIdentifier": "io.test.app", "CFBundleShortVersionString": "2.0.0"]
        try PropertyListSerialization.data(fromPropertyList: plist1, format: .xml, options: 0).write(to: appV1.appendingPathComponent("Contents/Info.plist"))
        try PropertyListSerialization.data(fromPropertyList: plist2, format: .xml, options: 0).write(to: appV2.appendingPathComponent("Contents/Info.plist"))

        try SelfUpdater.verifyStagedAppBundle(stagedAppURL: appV2, expectedBundleId: "io.test.app", expectedVersion: "v2.0.0", codesignRunner: { _ in (0, "") })
        XCTAssertThrowsError(try SelfUpdater.verifyStagedAppBundle(stagedAppURL: appV2, expectedBundleId: "io.wrong.app", expectedVersion: "2.0.0", codesignRunner: { _ in (0, "") }))
        XCTAssertThrowsError(try SelfUpdater.verifyStagedAppBundle(stagedAppURL: appV2, expectedBundleId: "io.test.app", expectedVersion: "3.0.0", codesignRunner: { _ in (0, "") }))
        XCTAssertThrowsError(try SelfUpdater.verifyStagedAppBundle(stagedAppURL: appV2, expectedBundleId: "io.test.app", expectedVersion: "2.0.0", codesignRunner: { _ in (1, "bad sig") }))

        try SelfUpdater.atomicSwap(newURL: appV2, targetURL: appV1, backupURL: bakApp)
        let swappedData = try Data(contentsOf: appV1.appendingPathComponent("Contents/Info.plist"))
        let swappedPlist = try XCTUnwrap(PropertyListSerialization.propertyList(from: swappedData, options: [], format: nil) as? [String: Any])
        XCTAssertEqual(swappedPlist["CFBundleShortVersionString"] as? String, "2.0.0")
        XCTAssertTrue(fm.fileExists(atPath: bakApp.path))

        // 5. Watchdog relaunch positional args, confirmWatchdogStarted, and takeFailedUpdateNote
        let tx = UpdateTransactionManager(dataDir: td.appendingPathComponent("txdata"))
        var capturedSh: URL? = nil
        var capturedArgs: [String] = []
        let startedURL = try tx.launchWatchdogRelaunch(
            pid: 99999,
            appURL: appV1,
            backupURL: bakApp,
            oldVersion: "v1.0.0",
            waitSeconds: 5,
            launchArgs: ["--data-dir", "/tmp/custom"],
            launcher: { sh, args in
                capturedSh = sh
                capturedArgs = args
            }
        )
        XCTAssertEqual(capturedSh?.path, "/bin/sh")
        XCTAssertEqual(capturedArgs.first, "-c")
        XCTAssertTrue(capturedArgs.contains(startedURL.path))
        XCTAssertTrue(capturedArgs.contains(tx.stateURL.path))
        XCTAssertEqual(Array(capturedArgs.suffix(2)), ["--data-dir", "/tmp/custom"])
        XCTAssertFalse(capturedArgs[1].contains(appV1.path))

        // Reject path outside updates dir and confirm valid marker
        XCTAssertFalse(tx.confirmWatchdogStarted(env: [SelfUpdater.watchdogStartedEnv: td.appendingPathComponent("watchdog-started-evil").path]))
        let symlinkPath = tx.dataDir.appendingPathComponent("updates/watchdog-started-sym")
        try fm.createDirectory(at: symlinkPath.deletingLastPathComponent(), withIntermediateDirectories: true)
        try fm.createSymbolicLink(at: symlinkPath, withDestinationURL: td.appendingPathComponent("target"))
        XCTAssertFalse(tx.confirmWatchdogStarted(env: [SelfUpdater.watchdogStartedEnv: symlinkPath.path]))
        try tx.recordPendingBootVerify(version: "v2.0.0", installPath: appV1, backupPath: bakApp, maxBootAttempts: 2)
        XCTAssertTrue(tx.confirmWatchdogStarted(env: [SelfUpdater.watchdogStartedEnv: startedURL.path]))
        XCTAssertTrue(fm.fileExists(atPath: startedURL.path))
        XCTAssertEqual(tx.onStartupCheck(), "none")

        try tx.recordPendingBootVerify(version: "v2.0.0", installPath: appV1, backupPath: bakApp, maxBootAttempts: 2)
        try fm.createDirectory(at: tx.failedNoteURL.deletingLastPathComponent(), withIntermediateDirectories: true)
        try "v1.0.0".write(to: tx.failedNoteURL, atomically: true, encoding: .utf8)
        XCTAssertEqual(tx.takeFailedUpdateNote(), "v1.0.0")
        XCTAssertEqual(tx.onStartupCheck(), "none")
        XCTAssertNil(tx.takeFailedUpdateNote())

        // 6. Safe asset filename validation and initial non-API Authorization stripping
        let updatesDir = td.appendingPathComponent("safe_updates", isDirectory: true)
        XCTAssertFalse(SelfUpdater.isSafeAssetName("../escape.dmg"))
        XCTAssertFalse(SelfUpdater.isSafeAssetName("sub/app.dmg"))
        XCTAssertThrowsError(try SelfUpdater.safeAssetDownloadURL(updatesDir: updatesDir, assetName: "../escape.dmg"))
        XCTAssertThrowsError(try SelfUpdater.safeAssetDownloadURL(updatesDir: updatesDir, assetName: "sub/app.dmg"))
        XCTAssertTrue(SelfUpdater.isSafeAssetName("Psylaunch-macos-arm64.dmg"))
        let safeDmg = try SelfUpdater.safeAssetDownloadURL(updatesDir: updatesDir, assetName: "Psylaunch-macos-arm64.dmg")
        XCTAssertEqual(safeDmg.lastPathComponent, "Psylaunch-macos-arm64.dmg")

        var seenHttpHeaders: [String: String] = ["Authorization": "not-stripped"]
        _ = try SelfUpdater.fetchTrustedHTTP(
            url: "https://objects.githubusercontent.com/a/file.dmg",
            headers: ["User-Agent": "test", "Authorization": "Bearer secret"],
            fetcher: { u, h in
                seenHttpHeaders = h
                return HttpFetchResult(statusCode: 200, data: Data("ok".utf8), finalURL: u)
            }
        )
        XCTAssertNil(seenHttpHeaders["Authorization"])

        var seenStreamHeaders: [String: String] = ["Authorization": "not-stripped"]
        _ = try SelfUpdater.streamTrustedFile(
            url: "https://objects.githubusercontent.com/a/file.dmg",
            destURL: td.appendingPathComponent("strip.dmg"),
            headers: ["User-Agent": "test", "authorization": "Bearer secret"],
            fetcher: { u, h in
                seenStreamHeaders = h
                return (Data("ok".utf8), u)
            }
        )
        XCTAssertNil(seenStreamHeaders["authorization"])
        XCTAssertNil(seenStreamHeaders["Authorization"])

        let staleDest = td.appendingPathComponent("stale.dmg")
        try Data(repeating: 0x5A, count: 4096).write(to: staleDest)
        let truncatePayload = Data("short".utf8)
        let expectedShortSha = SHA256.hash(data: truncatePayload).map { String(format: "%02x", $0) }.joined()
        let (gotSha, gotSize, _) = try SelfUpdater.streamTrustedFile(
            url: "https://objects.githubusercontent.com/a/short.dmg",
            destURL: staleDest,
            expectedSize: Int64(truncatePayload.count),
            fetcher: { u, _ in (truncatePayload, u) }
        )
        XCTAssertEqual(gotSize, Int64(truncatePayload.count))
        XCTAssertEqual(gotSha, expectedShortSha)
        XCTAssertEqual(try Data(contentsOf: staleDest), truncatePayload)
    }

    func testWave3BLifecycleHooksAndTracking() throws {
        let fm = FileManager.default
        let tmp = fm.temporaryDirectory.appendingPathComponent("psylaunch-wave3b-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: tmp, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tmp) }

        let dataDir = tmp.appendingPathComponent("data", isDirectory: true)
        let gameDir = tmp.appendingPathComponent("game", isDirectory: true)
        try fm.createDirectory(at: dataDir, withIntermediateDirectories: true)
        try fm.createDirectory(at: gameDir, withIntermediateDirectories: true)
        let pakURL = gameDir.appendingPathComponent("skyline_data.pak")
        try Data("v1".utf8).write(to: pakURL)

        // 1. invokeOptional honors supportedHooks and caches unknown_hook.
        let callsFile = tmp.appendingPathComponent("calls.txt")
        let adapterURL = tmp.appendingPathComponent("adapter.py")
        let adapterCode = """
        import json, sys
        from pathlib import Path
        cf = Path(\(String(reflecting: callsFile.path)))
        with cf.open("a", encoding="utf-8") as fh:
            fh.write("call\\n")
        req = json.loads(sys.stdin.read())
        hook = req["hook"]
        if hook == "diagnose":
            print(json.dumps({"protocolVersion": 1, "ok": True, "result": {
                "diagnostics": {"renderer": "metal", "apiToken": "HIDDEN_TOK", "note": "uses SECRET_TOK"},
                "warnings": ["Warmup needed"],
                "sections": [{"title": "GPU", "body": "Apple Test"}]
            }}))
        elif hook == "build_launch_plan":
            mode = req.get("payload", {}).get("launchMode", "")
            if mode == "leak_unset":
                res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "unsetEnv": ["TopSecret999"]}
            elif mode == "leak_gs":
                res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "gamescope": {"enabled": True, "innerEnv": {"X": "TopSecret999"}}}
            else:
                res = {"executable": "run", "args": [], "cwd": ".", "env": {}, "unsetEnv": ["DROP_ME"], "gamescope": {"enabled": True, "width": 1280, "height": 720}}
            print(json.dumps({"protocolVersion": 1, "ok": True, "result": res}))
        else:
            print(json.dumps({"protocolVersion": 1, "ok": False, "error": {"code": "unknown_hook", "message": "unsupported"}}))
        """
        try Data(adapterCode.utf8).write(to: adapterURL)

        let runner = try GameAdapterRunner(
            command: ["/usr/bin/python3", adapterURL.path],
            manifestDir: tmp,
            platform: "macos",
            environment: "native",
            timeoutMs: 5000,
            supportedHooks: ["diagnose", "check_game_running", "build_launch_plan"]
        )
        XCTAssertNil(runner.invokeOptional(hook: "on_game_launched", dataDir: dataDir.path))
        XCTAssertFalse(fm.fileExists(atPath: callsFile.path))

        XCTAssertNil(runner.invokeOptional(hook: "check_game_running", dataDir: dataDir.path))
        XCTAssertNil(runner.invokeOptional(hook: "check_game_running", dataDir: dataDir.path))
        let callLines = try String(contentsOf: callsFile, encoding: .utf8).split(separator: "\n")
        XCTAssertEqual(callLines.count, 1)

        // 2. descendantPIDs returns an array safely for current process.
        _ = GameAdapterRunner.descendantPIDs(of: ProcessInfo.processInfo.processIdentifier)

        // 3. resolveMacOSBundleExecutable validates CFBundleExecutable and rejects traversal.
        let appURL = tmp.appendingPathComponent("Test.app", isDirectory: true)
        let macOSDir = appURL.appendingPathComponent("Contents/MacOS", isDirectory: true)
        try fm.createDirectory(at: macOSDir, withIntermediateDirectories: true)
        let binURL = macOSDir.appendingPathComponent("TestBin")
        try Data("#!/bin/sh\n".utf8).write(to: binURL)
        let plistURL = appURL.appendingPathComponent("Contents/Info.plist")
        let goodPlist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>TestBin</string></dict></plist>"
        try Data(goodPlist.utf8).write(to: plistURL)
        XCTAssertEqual(RuntimeSession.resolveMacOSBundleExecutable(appURL)?.standardizedFileURL.path, binURL.standardizedFileURL.path)
        try Data("<plist><broken".utf8).write(to: plistURL)
        XCTAssertNil(RuntimeSession.resolveMacOSBundleExecutable(appURL))
        try Data("#!/bin/sh\n".utf8).write(to: macOSDir.appendingPathComponent("OtherBin"))
        let badPlist = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>../../bad</string></dict></plist>"
        try Data(badPlist.utf8).write(to: plistURL)
        XCTAssertNil(RuntimeSession.resolveMacOSBundleExecutable(appURL))

        // 4. unsetEnv & gamescope parsing + secret-leak checks.
        let root = repoRoot
        let demoDir = root.appendingPathComponent("demo-game", isDirectory: true)
        let stdURL = root.appendingPathComponent("core/std_controls.json")
        let manifest = try ManifestLoader.load(manifestDir: demoDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let session = try RuntimeSession(manifest: manifest, dataDir: dataDir, gameDir: gameDir)
        try session.setValue("access_token", value: "TopSecret999", save: true)
        let plan = try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "default")
        XCTAssertEqual(plan.unsetEnv, ["DROP_ME"])
        XCTAssertEqual(JsonValues.asBool(plan.gamescope?["enabled"]), true)
        XCTAssertThrowsError(try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "leak_unset"))
        XCTAssertThrowsError(try session.assembleLaunchPlan(adapterRunner: runner, launchMode: "leak_gs"))

        // 5. Problem report includes filtered diagnose output.
        let report = ProblemReportGenerator.generate(
            manifest: manifest,
            dataDir: dataDir,
            gameDir: gameDir,
            extraSecrets: ["SECRET_TOK"],
            adapterRunner: runner
        )
        XCTAssertTrue(report.contains("== Adapter Diagnostics =="))
        XCTAssertTrue(report.contains("renderer: metal"))
        XCTAssertFalse(report.contains("apiToken"))
        XCTAssertFalse(report.contains("HIDDEN_TOK"))
        XCTAssertFalse(report.contains("SECRET_TOK"))
        XCTAssertTrue(report.contains("WARNING: Warmup needed"))
        XCTAssertTrue(report.contains("--- GPU ---"))

        // 6. Pre-launch rebuild stamp check.
        var caps = manifest.capabilities
        caps["recomp"] = [
            "enabled": true,
            "prepareBeforeLaunch": true,
            "stampFile": "recomp.stamp",
            "watchFiles": ["skyline_data.pak"],
        ]
        let recompManifest = ResolvedManifest(
            manifestDir: manifest.manifestDir,
            platform: manifest.platform,
            environment: manifest.environment,
            product: manifest.product,
            capabilities: caps,
            settingsSchema: manifest.settingsSchema,
            adapter: manifest.adapter,
            hostingOptions: manifest.hostingOptions,
            tabs: manifest.tabs,
            controlsById: manifest.controlsById,
            uiStrings: manifest.uiStrings,
            productName: manifest.productName,
            productEyebrow: manifest.productEyebrow,
            productSubtitle: manifest.productSubtitle,
            productVersion: manifest.productVersion,
            productIconURL: manifest.productIconURL,
            editions: manifest.editions,
            home: manifest.home,
            hosting: manifest.hosting,
            controllerPrompts: manifest.controllerPrompts,
            productTheme: manifest.productTheme,
            locale: manifest.locale,
            availableLocales: manifest.availableLocales,
            supportedControllerTypes: manifest.supportedControllerTypes,
            controllerDefaultLayout: manifest.controllerDefaultLayout,
            nintendoConfirmEast: manifest.nintendoConfirmEast
        )
        XCTAssertTrue(PreparationCoordinator.needsPreLaunchPrepare(manifest: recompManifest, dataDir: dataDir, gameDir: gameDir))
        PreparationCoordinator.recordPreLaunchStamp(manifest: recompManifest, dataDir: dataDir, gameDir: gameDir)
        XCTAssertFalse(PreparationCoordinator.needsPreLaunchPrepare(manifest: recompManifest, dataDir: dataDir, gameDir: gameDir))
        try Data("v2-larger".utf8).write(to: pakURL)
        XCTAssertTrue(PreparationCoordinator.needsPreLaunchPrepare(manifest: recompManifest, dataDir: dataDir, gameDir: gameDir))

        // 7. RunningGameTracker play-instance lock & record lifecycle.
        let lockFd = RunningGameTracker.tryAcquirePlayInstanceLock(dataDir: dataDir)
        XCTAssertGreaterThanOrEqual(lockFd, 0)
        XCTAssertEqual(RunningGameTracker.tryAcquirePlayInstanceLock(dataDir: dataDir), -1)
        RunningGameTracker.releasePlayInstanceLock(lockFd)
        let sleepProc = Process()
        sleepProc.executableURL = URL(fileURLWithPath: "/bin/sleep")
        sleepProc.arguments = ["10"]
        try sleepProc.run()
        defer {
            if sleepProc.isRunning {
                sleepProc.terminate()
                sleepProc.waitUntilExit()
            }
        }
        let sleepPid = sleepProc.processIdentifier
        RunningGameTracker.recordGameStarted(dataDir: dataDir, pid: sleepPid, exePath: "/bin/sleep", bundleId: "com.example.test")
        XCTAssertEqual(RunningGameTracker.readRecordedBundleId(dataDir: dataDir), "com.example.test")
        XCTAssertFalse(RunningGameTracker.isGameRunningExternally(dataDir: dataDir, gameDir: gameDir, manifest: recompManifest, isDemo: true, minScanIntervalSeconds: 0))
        XCTAssertTrue(RunningGameTracker.isGameRunningExternally(dataDir: dataDir, gameDir: gameDir, manifest: recompManifest, isDemo: false, minScanIntervalSeconds: 0))
        RunningGameTracker.recordGameStarted(dataDir: dataDir, pid: sleepPid, exePath: binURL.path, bundleId: "com.example.other")
        XCTAssertFalse(RunningGameTracker.isGameRunningExternally(dataDir: dataDir, gameDir: gameDir, manifest: recompManifest, isDemo: false, minScanIntervalSeconds: 0))
        RunningGameTracker.clearGameRecord(dataDir: dataDir, pid: sleepPid)
        XCTAssertEqual(RunningGameTracker.readRecordedBundleId(dataDir: dataDir), "")
    }

    func testGyroImuRadialAndModalCancel() {
        // 1. Gyro resting-bias re-learning and deadzone
        let gyro = GyroMotionProcessor()
        for _ in 0..<4 {
            gyro.update(gx: 18.0 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        XCTAssertFalse(gyro.biasReady)

        gyro.update(gx: 5.4 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        gyro.update(gx: 5.4 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        XCTAssertTrue(gyro.biasReady)
        XCTAssertEqual(gyro.biasDps[0], 5.4, accuracy: 0.001)

        for _ in 0..<10 {
            gyro.update(gx: -3.2 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        XCTAssertLessThan(gyro.biasDps[0], 0.0)
        XCTAssertGreaterThan(gyro.biasDps[0], -3.5)

        gyro.reset()
        for _ in 0..<3 {
            gyro.update(gx: 0.0, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        _ = gyro.takeAimDelta()
        for _ in 0..<20 {
            gyro.update(gx: 10.0 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        XCTAssertEqual(gyro.biasDps[0], 0.0, accuracy: 0.001)

        gyro.reset()
        for _ in 0..<3 {
            gyro.update(gx: 0.0, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        _ = gyro.takeAimDelta()
        for _ in 0..<5 {
            gyro.update(gx: 0.65 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        let dz = gyro.takeAimDelta()
        XCTAssertEqual(dz.yawDeg, 0.0, accuracy: 0.0001)
        XCTAssertEqual(dz.pitchDeg, 0.0, accuracy: 0.0001)
        for _ in 0..<5 {
            gyro.update(gx: 1.5 * GyroMotionProcessor.countsPerDps, gy: 0.0, gz: 0.0, ax: 0.0, ay: 0.0, az: 4096.0, dt: 0.02)
        }
        let moved = gyro.takeAimDelta()
        XCTAssertEqual(moved.yawDeg, 0.0, accuracy: 0.0001)
        XCTAssertGreaterThan(moved.pitchDeg, 0.12)

        // 2. Sony & Switch Pro IMU parsers
        func packTriplet(_ buf: inout [UInt8], offset: Int, _ x: Int16, _ y: Int16, _ z: Int16) {
            let vals: [Int16] = [x, y, z]
            for (i, v) in vals.enumerated() {
                let u = UInt16(bitPattern: v)
                buf[offset + i * 2] = UInt8(u & 0xFF)
                buf[offset + i * 2 + 1] = UInt8((u >> 8) & 0xFF)
            }
        }

        var ds4Usb = [UInt8](repeating: 0, count: 64)
        ds4Usb[0] = 0x01
        packTriplet(&ds4Usb, offset: 13, 10, -20, 30)
        packTriplet(&ds4Usb, offset: 19, 100, -200, 300)
        let r1 = ControllerImuParser.parseSonyImu(ds4Usb, isDualSense: false, isBluetooth: false)
        XCTAssertEqual(r1?.gyro.0, 10); XCTAssertEqual(r1?.gyro.1, -20); XCTAssertEqual(r1?.gyro.2, 30)
        XCTAssertEqual(r1?.accel.0, 100); XCTAssertEqual(r1?.accel.1, -200); XCTAssertEqual(r1?.accel.2, 300)

        var ds4Bt = [UInt8](repeating: 0, count: 78)
        ds4Bt[0] = 0x11
        packTriplet(&ds4Bt, offset: 15, 11, -21, 31)
        packTriplet(&ds4Bt, offset: 21, 101, -201, 301)
        let r2 = ControllerImuParser.parseSonyImu(ds4Bt, isDualSense: false, isBluetooth: true)
        XCTAssertEqual(r2?.gyro.0, 11); XCTAssertEqual(r2?.accel.2, 301)

        var dsUsb = [UInt8](repeating: 0, count: 64)
        dsUsb[0] = 0x01
        packTriplet(&dsUsb, offset: 16, 12, -22, 32)
        packTriplet(&dsUsb, offset: 22, 102, -202, 302)
        let r3 = ControllerImuParser.parseSonyImu(dsUsb, isDualSense: true, isBluetooth: false)
        XCTAssertEqual(r3?.gyro.1, -22); XCTAssertEqual(r3?.accel.1, -202)

        var dsBt = [UInt8](repeating: 0, count: 78)
        dsBt[0] = 0x31
        packTriplet(&dsBt, offset: 17, 13, -23, 33)
        packTriplet(&dsBt, offset: 23, 103, -203, 303)
        let r4 = ControllerImuParser.parseSonyImu(dsBt, isDualSense: true, isBluetooth: true)
        XCTAssertEqual(r4?.gyro.2, 33); XCTAssertEqual(r4?.accel.0, 103)

        var sw30 = [UInt8](repeating: 0, count: 49)
        sw30[0] = 0x30
        packTriplet(&sw30, offset: 13, 200, -300, 400)
        packTriplet(&sw30, offset: 19, -14, 24, -34)
        let r5 = ControllerImuParser.parseNintendoImu(sw30)
        XCTAssertEqual(r5?.gyro.0, -14); XCTAssertEqual(r5?.gyro.1, 24); XCTAssertEqual(r5?.gyro.2, -34)
        XCTAssertEqual(r5?.accel.0, 200); XCTAssertEqual(r5?.accel.1, -300); XCTAssertEqual(r5?.accel.2, 400)

        // 3. select->back, isCancelInput, syncHeldButtons
        let nav = ControllerNavProcessor()
        let stSel = ControllerState(connected: true, buttons: ["select"], style: "xbox")
        XCTAssertEqual(nav.poll(state: stSel, nowMs: 100), [.back])
        XCTAssertTrue(ControllerNavProcessor.isCancelInput("GamepadEast", style: "xbox"))
        XCTAssertTrue(ControllerNavProcessor.isCancelInput("GamepadSelect", style: "playstation"))
        XCTAssertFalse(ControllerNavProcessor.isCancelInput("GamepadSouth", style: "xbox"))
        XCTAssertTrue(ControllerNavProcessor.isCancelInput("GamepadSouth", style: "nintendo", nintendoConfirmEast: true))
        XCTAssertFalse(ControllerNavProcessor.isCancelInput("GamepadEast", style: "nintendo", nintendoConfirmEast: true))
        XCTAssertTrue(ControllerNavProcessor.isCancelInput("GamepadEast", style: "nintendo", nintendoConfirmEast: false))

        nav.reset()
        let heldB = ControllerState(connected: true, buttons: ["b"], style: "xbox")
        nav.syncHeldButtons(state: heldB)
        XCTAssertEqual(nav.poll(state: heldB, nowMs: 200), [])
        XCTAssertEqual(nav.poll(state: ControllerState(connected: true, buttons: [], style: "xbox"), nowMs: 250), [])
        XCTAssertEqual(nav.poll(state: heldB, nowMs: 300), [.back])

        // 4. RadialWheelSelector
        let wheel = RadialWheelSelector(slotCount: 8, deadzone: 0.5)
        XCTAssertEqual(RadialWheelSelector.slotForStick(rx: 0.2, ry: 0.2), -1)
        let dirs: [(Double, Double)] = [(0, 1), (1, 1), (1, 0), (1, -1), (0, -1), (-1, -1), (-1, 0), (-1, 1)]
        for (expected, (rx, ry)) in dirs.enumerated() {
            XCTAssertEqual(RadialWheelSelector.slotForStick(rx: rx, ry: ry), expected)
        }
        XCTAssertEqual(wheel.update(held: true, rx: 0, ry: 0), -1)
        XCTAssertEqual(wheel.update(held: true, rx: 1, ry: 1), -1)
        XCTAssertEqual(wheel.update(held: false, rx: 0, ry: 0), 1)
        XCTAssertEqual(wheel.update(held: false, rx: 0, ry: 0), -1)

        // 5. Custom radialWheel tokens loaded from theme_tokens.json
        let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("psylaunch-rw-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: tmp) }
        do {
            try FileManager.default.createDirectory(at: tmp, withIntermediateDirectories: true)
            let customGame = tmp.appendingPathComponent("demo")
            try FileManager.default.copyItem(at: demoDir, to: customGame)
            let rwJson = "{\"radialWheel\":{\"slotCount\":6,\"selectedBorder\":\"#4da3ff\",\"deadzone\":0.4}}"
            try Data(rwJson.utf8).write(to: customGame.appendingPathComponent("theme_tokens.json"))
            let cm = try ManifestLoader.load(manifestDir: customGame, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            XCTAssertEqual(cm.radialWheelTheme.slotCount, 6)
            XCTAssertEqual(cm.radialWheelTheme.selectedBorder, "#4DA3FF")
            XCTAssertEqual(cm.radialWheelTheme.deadzone, 0.4, accuracy: 0.001)
            let tw = RadialWheelSelector(theme: cm.radialWheelTheme)
            XCTAssertEqual(tw.slotCount, 6)
            XCTAssertEqual(tw.deadzone, 0.4, accuracy: 0.001)
        } catch {
            XCTFail("custom radialWheel load failed: \(error)")
        }
    }

    func testDiscoveryOnboardingRecoveryRegistryLegacyAndSnapshots() throws {
        let tmp = FileManager.default.temporaryDirectory.appendingPathComponent("psylaunch-79-\(UUID().uuidString)", isDirectory: true)
        defer { try? FileManager.default.removeItem(at: tmp) }
        let fm = FileManager.default
        let home = tmp.appendingPathComponent("home", isDirectory: true)
        try fm.createDirectory(at: home, withIntermediateDirectories: true)

        // 1. displayGamePath shortenHome
        let sampleGame = home.appendingPathComponent("Games/MyGame", isDirectory: true)
        XCTAssertEqual(GameInstaller.displayGamePath(sampleGame, shortenHome: true, homeDir: home), "~/Games/MyGame")

        // 2. Expanded discovery: glob, maxDepth, skipDirs, $REMOVABLE, registry locators, built-in Steam/GOG labels, case-insensitive markers
        let manifestDir = tmp.appendingPathComponent("manifest", isDirectory: true)
        try fm.copyItem(at: demoDir, to: manifestDir)
        let mURL = manifestDir.appendingPathComponent("launcher.json")
        var rawM = try JSONSerialization.jsonObject(with: Data(contentsOf: mURL)) as! [String: Any]

        func makeGame(_ rel: String, upper: Bool = false) throws -> URL {
            let dir = tmp.appendingPathComponent(rel, isDirectory: true)
            let dataFolder = dir.appendingPathComponent(upper ? "DATA" : "data", isDirectory: true)
            try fm.createDirectory(at: dataFolder, withIntermediateDirectories: true)
            try Data("ok".utf8).write(to: dataFolder.appendingPathComponent(upper ? "CORE.PAK" : "core.pak"))
            return dir
        }

        let instRem = try makeGame("sd/DeckGame", upper: true)
        let instSkip = try makeGame("scan/node_modules/SkipGame")
        let instDeep = try makeGame("scan/bucket-1/DeepGame")
        let instSteam = try makeGame("reg/SteamCopy")
        let instGog = try makeGame("reg/GogCopy")
        let instCustom = try makeGame("reg/CustomCopy")
        try Data("exe".utf8).write(to: instCustom.appendingPathComponent("game.exe"))

        var caps = (rawM["capabilities"] as? [String: Any]) ?? [:]
        caps["installer"] = [
            "enabled": true,
            "fileMarkers": ["data/core.pak"],
            "steamAppId": "424242",
            "gogGameIds": ["987654"],
            "gogInstallerPrefix": "setup_demo_",
            "requiredBytes": 50000,
            "scanRemovableMedia": true,
            "runtimes": [
                ["id": "native", "labelKey": "ui.nav.home"],
                ["id": "rosetta", "labelKey": "ui.nav.home"],
            ],
            "locators": [
                [
                    "source": "native",
                    "paths": [tmp.appendingPathComponent("scan/bucket-*").path, "$REMOVABLE/DeckGame"],
                    "maxDepth": 1,
                    "skipDirs": ["node_modules"],
                    "allowRemovable": true,
                ],
                [
                    "source": "native",
                    "registry": [
                        ["hive": "HKLM", "key": "SOFTWARE\\Example\\Demo", "value": "Dir", "kind": "path", "view": "registry32"],
                        ["hive": "HKLM", "key": "DemoApp.exe", "kind": "app_paths", "stripFilename": true],
                    ],
                ],
            ],
        ]
        caps["snapshots"] = [
            "enabled": true,
            "maxSnapshots": 2,
            "includeLauncherSettings": true,
            "targets": [
                ["id": "saves", "labelKey": "ui.snapshots.title", "base": "saved_games", "path": "DemoSaves", "optional": true],
                ["id": "cfg", "labelKey": "ui.snapshots.title", "base": "documents", "path": "demo.ini", "optional": true],
            ],
        ]
        rawM["capabilities"] = caps
        rawM["adapter"] = ["enabled": false]
        let mData = try JSONSerialization.data(withJSONObject: rawM, options: [.sortedKeys])
        try mData.write(to: mURL)
        let m = try ManifestLoader.load(manifestDir: manifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        XCTAssertEqual(m.installerRuntimes.map { String(describing: $0.value) }, ["native", "rosetta"])

        let roots = SearchRoots(
            homeDir: home,
            platform: "macos",
            removableRoots: [tmp.appendingPathComponent("sd", isDirectory: true)],
            registryValues: [
                "HKLM\\SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App 424242\\InstallLocation": instSteam.path,
                "HKLM\\SOFTWARE\\GOG.com\\Games\\987654\\path": instGog.path,
                "HKLM\\SOFTWARE\\WOW6432Node\\Example\\Demo\\Dir": instCustom.path,
                "HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\DemoApp.exe\\(Default)": "\"\(instCustom.appendingPathComponent("game.exe").path)\"",
            ]
        )
        let found = GameInstaller.discoverGameInstalls(manifest: m, roots: roots)
        var byPath: [String: String] = [:]
        for c in found { byPath[c.url.standardizedFileURL.resolvingSymlinksInPath().path] = c.source }
        XCTAssertNotNil(byPath[instRem.standardizedFileURL.resolvingSymlinksInPath().path])
        XCTAssertNotNil(byPath[instDeep.standardizedFileURL.resolvingSymlinksInPath().path])
        XCTAssertNil(byPath[instSkip.standardizedFileURL.resolvingSymlinksInPath().path])
        XCTAssertEqual(byPath[instSteam.standardizedFileURL.resolvingSymlinksInPath().path], "steam")
        XCTAssertEqual(byPath[instGog.standardizedFileURL.resolvingSymlinksInPath().path], "gog")
        XCTAssertNotNil(byPath[instCustom.standardizedFileURL.resolvingSymlinksInPath().path])
        XCTAssertTrue(GameInstaller.verifyGameEdition(gameDir: instRem, manifest: m).ready)

        // 3. GOG auto-discovery, bundled tool lookup, low disk space, and cancel
        let dlSub = home.appendingPathComponent("Downloads/gog_pack", isDirectory: true)
        try fm.createDirectory(at: dlSub, withIntermediateDirectories: true)
        let gogExe = dlSub.appendingPathComponent("setup_demo_1.0.exe")
        try Data("fake-gog".utf8).write(to: gogExe)
        let installers = GameInstaller.discoverGogInstallers(manifest: m, roots: SearchRoots(homeDir: home, platform: "macos"))
        XCTAssertEqual(installers.count, 1)
        XCTAssertEqual(installers[0].installerExe?.standardizedFileURL.resolvingSymlinksInPath().path, gogExe.standardizedFileURL.resolvingSymlinksInPath().path)

        let appDir = tmp.appendingPathComponent("app", isDirectory: true)
        let toolBin = appDir.appendingPathComponent("tools/innoextract")
        try fm.createDirectory(at: toolBin.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("#!/bin/sh\n".utf8).write(to: toolBin)
        try fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: toolBin.path)
        XCTAssertEqual(GameInstaller.findExtractorTool("innoextract", appDir: appDir, whichFn: { _ in "/usr/bin/innoextract" }), toolBin.path)

        XCTAssertThrowsError(try GameInstaller.extractGogInstaller(
            at: gogExe,
            manifest: m,
            destDir: tmp.appendingPathComponent("out_low", isDirectory: true),
            appDir: appDir,
            runCmd: { _ in (0, "", "") },
            freeBytesFn: { _ in 1024 }
        ))
        let cancel = PrepareCancelHandle()
        cancel.cancel()
        XCTAssertThrowsError(try GameInstaller.extractGogInstaller(
            at: gogExe,
            manifest: m,
            destDir: tmp.appendingPathComponent("out_cancel", isDirectory: true),
            appDir: appDir,
            runCmd: { _ in (0, "", "") },
            cancelHandle: cancel,
            freeBytesFn: { _ in 1_000_000_000 }
        )) { err in
            XCTAssertTrue(err is InstallerCanceledError)
        }

        // 4. JsonStoreDriver corruption recovery vs strict throw vs future schemaVersion
        let badJson = tmp.appendingPathComponent("bad.json")
        try Data("{not json".utf8).write(to: badJson)
        XCTAssertThrowsError(try JsonStoreDriver(url: badJson, targetVersion: 1, recoverCorrupt: false))
        let rec = try JsonStoreDriver(url: badJson, targetVersion: 1, recoverCorrupt: true)
        XCTAssertTrue(rec.recoveredFromCorruption)
        XCTAssertNotNil(rec.corruptBackupURL)
        XCTAssertTrue(fm.fileExists(atPath: rec.corruptBackupURL!.path))

        let futureJson = tmp.appendingPathComponent("future.json")
        try Data("{\"schemaVersion\":99,\"settings\":{}}".utf8).write(to: futureJson)
        XCTAssertThrowsError(try JsonStoreDriver(url: futureJson, targetVersion: 1, recoverCorrupt: true))

        if geteuid() != 0 {
            let unreadableJson = tmp.appendingPathComponent("unreadable.json")
            try Data("{\"schemaVersion\":1,\"keep\":true}".utf8).write(to: unreadableJson)
            try fm.setAttributes([.posixPermissions: 0o000], ofItemAtPath: unreadableJson.path)
            defer { try? fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: unreadableJson.path) }
            XCTAssertThrowsError(try JsonStoreDriver(url: unreadableJson, targetVersion: 1, recoverCorrupt: true))
            try fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: unreadableJson.path)
            let intact = try String(contentsOf: unreadableJson, encoding: .utf8)
            XCTAssertTrue(intact.contains("\"keep\":true"))
            let entries = (try? fm.contentsOfDirectory(atPath: tmp.path)) ?? []
            XCTAssertFalse(entries.contains(where: { $0.hasPrefix("unreadable.json.corrupt-") }))
        }

        // 4b. In-tree symlinked marker and SHA-256 fingerprint files must be rejected
        let symGame = tmp.appendingPathComponent("sym_game", isDirectory: true)
        try fm.createDirectory(at: symGame, withIntermediateDirectories: true)
        let realBin = symGame.appendingPathComponent("real.bin")
        try Data("exe".utf8).write(to: realBin)
        let symMarker = symGame.appendingPathComponent("GAME.DAT")
        try fm.createSymbolicLink(at: symMarker, withDestinationURL: realBin)
        let hExe = SHA256.hash(data: Data("exe".utf8)).map { String(format: "%02x", $0) }.joined()
        let symManifestDir = tmp.appendingPathComponent("sym_manifest", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: symManifestDir)
        var rawSym = rawM
        var symCaps = (rawSym["capabilities"] as? [String: Any]) ?? [:]
        var symInst = (symCaps["installer"] as? [String: Any]) ?? [:]
        symInst["fileMarkers"] = ["GAME.DAT"]
        symInst["editions"] = [["id": "sym_ed", "labelKey": "ui.nav.home", "status": "supported", "sha256": ["GAME.DAT": hExe]]]
        symCaps["installer"] = symInst
        rawSym["capabilities"] = symCaps
        let symMURL = symManifestDir.appendingPathComponent("launcher.json")
        try JSONSerialization.data(withJSONObject: rawSym, options: [.sortedKeys]).write(to: symMURL)
        let mSym = try ManifestLoader.load(manifestDir: symManifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        XCTAssertFalse(GameInstaller.hasFileMarkers(at: symGame, manifest: mSym).ok)
        XCTAssertFalse(GameInstaller.verifyGameEdition(gameDir: symGame, manifest: mSym).ready)
        symInst["fileMarkers"] = ["real.bin"]
        symCaps["installer"] = symInst
        rawSym["capabilities"] = symCaps
        try JSONSerialization.data(withJSONObject: rawSym, options: [.sortedKeys]).write(to: symMURL)
        let mSymFp = try ManifestLoader.load(manifestDir: symManifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let edSymFp = GameInstaller.verifyGameEdition(gameDir: symGame, manifest: mSymFp)
        XCTAssertEqual(edSymFp.status, "unknown")
        XCTAssertNil(edSymFp.editionId)

        // 5. RegistryConfigDriver, expanded INI bases, source preservation, and snapshots
        let regURL = tmp.appendingPathComponent("reg-store.json")
        let regDrv = RegistryConfigDriver(url: regURL)
        try regDrv.setTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Flag", value: true, valueType: "bool_dword")
        try regDrv.setTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Count", value: 7, valueType: "dword")
        try regDrv.setTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Name", value: "Alice", valueType: "string")
        try regDrv.save()
        let regDrv2 = RegistryConfigDriver(url: regURL)
        XCTAssertEqual(regDrv2.getTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Flag", valueType: "bool_dword") as? Bool, true)
        XCTAssertEqual(regDrv2.getTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Count", valueType: "dword") as? Int, 7)
        XCTAssertEqual(regDrv2.getTyped(hive: "HKCU", view: "registry32", key: "Software\\Demo", valueName: "Name", valueType: "string") as? String, "Alice")
        XCTAssertThrowsError(try regDrv2.setTyped(hive: "HKLM", view: "registry32", key: "Software\\Demo", valueName: "X", value: 1, valueType: "dword"))

        let dataDir = tmp.appendingPathComponent("data", isDirectory: true)
        let docsDir = tmp.appendingPathComponent("docs", isDirectory: true)
        let savesDir = tmp.appendingPathComponent("saves", isDirectory: true)
        try fm.createDirectory(at: dataDir, withIntermediateDirectories: true)
        try fm.createDirectory(at: docsDir, withIntermediateDirectories: true)
        try fm.createDirectory(at: savesDir.appendingPathComponent("DemoSaves", isDirectory: true), withIntermediateDirectories: true)
        try Data("save-v1".utf8).write(to: savesDir.appendingPathComponent("DemoSaves/slot1.sav"))
        try Data("[User]\nName=V1\n".utf8).write(to: docsDir.appendingPathComponent("demo.ini"))

        var tabs = (rawM["tabs"] as? [[String: Any]]) ?? []
        tabs.append([
            "id": "regtest",
            "kind": "settings",
            "titleKey": "ui.nav.home",
            "icon": "settings",
            "restoreDefaults": true,
            "sections": [[
                "id": "regsec",
                "titleKey": "ui.nav.home",
                "controls": [
                    [
                        "id": "reg_flag",
                        "type": "toggle",
                        "titleKey": "ui.nav.home",
                        "default": false,
                        "bind": ["driver": "registry", "hive": "HKCU", "view": "registry32", "key": "Software\\Demo", "value": "Flag", "valueType": "bool_dword"],
                    ],
                    [
                        "id": "doc_name",
                        "type": "text",
                        "titleKey": "ui.nav.home",
                        "default": "Default",
                        "bind": ["driver": "ini", "base": "documents", "file": "demo.ini", "section": "User", "key": "Name", "format": "string"],
                    ],
                ],
            ]],
        ])
        rawM["tabs"] = tabs
        try JSONSerialization.data(withJSONObject: rawM, options: [.sortedKeys]).write(to: mURL)
        let m2 = try ManifestLoader.load(manifestDir: manifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let session = try RuntimeSession(
            manifest: m2,
            dataDir: dataDir,
            gameDir: instSteam,
            userDirs: ["documents": docsDir, "saved_games": savesDir],
            registryStoreURL: dataDir.appendingPathComponent("registry-store.json")
        )
        session.launcherState.addKnownInstall(instSteam.standardizedFileURL.resolvingSymlinksInPath().path, source: "steam", label: "Steam Copy")
        session.setGameDir(instSteam)
        let matchKi = session.launcherState.knownInstalls.first { $0["path"] == instSteam.standardizedFileURL.resolvingSymlinksInPath().path }
        XCTAssertEqual(matchKi?["source"], "steam")
        XCTAssertEqual(matchKi?["label"], "Steam Copy")

        try session.setValue("reg_flag", value: true)
        XCTAssertEqual(session.getValue("reg_flag") as? Bool, true)
        XCTAssertEqual(session.getValue("doc_name") as? String, "V1")
        try session.setValue("doc_name", value: "V2")
        try session.restoreTabDefaults("regtest")
        XCTAssertEqual(session.getValue("reg_flag") as? Bool, false)
        XCTAssertEqual(session.getValue("doc_name") as? String, "Default")

        // 6. Snapshots: create, prune, restore, tamper check, delete
        let s1 = try session.createSnapshot(label: "first")
        Thread.sleep(forTimeInterval: 0.05)
        try Data("save-v2".utf8).write(to: savesDir.appendingPathComponent("DemoSaves/slot1.sav"))
        try Data("[User]\nName=Mutated\n".utf8).write(to: docsDir.appendingPathComponent("demo.ini"))
        let s2 = try session.createSnapshot(label: "second")
        Thread.sleep(forTimeInterval: 0.05)
        let s3 = try session.createSnapshot(label: "third")
        let list = session.listSnapshots()
        XCTAssertEqual(list.count, 2)
        XCTAssertFalse(list.contains(where: { $0.id == s1.id }))
        XCTAssertEqual(list.first?.id, s3.id)

        try Data("save-v3".utf8).write(to: savesDir.appendingPathComponent("DemoSaves/slot1.sav"))
        try Data("[User]\nName=After\n".utf8).write(to: docsDir.appendingPathComponent("demo.ini"))
        try session.restoreSnapshot(s2.id)
        XCTAssertEqual(try Data(contentsOf: savesDir.appendingPathComponent("DemoSaves/slot1.sav")), Data("save-v2".utf8))
        XCTAssertEqual(session.getValue("doc_name") as? String, "Mutated")

        let savedCopy = dataDir.appendingPathComponent("snapshots/\(s2.id)/files/saves/slot1.sav")
        try Data("corrupted".utf8).write(to: savedCopy)
        XCTAssertThrowsError(try session.restoreSnapshot(s2.id))

        // Symlink tampering inside snapshot files dir and metadata file must be rejected
        let s3Dir = dataDir.appendingPathComponent("snapshots/\(s3.id)", isDirectory: true)
        let s3Saves = s3Dir.appendingPathComponent("files/saves", isDirectory: true)
        try fm.removeItem(at: s3Saves)
        try fm.createSymbolicLink(at: s3Saves, withDestinationURL: savesDir.appendingPathComponent("DemoSaves", isDirectory: true))
        XCTAssertThrowsError(try session.restoreSnapshot(s3.id))
        try fm.removeItem(at: s3Saves)
        let s3MetaExt = tmp.appendingPathComponent("ext_snapshot.json")
        let s3Meta = s3Dir.appendingPathComponent("snapshot.json")
        try fm.copyItem(at: s3Meta, to: s3MetaExt)
        try fm.removeItem(at: s3Meta)
        try fm.createSymbolicLink(at: s3Meta, withDestinationURL: s3MetaExt)
        XCTAssertThrowsError(try session.restoreSnapshot(s3.id))

        XCTAssertThrowsError(try SnapshotManager.restoreSnapshot(dataDir: dataDir, snapshotId: "../escape", resolveBase: session.resolveBaseDir))
        XCTAssertTrue(try session.deleteSnapshot(s3.id))
        XCTAssertEqual(session.listSnapshots().count, 1)

        var rawNoSnap = rawM
        var nsCaps = (rawNoSnap["capabilities"] as? [String: Any]) ?? [:]
        var nsSnap = (nsCaps["snapshots"] as? [String: Any]) ?? [:]
        nsSnap["enabled"] = false
        nsCaps["snapshots"] = nsSnap
        rawNoSnap["capabilities"] = nsCaps
        let noSnapDir = tmp.appendingPathComponent("no_snap_manifest", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: noSnapDir)
        try JSONSerialization.data(withJSONObject: rawNoSnap, options: [.sortedKeys]).write(to: noSnapDir.appendingPathComponent("launcher.json"))
        let mNoSnap = try ManifestLoader.load(manifestDir: noSnapDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        XCTAssertThrowsError(try SnapshotManager.createSnapshot(manifest: mNoSnap, dataDir: tmp.appendingPathComponent("no_snap_data"), resolveBase: session.resolveBaseDir))

        let symData = tmp.appendingPathComponent("sym_data", isDirectory: true)
        try fm.createDirectory(at: symData, withIntermediateDirectories: true)
        try fm.createSymbolicLink(at: symData.appendingPathComponent("snapshots"), withDestinationURL: dataDir.appendingPathComponent("snapshots"))
        XCTAssertTrue(SnapshotManager.listSnapshots(dataDir: symData).isEmpty)
        XCTAssertThrowsError(try SnapshotManager.createSnapshot(manifest: m2, dataDir: symData, resolveBase: session.resolveBaseDir))
        XCTAssertThrowsError(try SnapshotManager.deleteSnapshot(dataDir: symData, snapshotId: s2.id))
        XCTAssertThrowsError(try SnapshotManager.restoreSnapshot(dataDir: symData, snapshotId: s2.id, resolveBase: session.resolveBaseDir))

        var rawBadTid = rawM
        var btCaps = (rawBadTid["capabilities"] as? [String: Any]) ?? [:]
        var btSnap = (btCaps["snapshots"] as? [String: Any]) ?? [:]
        btSnap["targets"] = [["id": "../escape", "labelKey": "ui.snapshots.title", "base": "documents", "path": "demo.ini", "optional": true]]
        btCaps["snapshots"] = btSnap
        rawBadTid["capabilities"] = btCaps
        let badTidDir = tmp.appendingPathComponent("bad_tid_manifest", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: badTidDir)
        try JSONSerialization.data(withJSONObject: rawBadTid, options: [.sortedKeys]).write(to: badTidDir.appendingPathComponent("launcher.json"))
        let mBadTid = try ManifestLoader.load(manifestDir: badTidDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        XCTAssertThrowsError(try SnapshotManager.createSnapshot(manifest: mBadTid, dataDir: tmp.appendingPathComponent("bad_tid_data"), resolveBase: session.resolveBaseDir))
    }

    private func makeMiniZip(entries: [(name: String, data: Data, compress: Bool, flags: UInt16, extAttr: UInt32)], rawPayloadOverride: Data? = nil, cdExtra: Data = Data()) -> Data {
        func appendU16(_ d: inout Data, _ v: UInt16) {
            d.append(UInt8(v & 0xFF)); d.append(UInt8((v >> 8) & 0xFF))
        }
        func appendU32(_ d: inout Data, _ v: UInt32) {
            d.append(UInt8(v & 0xFF)); d.append(UInt8((v >> 8) & 0xFF))
            d.append(UInt8((v >> 16) & 0xFF)); d.append(UInt8((v >> 24) & 0xFF))
        }
        func deflateRaw(_ src: Data) -> Data {
            if src.isEmpty { return Data() }
            let cap = max(64, src.count + 64)
            let dst = UnsafeMutablePointer<UInt8>.allocate(capacity: cap)
            defer { dst.deallocate() }
            return src.withUnsafeBytes { raw in
                let ptr = raw.baseAddress!.assumingMemoryBound(to: UInt8.self)
                let written = compression_encode_buffer(dst, cap, ptr, raw.count, nil, COMPRESSION_ZLIB)
                return written > 0 ? Data(bytes: dst, count: written) : Data()
            }
        }
        var out = Data()
        var cd = Data()
        for e in entries {
            let nameData = Data(e.name.utf8)
            let method: UInt16 = e.compress ? 8 : 0
            let payload = rawPayloadOverride ?? (e.compress ? deflateRaw(e.data) : e.data)
            let localOff = UInt32(out.count)
            appendU32(&out, 0x04034b50)
            appendU16(&out, 20)
            appendU16(&out, e.flags | 0x0800)
            appendU16(&out, method)
            appendU16(&out, 0); appendU16(&out, 0); appendU32(&out, 0)
            appendU32(&out, UInt32(payload.count))
            appendU32(&out, UInt32(e.data.count))
            appendU16(&out, UInt16(nameData.count)); appendU16(&out, 0)
            out.append(nameData); out.append(payload)

            appendU32(&cd, 0x02014b50)
            appendU16(&cd, 0x0314); appendU16(&cd, 20)
            appendU16(&cd, e.flags | 0x0800)
            appendU16(&cd, method)
            appendU16(&cd, 0); appendU16(&cd, 0); appendU32(&cd, 0)
            appendU32(&cd, UInt32(payload.count))
            appendU32(&cd, UInt32(e.data.count))
            appendU16(&cd, UInt16(nameData.count)); appendU16(&cd, UInt16(cdExtra.count)); appendU16(&cd, 0)
            appendU16(&cd, 0); appendU16(&cd, 0)
            appendU32(&cd, e.extAttr)
            appendU32(&cd, localOff)
            cd.append(nameData)
            cd.append(cdExtra)
        }
        let cdOff = UInt32(out.count)
        out.append(cd)
        appendU32(&out, 0x06054b50)
        appendU16(&out, 0); appendU16(&out, 0)
        appendU16(&out, UInt16(entries.count)); appendU16(&out, UInt16(entries.count))
        appendU32(&out, UInt32(cd.count)); appendU32(&out, cdOff); appendU16(&out, 0)
        return out
    }

    func testModManagerAndStagedAddonInstaller() throws {
        XCTAssertTrue(ModManager.isMultiplayerLaunchMode("multiplayer_host"))
        XCTAssertTrue(ModManager.isMultiplayerLaunchMode("multiplayer_join"))
        XCTAssertFalse(ModManager.isMultiplayerLaunchMode("default"))

        let fm = FileManager.default
        let tmp = fm.temporaryDirectory.appendingPathComponent("psylaunch-wave3d1-\(UUID().uuidString)", isDirectory: true)
        try fm.createDirectory(at: tmp, withIntermediateDirectories: true)
        defer { try? fm.removeItem(at: tmp) }
        let manifestDir = tmp.appendingPathComponent("manifest", isDirectory: true)
        try fm.copyItem(at: demoDir, to: manifestDir)
        let mURL = manifestDir.appendingPathComponent("launcher.json")
        var rawM = try JSONSerialization.jsonObject(with: Data(contentsOf: mURL)) as! [String: Any]
        var caps = (rawM["capabilities"] as? [String: Any]) ?? [:]
        caps["mods"] = [
            "enabled": true,
            "supportsLoadOrder": true,
            "modsDir": "mods",
            "allowZipImport": true,
            "suspendInMultiplayer": true,
            "maxZipBytes": 2 * 1024 * 1024,
        ]
        rawM["capabilities"] = caps
        try JSONSerialization.data(withJSONObject: rawM, options: [.sortedKeys]).write(to: mURL)
        let m = try ManifestLoader.load(manifestDir: manifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)

        let gameDir = tmp.appendingPathComponent("game", isDirectory: true)
        let dataDir = tmp.appendingPathComponent("data", isDirectory: true)
        try fm.createDirectory(at: gameDir.appendingPathComponent("cfg"), withIntermediateDirectories: true)
        try fm.createDirectory(at: dataDir, withIntermediateDirectories: true)
        try Data("orig".utf8).write(to: gameDir.appendingPathComponent("skyline_data.pak"))
        try Data("orig=1\n".utf8).write(to: gameDir.appendingPathComponent("cfg/base.ini"))

        // Disabled allowZipImport
        var rawNoZip = rawM
        var nzCaps = rawNoZip["capabilities"] as! [String: Any]
        var nzMods = nzCaps["mods"] as! [String: Any]
        nzMods["allowZipImport"] = false
        nzCaps["mods"] = nzMods
        rawNoZip["capabilities"] = nzCaps
        let noZipDir = tmp.appendingPathComponent("no_zip", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: noZipDir)
        try JSONSerialization.data(withJSONObject: rawNoZip, options: [.sortedKeys]).write(to: noZipDir.appendingPathComponent("launcher.json"))
        let mNoZip = try ManifestLoader.load(manifestDir: noZipDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)

        // Valid zip with single-root strip, Stored mod.json + Deflate payload
        let metaBytes = try JSONSerialization.data(withJSONObject: [
            "id": "alpha", "name": "Alpha Pack", "version": "1.2.0", "author": "Tester", "thumbnail": "thumb.png"
        ])
        let goodZip = tmp.appendingPathComponent("good.zip")
        try makeMiniZip(entries: [
            ("Wrapper/mod.json", metaBytes, false, 0, 0),
            ("Wrapper/thumb.png", Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]), false, 0, 0),
            ("Wrapper/assets/tex.bin", Data(repeating: 65, count: 128), true, 0, 0),
        ]).write(to: goodZip)

        XCTAssertThrowsError(try ModManager.importModZip(zipURL: goodZip, gameDir: gameDir, manifest: mNoZip))
        XCTAssertThrowsError(try ModManager.importModZip(zipURL: goodZip, gameDir: gameDir, manifest: m, availableBytesOverride: 10))
        let imp = try ModManager.importModZip(zipURL: goodZip, gameDir: gameDir, manifest: m, availableBytesOverride: 10_000_000)
        XCTAssertEqual(imp.mod.id, "alpha")
        XCTAssertEqual(imp.mod.name, "Alpha Pack")
        let merged = ModManager.mergeDiscoveredMods(currentItems: ["keep-me", "alpha"], discovered: [imp.mod])
        XCTAssertEqual(merged.count, 2)
        XCTAssertEqual(merged.compactMap { $0["id"] as? String }, ["keep-me", "alpha"])
        XCTAssertEqual(JsonValues.asBool(merged[0]["enabled"]), true)
        XCTAssertTrue(ModManager.isSafeModThumbnail(path: imp.mod.thumbnailPath, gameDir: gameDir, manifest: m))
        XCTAssertFalse(ModManager.isSafeModThumbnail(path: tmp.appendingPathComponent("outside.png").path, gameDir: gameDir, manifest: m))
        XCTAssertThrowsError(try ModManager.importModZip(zipURL: goodZip, gameDir: gameDir, manifest: m, availableBytesOverride: 10_000_000))

        // Standard RFC 1951 raw DEFLATE vector generated by Python zlib.compressobj(6, DEFLATED, -15)
        let rawExpected = String(repeating: "Standard ZIP method-8 raw DEFLATE interoperability check! ", count: 3)
        let rawDeflateBytes: [UInt8] = [
            11, 46, 73, 204, 75, 73, 44, 74, 81, 136, 242, 12, 80, 200, 77, 45, 201, 200, 79, 209,
            181, 80, 40, 74, 44, 87, 112, 113, 117, 243, 113, 12, 113, 85, 200, 204, 43, 73, 45, 202,
            47, 72, 45, 74, 76, 202, 204, 201, 44, 169, 84, 72, 206, 72, 77, 206, 86, 84, 8, 30, 0, 157, 0
        ]
        let rfcZip = tmp.appendingPathComponent("rfc1951.zip")
        try makeMiniZip(
            entries: [("interop.txt", Data(rawExpected.utf8), true, 0, 0)],
            rawPayloadOverride: Data(rawDeflateBytes)
        ).write(to: rfcZip)
        let rfcImp = try ModManager.importModZip(zipURL: rfcZip, gameDir: gameDir, manifest: m, modId: "rfc1951", availableBytesOverride: 10_000_000)
        XCTAssertEqual(rfcImp.fileCount, 1)
        XCTAssertEqual(try String(contentsOf: gameDir.appendingPathComponent("mods/rfc1951/interop.txt"), encoding: .utf8), rawExpected)

        // Security rejections: traversal, reserved, symlink, encrypted, duplicate, ZIP64 extra field
        let z64Extra = Data([0x01, 0x00, 0x08, 0x00, 0, 0, 0, 0, 0, 0, 0, 0])
        let badZips: [Data] = [
            makeMiniZip(entries: [("../escape.txt", Data("x".utf8), false, 0, 0)]),
            makeMiniZip(entries: [("CON.txt", Data("x".utf8), false, 0, 0)]),
            makeMiniZip(entries: [("link.txt", Data("/etc/passwd".utf8), false, 0, 0xA000 << 16)]),
            makeMiniZip(entries: [("secret.bin", Data("x".utf8), false, 0x0001, 0)]),
            makeMiniZip(entries: [("a.bin", Data("1".utf8), false, 0, 0), ("A.bin", Data("2".utf8), false, 0, 0)]),
            makeMiniZip(entries: [("tiny.bin", Data("ok".utf8), false, 0, 0)], cdExtra: z64Extra),
        ]
        for (i, zd) in badZips.enumerated() {
            let u = tmp.appendingPathComponent("bad_\(i).zip")
            try zd.write(to: u)
            XCTAssertThrowsError(try ModManager.importModZip(zipURL: u, gameDir: gameDir, manifest: m, availableBytesOverride: 10_000_000))
        }

        let conflicts = ModManager.computeModConflicts([
            ModPackageInfo(id: "alpha", name: "Alpha", relFiles: ["Assets/shared.bin"], enabled: true),
            ModPackageInfo(id: "beta", name: "Beta", relFiles: ["assets/shared.bin"], enabled: true),
            ModPackageInfo(id: "gamma", name: "Gamma", relFiles: ["assets/shared.bin"], enabled: false),
        ])
        XCTAssertEqual(conflicts["alpha"]?.winningCount, 1)
        XCTAssertEqual(conflicts["beta"]?.overriddenBy["assets/shared.bin"], "alpha")
        XCTAssertEqual(conflicts["gamma"]?.overriddenCount, 0)

        let session = try RuntimeSession(manifest: m, dataDir: dataDir, gameDir: gameDir)
        try session.setValue("mod_order", value: [
            ["id": "alpha", "name": "Alpha", "enabled": true],
            ["id": "beta", "name": "Beta", "enabled": false],
        ], save: true)
        let susp = try ModManager.suspendModsForMp(session: session)
        XCTAssertEqual(susp.suspendedCount, 1)
        XCTAssertEqual(try ModManager.restoreSuspendedMods(session: session, isGameRunning: true).restoredCount, 0)
        XCTAssertEqual(try ModManager.restoreSuspendedMods(session: session, isGameRunning: false).restoredCount, 1)
        XCTAssertFalse(fm.fileExists(atPath: try ModManager.mpSuspensionURL(dataDir: dataDir).path))

        // showConflicts-only ordered_list on a non-mods tab/id/bind is suspended for MP
        var rawSc = rawM
        var scTabs = rawSc["tabs"] as! [[String: Any]]
        for ti in 0..<scTabs.count {
            if (scTabs[ti]["id"] as? String) == "display" {
                var secs = scTabs[ti]["sections"] as! [[String: Any]]
                var ctrls = secs[0]["controls"] as! [[String: Any]]
                ctrls.append([
                    "id": "extra_order",
                    "type": "ordered_list",
                    "titleKey": "control.mod_order.title",
                    "bind": ["driver": "launcher_json", "key": "custom.extraOrder"],
                    "showConflicts": true,
                    "detailsPane": false,
                ])
                secs[0]["controls"] = ctrls
                scTabs[ti]["sections"] = secs
                break
            }
        }
        rawSc["tabs"] = scTabs
        let scDir = tmp.appendingPathComponent("sc_manifest", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: scDir)
        try JSONSerialization.data(withJSONObject: rawSc, options: [.sortedKeys]).write(to: scDir.appendingPathComponent("launcher.json"))
        let mSc = try ManifestLoader.load(manifestDir: scDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let scData = tmp.appendingPathComponent("sc_data", isDirectory: true)
        try fm.createDirectory(at: scData, withIntermediateDirectories: true)
        let scSession = try RuntimeSession(manifest: mSc, dataDir: scData, gameDir: gameDir)
        try scSession.setValue("extra_order", value: [["id": "x1", "name": "X1", "enabled": true]], save: true)
        let scSusp = try ModManager.suspendModsForMp(session: scSession)
        XCTAssertEqual(scSusp.suspendedCount, 1)
        XCTAssertTrue(scSusp.controlIds.contains("extra_order"))
        let scRest = try ModManager.restoreSuspendedMods(session: scSession, isGameRunning: false)
        XCTAssertEqual(scRest.restoredCount, 1)

        // Rollback save failure preserves mp-mod-suspension.json
        var rawRb = rawM
        var rbSchema = (rawRb["settingsSchema"] as? [String: Any]) ?? ["version": 1]
        rbSchema["storeFile"] = "sub/settings.json"
        rawRb["settingsSchema"] = rbSchema
        let rbManifestDir = tmp.appendingPathComponent("rb_manifest", isDirectory: true)
        try fm.copyItem(at: manifestDir, to: rbManifestDir)
        try JSONSerialization.data(withJSONObject: rawRb, options: [.sortedKeys]).write(to: rbManifestDir.appendingPathComponent("launcher.json"))
        let mRb = try ManifestLoader.load(manifestDir: rbManifestDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
        let rbData = tmp.appendingPathComponent("rb_data", isDirectory: true)
        try fm.createDirectory(at: rbData, withIntermediateDirectories: true)
        let rbSession = try RuntimeSession(manifest: mRb, dataDir: rbData, gameDir: gameDir)
        try rbSession.setValue("mod_order", value: [["id": "alpha", "name": "Alpha", "enabled": true]], save: true)
        let rbSub = rbData.appendingPathComponent("sub")
        try fm.removeItem(at: rbSub)
        try Data("blocker".utf8).write(to: rbSub)
        XCTAssertThrowsError(try ModManager.suspendModsForMp(session: rbSession))
        XCTAssertTrue(fm.fileExists(atPath: try ModManager.mpSuspensionURL(dataDir: rbData).path))
        try fm.removeItem(at: rbSub)

        // Staged add-on install, conflict, corrupt backup recovery, strict fileCount check, remove
        let src1 = tmp.appendingPathComponent("addon1", isDirectory: true)
        try fm.createDirectory(at: src1.appendingPathComponent("cfg"), withIntermediateDirectories: true)
        try fm.createDirectory(at: src1.appendingPathComponent("newdir"), withIntermediateDirectories: true)
        try Data("modded=2\n".utf8).write(to: src1.appendingPathComponent("cfg/base.ini"))
        try Data("extra".utf8).write(to: src1.appendingPathComponent("newdir/extra.dat"))
        XCTAssertThrowsError(try StagedAddonInstaller.installStagedAddon(addonId: "addon-1", version: "1.0", sourceDir: src1, gameDir: gameDir, dataDir: dataDir, availableBytesOverride: 1))
        let res1 = try StagedAddonInstaller.installStagedAddon(addonId: "addon-1", version: "1.0", sourceDir: src1, gameDir: gameDir, dataDir: dataDir, availableBytesOverride: 10_000_000)
        XCTAssertEqual(res1.fileCount, 2)
        XCTAssertEqual(try String(contentsOf: gameDir.appendingPathComponent("cfg/base.ini"), encoding: .utf8), "modded=2\n")
        XCTAssertEqual(try StagedAddonInstaller.listInstalledAddons(dataDir: dataDir).count, 1)

        let bakIni = dataDir.appendingPathComponent("addons/installed/addon-1/backups/cfg/base.ini")
        let origBak = try Data(contentsOf: bakIni)
        try Data("tampered".utf8).write(to: bakIni)
        XCTAssertThrowsError(try StagedAddonInstaller.removeStagedAddon(addonId: "addon-1", gameDir: gameDir, dataDir: dataDir))
        try origBak.write(to: bakIni)
        let rec = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertNotNil(rec)
        XCTAssertEqual(try String(contentsOf: gameDir.appendingPathComponent("cfg/base.ini"), encoding: .utf8), "orig=1\n")
        XCTAssertFalse(fm.fileExists(atPath: gameDir.appendingPathComponent("newdir/extra.dat").path))

        _ = try StagedAddonInstaller.installStagedAddon(addonId: "addon-1", version: "1.0", sourceDir: src1, gameDir: gameDir, dataDir: dataDir, availableBytesOverride: 10_000_000)
        let rem = try StagedAddonInstaller.removeStagedAddon(addonId: "addon-1", gameDir: gameDir, dataDir: dataDir)
        XCTAssertEqual(rem.recoveredCount, 2)
        XCTAssertEqual(try String(contentsOf: gameDir.appendingPathComponent("cfg/base.ini"), encoding: .utf8), "orig=1\n")

        // phase="restored" journal clears cleanly even if addonDir is already removed
        let jpath = dataDir.appendingPathComponent("addons/journal.json")
        try fm.createDirectory(at: jpath.deletingLastPathComponent(), withIntermediateDirectories: true)
        let doneDoc: [String: Any] = [
            "id": "gone-addon",
            "version": "1.0",
            "phase": "restored",
            "fileCount": 1,
            "totalBytes": 4,
            "entries": [[
                "relPath": "cfg/base.ini",
                "existedBefore": true,
                "originalSha256": String(repeating: "0", count: 64),
                "installedSha256": String(repeating: "1", count: 64),
                "size": 4,
            ]],
        ]
        try JSONSerialization.data(withJSONObject: doneDoc).write(to: jpath)
        let recDone = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertNotNil(recDone)
        XCTAssertEqual(recDone?.recoveredCount, 0)
        XCTAssertFalse(fm.fileExists(atPath: jpath.path))

        // restoreSuspendedMods fails and preserves state file when control or recorded mod entry is missing
        let missData = tmp.appendingPathComponent("miss_data", isDirectory: true)
        try fm.createDirectory(at: missData, withIntermediateDirectories: true)
        let missSession = try RuntimeSession(manifest: m, dataDir: missData, gameDir: gameDir)
        try missSession.setValue("mod_order", value: [["id": "only", "name": "Only", "enabled": false]], save: true)
        let mpFile = missData.appendingPathComponent("mp-mod-suspension.json")
        try Data("{\"version\":1,\"controls\":{\"mod_order\":[\"missing-id\"]}}".utf8).write(to: mpFile)
        XCTAssertThrowsError(try ModManager.restoreSuspendedMods(session: missSession, isGameRunning: false))
        XCTAssertTrue(fm.fileExists(atPath: mpFile.path))
        try Data("{\"version\":1,\"controls\":{\"nonexistent_ctrl\":[\"a\"]}}".utf8).write(to: mpFile)
        XCTAssertThrowsError(try ModManager.restoreSuspendedMods(session: missSession, isGameRunning: false))
        XCTAssertTrue(fm.fileExists(atPath: mpFile.path))

        // removeStagedAddon rejects externally modified destination file and preserves journal + addonDir + file
        _ = try StagedAddonInstaller.installStagedAddon(addonId: "addon-1", version: "1.0", sourceDir: src1, gameDir: gameDir, dataDir: dataDir, availableBytesOverride: 10_000_000)
        let destIni = gameDir.appendingPathComponent("cfg/base.ini")
        try Data("user-edited=9\n".utf8).write(to: destIni)
        XCTAssertThrowsError(try StagedAddonInstaller.removeStagedAddon(addonId: "addon-1", gameDir: gameDir, dataDir: dataDir))
        XCTAssertEqual(try String(contentsOf: destIni, encoding: .utf8), "user-edited=9\n")
        XCTAssertTrue(fm.fileExists(atPath: jpath.path))
        try Data("modded=2\n".utf8).write(to: destIni)
        let recExt = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertNotNil(recExt)
        XCTAssertEqual(try String(contentsOf: destIni, encoding: .utf8), "orig=1\n")
        XCTAssertFalse(fm.fileExists(atPath: jpath.path))

        // phase="preparing" cleans orphaned addonDir without modifying gameDir
        let prepDir = dataDir.appendingPathComponent("addons/installed/prep-orphan", isDirectory: true)
        try fm.createDirectory(at: prepDir, withIntermediateDirectories: true)
        try Data([1, 2]).write(to: prepDir.appendingPathComponent("partial.bak"))
        let prepDoc: [String: Any] = [
            "id": "prep-orphan",
            "version": "1.0",
            "phase": "preparing",
            "fileCount": 1,
            "totalBytes": 4,
            "entries": [[
                "relPath": "cfg/base.ini",
                "existedBefore": true,
                "originalSha256": String(repeating: "0", count: 64),
                "installedSha256": String(repeating: "1", count: 64),
                "size": 4,
            ]],
        ]
        try JSONSerialization.data(withJSONObject: prepDoc).write(to: jpath)
        let recPrep = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertNotNil(recPrep)
        XCTAssertEqual(recPrep?.recoveredCount, 0)
        XCTAssertFalse(fm.fileExists(atPath: prepDir.path))
        XCTAssertFalse(fm.fileExists(atPath: jpath.path))
        XCTAssertEqual(try String(contentsOf: destIni, encoding: .utf8), "orig=1\n")

        // Colon rejected in every segment (cross-OS parity with NTFS ADS rejection)
        XCTAssertTrue(StagedAddonInstaller.isUnsafeRelativePath("config.ini:payload"))
        XCTAssertTrue(StagedAddonInstaller.isUnsafeRelativePath("sub/data.txt:stream"))

        // phase="committed" and phase="installing" with valid manifest keep addonDir and gameDir intact
        _ = try StagedAddonInstaller.installStagedAddon(addonId: "addon-commit", version: "1.0", sourceDir: src1, gameDir: gameDir, dataDir: dataDir, availableBytesOverride: 10_000_000)
        let commitDir = dataDir.appendingPathComponent("addons/installed/addon-commit", isDirectory: true)
        let commitData = try Data(contentsOf: commitDir.appendingPathComponent("manifest.json"))
        var commitJdoc = (try JSONSerialization.jsonObject(with: commitData)) as! [String: Any]
        commitJdoc["phase"] = "committed"
        try JSONSerialization.data(withJSONObject: commitJdoc).write(to: jpath)
        let recC = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertEqual(recC?.recoveredCount, 0)
        XCTAssertTrue(fm.fileExists(atPath: commitDir.path))
        XCTAssertFalse(fm.fileExists(atPath: jpath.path))
        XCTAssertEqual(try String(contentsOf: destIni, encoding: .utf8), "modded=2\n")

        commitJdoc["phase"] = "installing"
        try JSONSerialization.data(withJSONObject: commitJdoc).write(to: jpath)
        let recI = try StagedAddonInstaller.recoverInterruptedAddon(dataDir: dataDir, gameDir: gameDir)
        XCTAssertEqual(recI?.recoveredCount, 0)
        XCTAssertTrue(fm.fileExists(atPath: commitDir.path))
        XCTAssertFalse(fm.fileExists(atPath: jpath.path))
        XCTAssertEqual(try String(contentsOf: destIni, encoding: .utf8), "modded=2\n")

        // listInstalledAddons fails closed when addons/installed cannot be enumerated
        let badInstData = tmp.appendingPathComponent("bad_inst_data", isDirectory: true)
        try fm.createDirectory(at: badInstData.appendingPathComponent("addons", isDirectory: true), withIntermediateDirectories: true)
        try Data("not-a-dir".utf8).write(to: badInstData.appendingPathComponent("addons/installed"))
        XCTAssertThrowsError(try StagedAddonInstaller.listInstalledAddons(dataDir: badInstData))

        // Non-hidden installed add-on dir missing manifest.json fails closed
        let missMetaData = tmp.appendingPathComponent("miss_meta_data", isDirectory: true)
        try fm.createDirectory(at: missMetaData.appendingPathComponent("addons/installed/orphan-no-manifest", isDirectory: true), withIntermediateDirectories: true)
        XCTAssertThrowsError(try StagedAddonInstaller.listInstalledAddons(dataDir: missMetaData))

        // Multi-chunk (>150 KiB) pseudo-random compressed entry exercises streaming decode
        var bigBytes = [UInt8](repeating: 0, count: 160 * 1024)
        var rng: UInt32 = 0x12345678
        for bi in 0..<bigBytes.count {
            rng = rng &* 1664525 &+ 1013904223
            bigBytes[bi] = UInt8((rng >> 16) & 0xFF)
        }
        let bigData = Data(bigBytes)
        let bigZip = tmp.appendingPathComponent("big_stream.zip")
        try makeMiniZip(entries: [("big.bin", bigData, true, 0, 0)]).write(to: bigZip)
        let bigImp = try ModManager.importModZip(zipURL: bigZip, gameDir: gameDir, manifest: m, modId: "big-stream", availableBytesOverride: 10_000_000)
        let bigOut = try Data(contentsOf: gameDir.appendingPathComponent("mods/big-stream/big.bin"))
        XCTAssertEqual(bigImp.totalBytes, Int64(bigData.count))
        XCTAssertEqual(bigOut, bigData)
    }

    func testWave3D2ControllerAndNetworking() throws {
        // 1. Controller helpers and SDL_GAMECONTROLLERCONFIG
        XCTAssertTrue(ControllerNavProcessor.isSteamVirtualPad(name: "Steam Virtual Gamepad", vendorId: 0x28DE))
        XCTAssertTrue(ControllerNavProcessor.isSteamVirtualPad(name: "Generic Valve Pad", vendorId: 0))
        XCTAssertFalse(ControllerNavProcessor.isSteamVirtualPad(name: "DualSense Wireless Controller", vendorId: 0x054C))

        let emptyPref = ControllerNavProcessor.choosePreferredController([])
        XCTAssertEqual(emptyPref.style, "none")
        XCTAssertEqual(emptyPref.deviceName, "")
        let steamOnly = ControllerNavProcessor.choosePreferredController([("Steam Virtual Gamepad", 0x28DE)])
        XCTAssertEqual(steamOnly.style, "xbox")
        let dsPref = ControllerNavProcessor.choosePreferredController([("Steam Virtual Gamepad", 0x28DE), ("DualSense Wireless Controller", 0x054C)])
        XCTAssertEqual(dsPref.style, "playstation")
        XCTAssertEqual(dsPref.deviceName, "DualSense Wireless Controller")
        let swPref = ControllerNavProcessor.choosePreferredController([("Steam Deck", 0x28DE), ("Pro Controller", 0x057E)])
        XCTAssertEqual(swPref.style, "nintendo")

        let cfgNorm = ControllerNavProcessor.buildSdlGamecontrollerConfig(swapAbxy: false)
        let cfgSwap = ControllerNavProcessor.buildSdlGamecontrollerConfig(swapAbxy: true)
        XCTAssertTrue(cfgNorm.contains("a:b1,b:b0"))
        XCTAssertTrue(cfgSwap.contains("b:b1,a:b0"))
        let merged = ControllerNavProcessor.mergeSdlGamecontrollerConfig(
            existing: "030000004C050000E60C000011010000,Custom DualSense,a:b1,b:b0,\n",
            extra: cfgNorm
        )
        let mergedLines = merged.split(separator: "\n").map(String.init)
        XCTAssertEqual(mergedLines.count, 5)
        XCTAssertEqual(mergedLines.filter { $0.lowercased().hasPrefix("030000004c050000e60c000011010000,") }.count, 1)
        XCTAssertTrue(merged.contains("Custom DualSense"))

        // 2. assembleLaunchPlan SDL injection + UITree showLanAddress & multiplayer tab
        try withTempDir { td in
            let fm = FileManager.default
            let game = td.appendingPathComponent("game", isDirectory: true)
            let data = td.appendingPathComponent("data", isDirectory: true)
            let mDir = td.appendingPathComponent("manifest", isDirectory: true)
            try fm.createDirectory(at: game, withIntermediateDirectories: true)
            try fm.createDirectory(at: data, withIntermediateDirectories: true)
            try fm.createDirectory(at: mDir, withIntermediateDirectories: true)
            for fname in ["launcher.json", "strings.json", "hosting-options.json"] {
                try fm.copyItem(at: demoDir.appendingPathComponent(fname), to: mDir.appendingPathComponent(fname))
            }

            let launcherURL = mDir.appendingPathComponent("launcher.json")
            var mDoc = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: launcherURL)) as? [String: Any])
            var caps = (mDoc["capabilities"] as? [String: Any]) ?? [:]
            caps["controller"] = [
                "enabled": true,
                "injectSdlGamecontrollerConfig": true,
                "sdlSwapAbxySetting": "vsync"
            ]
            mDoc["capabilities"] = caps
            try JSONSerialization.data(withJSONObject: mDoc).write(to: launcherURL)

            let manifest = try ManifestLoader.load(manifestDir: mDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let sess = try RuntimeSession(manifest: manifest, dataDir: data, gameDir: game)
            try sess.setValue("vsync", value: true, save: false)
            let adapterScript = td.appendingPathComponent("sdl_adapter.py")
            let scriptBody = """
            import json, sys
            req = json.loads(sys.stdin.read())
            if req['hook'] == 'build_launch_plan':
                print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {
                    'executable': 'game.bin', 'args': [],
                    'env': {'SDL_GAMECONTROLLERCONFIG': '030000004c050000e60c000011010000,AdapterPad,a:b0,b:b1,'}
                }}))
            else:
                print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {}}))
            """
            try scriptBody.write(to: adapterScript, atomically: true, encoding: .utf8)
            let runner = try GameAdapterRunner(command: ["python3", adapterScript.path], manifestDir: td, platform: "macos", environment: "native")
            let plan = try sess.assembleLaunchPlan(adapterRunner: runner)
            let sdlEnv = plan.env["SDL_GAMECONTROLLERCONFIG"] ?? ""
            XCTAssertTrue(sdlEnv.contains("AdapterPad"))
            XCTAssertTrue(sdlEnv.contains("b:b1,a:b0"))
            XCTAssertEqual(sdlEnv.split(separator: "\n").filter { $0.lowercased().hasPrefix("030000004c050000e60c000011010000,") }.count, 1)

            var tabs = try XCTUnwrap(mDoc["tabs"] as? [[String: Any]])
            tabs[tabs.count - 1]["kind"] = "multiplayer"
            mDoc["tabs"] = tabs
            try JSONSerialization.data(withJSONObject: mDoc).write(to: launcherURL)
            let hostingURL = mDir.appendingPathComponent("hosting-options.json")
            var hDoc = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: hostingURL)) as? [String: Any])
            var sf = (hDoc["sessionFields"] as? [String: Any]) ?? [:]
            sf["showLanAddress"] = true
            hDoc["sessionFields"] = sf
            try JSONSerialization.data(withJSONObject: hDoc).write(to: hostingURL)

            let mMp = try ManifestLoader.load(manifestDir: mDir, platform: "macos", environment: "native", stdCatalogURL: stdURL)
            let sMp = try RuntimeSession(manifest: mMp, dataDir: data, gameDir: game)
            let tree = UITreeBuilder.buildUITree(session: sMp, theme: "light")
            let outTabs = try XCTUnwrap(tree["tabs"] as? [[String: Any]])
            let mpTab = try XCTUnwrap(outTabs.last)
            XCTAssertEqual(mpTab["kind"] as? String, "multiplayer")
            let secs = try XCTUnwrap(mpTab["sections"] as? [[String: Any]])
            XCTAssertEqual(secs.first?["id"] as? String, "browser")
            var ids: [String] = []
            var visOrders: [Int] = []
            var hidOrders: [Int] = []
            var lanCtrl: [String: Any]?
            for sec in secs {
                let ctrls = (sec["controls"] as? [[String: Any]]) ?? []
                for c in ctrls {
                    let cid = (c["id"] as? String) ?? ""
                    let ord = JsonValues.asInt(c["tabOrder"]) ?? -99
                    ids.append(cid)
                    if JsonValues.asBool(c["visible"]) == true {
                        visOrders.append(ord)
                    } else {
                        hidOrders.append(ord)
                    }
                    if cid == "hosting_lan_ip" { lanCtrl = c }
                }
            }
            let saveIdx = try XCTUnwrap(ids.firstIndex(of: "hosting_save_slot"))
            let lanIdx = try XCTUnwrap(ids.firstIndex(of: "hosting_lan_ip"))
            XCTAssertGreaterThan(lanIdx, saveIdx)
            XCTAssertEqual(lanCtrl?["type"] as? String, "info_row")
            XCTAssertEqual(lanCtrl?["value"] as? String, "<LAN_IP>")
            XCTAssertEqual(visOrders, Array(0..<visOrders.count))
            XCTAssertTrue(hidOrders.allSatisfy { $0 == -1 })
        }

        // 3. Packet parsing and error codes
        XCTAssertEqual(PsyNetClient.errorKeyForCode("not_found"), "ui.psynet.room_not_found")
        XCTAssertEqual(PsyNetClient.errorKeyForCode("wrong_game"), "ui.psynet.wrong_game")
        if case .pong(let pub, let tot, let sname, let motd) = PsyNetClient.parseServerPacket("PSYRELAY1|PONG|3|7|Relay Alpha|Welcome") {
            XCTAssertEqual(pub, 3)
            XCTAssertEqual(tot, 7)
            XCTAssertEqual(sname, "Relay Alpha")
            XCTAssertEqual(motd, "Welcome")
        } else {
            XCTFail("Expected .pong")
        }
        if case .invalid = PsyNetClient.parseServerPacket("PSYRELAY1|PONG|bad|2") { } else { XCTFail("Expected .invalid") }
        if case .room(let rGame, let lobby) = PsyNetClient.parseServerPacket("PSYRELAY1|ROOM|ABCD|demo|2|3|8|1|coop|HUB|Alice|My Room|42") {
            XCTAssertEqual(rGame, "demo")
            XCTAssertEqual(lobby.code, "ABCD")
            XCTAssertEqual(lobby.pingMs, 42)
            XCTAssertTrue(lobby.hasPassword)
        } else {
            XCTFail("Expected .room")
        }
        if case .invalid = PsyNetClient.parseServerPacket("PSYRELAY1|ROOM|ABCD|demo|2|9|8|0|coop|HUB|Alice|My Room") { } else { XCTFail("Expected .invalid") }
        if case .notFound(let nfCode) = PsyNetClient.parseServerPacket("PSYRELAY1|NOTFOUND|ZZ-1") {
            XCTAssertEqual(nfCode, "ZZ-1")
        } else {
            XCTFail("Expected .notFound")
        }
        if case .unsupportedGame = PsyNetClient.parseServerPacket("PSYRELAY1|UNSUPPORTED_GAME") { } else { XCTFail("Expected .unsupportedGame") }

        // 4. Loopback UDP mock for pingServer, lookupRoom, checkUdpPortAvailable
        #if canImport(Darwin)
        let udpType = SOCK_DGRAM
        #else
        let udpType = Int32(SOCK_DGRAM.rawValue)
        #endif
        let srvFd = socket(AF_INET, udpType, 0)
        XCTAssertGreaterThanOrEqual(srvFd, 0)
        var bindAddr = sockaddr_in()
        bindAddr.sin_family = sa_family_t(AF_INET)
        bindAddr.sin_port = 0
        bindAddr.sin_addr.s_addr = inet_addr("127.0.0.1")
        let bound = withUnsafePointer(to: &bindAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                #if canImport(Darwin)
                Darwin.bind(srvFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                #else
                Glibc.bind(srvFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                #endif
            }
        }
        XCTAssertEqual(bound, 0)
        var tv = timeval(tv_sec: 0, tv_usec: 100_000)
        setsockopt(srvFd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
        var actualAddr = sockaddr_in()
        var addrLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &actualAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                getsockname(srvFd, sa, &addrLen)
            }
        }
        let srvPort = Int(UInt16(bigEndian: actualAddr.sin_port))
        let stopLock = NSLock()
        var stopSrv = false
        let srvDone = expectation(description: "wave3d2 relay mock done")
        DispatchQueue.global().async {
            var buf = [UInt8](repeating: 0, count: 1024)
            while true {
                stopLock.lock()
                let shouldStop = stopSrv
                stopLock.unlock()
                if shouldStop { break }
                var remote = sockaddr_storage()
                var rlen = socklen_t(MemoryLayout<sockaddr_storage>.size)
                let n = withUnsafeMutablePointer(to: &remote) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        recvfrom(srvFd, &buf, buf.count, 0, sa, &rlen)
                    }
                }
                if n <= 0 { continue }
                let msg = String(decoding: buf[0..<n], as: UTF8.self)
                let parts = msg.split(separator: "|", omittingEmptySubsequences: false).map(String.init)
                guard parts.count >= 3, parts[0] == "PSYRELAY1" else { continue }
                var reply: String?
                if parts[1] == "PING" {
                    reply = parts[2] == "demo" ? "PSYRELAY1|PONG|2|5|Mock Relay|Hi" : "PSYRELAY1|UNSUPPORTED_GAME|\(parts[2])"
                } else if parts[1] == "LOOKUP3", parts.count >= 4 {
                    if parts.count == 4 { reply = "PSYRELAY1|LIST_CHALLENGE|123-456" }
                    else if parts[3] == "GOOD1" { reply = "PSYRELAY1|ROOM|GOOD1|demo|1|2|8|0|coop|HUB|Host|Nice|15" }
                    else if parts[3] == "WRONG1" { reply = "PSYRELAY1|ROOM|WRONG1|other|1|2|8|0|coop|HUB|Host|Other|15" }
                    else if parts[3] == "OLDVER" { reply = "PSYRELAY1|ROOM|OLDVER|demo|9|2|8|0|coop|HUB|Host|Old|15" }
                    else { reply = "PSYRELAY1|NOTFOUND|\(parts[3])" }
                }
                if let r = reply {
                    let bytes = Array(r.utf8)
                    _ = bytes.withUnsafeBytes { bptr in
                        withUnsafePointer(to: &remote) { rptr in
                            rptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                                sendto(srvFd, bptr.baseAddress, bytes.count, 0, sa, rlen)
                            }
                        }
                    }
                }
            }
            srvDone.fulfill()
        }

        let pOk = PsyNetClient.pingServer(host: "127.0.0.1", port: srvPort, gameId: "demo", timeoutSeconds: 1.0)
        XCTAssertTrue(pOk.ok)
        XCTAssertEqual(pOk.publicRooms, 2)
        XCTAssertEqual(pOk.serverName, "Mock Relay")
        let pBad = PsyNetClient.pingServer(host: "127.0.0.1", port: srvPort, gameId: "nope", timeoutSeconds: 1.0)
        XCTAssertFalse(pBad.ok)
        XCTAssertEqual(pBad.errorCode, "unsupported_game")

        let lOk = PsyNetClient.lookupRoom(host: "127.0.0.1", port: srvPort, gameId: "demo", roomCode: "GOOD1", timeoutSeconds: 1.0, protocolVersion: 1)
        XCTAssertTrue(lOk.ok)
        XCTAssertEqual(lOk.lobby?.isCompatible, true)
        let lOld = PsyNetClient.lookupRoom(host: "127.0.0.1", port: srvPort, gameId: "demo", roomCode: "OLDVER", timeoutSeconds: 1.0, protocolVersion: 1)
        XCTAssertTrue(lOld.ok)
        XCTAssertEqual(lOld.lobby?.isCompatible, false)
        let lNf = PsyNetClient.lookupRoom(host: "127.0.0.1", port: srvPort, gameId: "demo", roomCode: "MISS1", timeoutSeconds: 1.0, protocolVersion: 1)
        XCTAssertFalse(lNf.ok)
        XCTAssertEqual(lNf.errorCode, "not_found")
        let lWg = PsyNetClient.lookupRoom(host: "127.0.0.1", port: srvPort, gameId: "demo", roomCode: "WRONG1", timeoutSeconds: 1.0, protocolVersion: 1)
        XCTAssertFalse(lWg.ok)
        XCTAssertEqual(lWg.errorCode, "wrong_game")

        XCTAssertEqual(PsyNetClient.checkUdpPortAvailable(port: 0).errorCode, "invalid_port")
        XCTAssertEqual(PsyNetClient.checkUdpPortAvailable(port: 70000).errorCode, "invalid_port")
        let busy = PsyNetClient.checkUdpPortAvailable(port: srvPort, host: "127.0.0.1")
        XCTAssertFalse(busy.available)
        XCTAssertEqual(busy.errorCode, "port_in_use")

        stopLock.lock()
        stopSrv = true
        stopLock.unlock()
        wait(for: [srvDone], timeout: 2.0)
        close(srvFd)
        XCTAssertTrue(PsyNetClient.checkUdpPortAvailable(port: srvPort, host: "127.0.0.1").available)
        XCTAssertEqual(PsyNetClient.pingServer(host: "127.0.0.1", port: srvPort, gameId: "demo", timeoutSeconds: 0.15).errorCode, "offline")

        // 5. probeUdpHost invalid, silent, ok, refused
        XCTAssertEqual(PsyNetClient.probeUdpHost(host: "127.0.0.1", port: 12345, requestHex: "zz").statusCode, "invalid_address")
        XCTAssertFalse(PsyNetClient.probeUdpHost(host: "127.0.0.1", port: srvPort, requestHex: "deadbeef", timeoutMs: 200).reachable)
        let echoFd = socket(AF_INET, udpType, 0)
        XCTAssertGreaterThanOrEqual(echoFd, 0)
        var eAddr = sockaddr_in()
        eAddr.sin_family = sa_family_t(AF_INET)
        eAddr.sin_port = 0
        eAddr.sin_addr.s_addr = inet_addr("127.0.0.1")
        let eBound = withUnsafePointer(to: &eAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                #if canImport(Darwin)
                Darwin.bind(echoFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                #else
                Glibc.bind(echoFd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                #endif
            }
        }
        XCTAssertEqual(eBound, 0)
        setsockopt(echoFd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))
        var eActual = sockaddr_in()
        var eLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &eActual) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                getsockname(echoFd, sa, &eLen)
            }
        }
        let echoPort = Int(UInt16(bigEndian: eActual.sin_port))
        var stopEcho = false
        let echoDone = expectation(description: "wave3d2 echo mock done")
        DispatchQueue.global().async {
            var buf = [UInt8](repeating: 0, count: 256)
            while true {
                stopLock.lock()
                let done = stopEcho
                stopLock.unlock()
                if done { break }
                var remote = sockaddr_storage()
                var rlen = socklen_t(MemoryLayout<sockaddr_storage>.size)
                let n = withUnsafeMutablePointer(to: &remote) { ptr in
                    ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                        recvfrom(echoFd, &buf, buf.count, 0, sa, &rlen)
                    }
                }
                if n <= 0 { continue }
                let outBytes: [UInt8] = (n == 4 && Array(buf[0..<4]) == [0xDE, 0xAD, 0xBE, 0xEF]) ? [0xCA, 0xFE, 0x01] : [0x00, 0x99]
                _ = outBytes.withUnsafeBytes { bptr in
                    withUnsafePointer(to: &remote) { rptr in
                        rptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                            sendto(echoFd, bptr.baseAddress, outBytes.count, 0, sa, rlen)
                        }
                    }
                }
            }
            echoDone.fulfill()
        }
        let prOk = PsyNetClient.probeUdpHost(host: "127.0.0.1", port: echoPort, requestHex: "deadbeef", responsePrefixHex: "cafe", timeoutMs: 500)
        XCTAssertTrue(prOk.reachable)
        XCTAssertEqual(prOk.statusCode, "ok")
        let prRef = PsyNetClient.probeUdpHost(host: "127.0.0.1", port: echoPort, requestHex: "0102", responsePrefixHex: "cafe", timeoutMs: 250)
        XCTAssertTrue(prRef.reachable)
        XCTAssertEqual(prRef.statusCode, "refused")
        stopLock.lock()
        stopEcho = true
        stopLock.unlock()
        wait(for: [echoDone], timeout: 2.0)
        close(echoFd)

        // 6. parseLanBeacon and LanBeaconScanner
        let bVl7 = try XCTUnwrap(PsyNetClient.parseLanBeacon("BT1|27777|1|4|coop|HUB|Alice", senderIp: "192.168.1.10", prefix: "BT1", format: "version_last", protocolVersion: 1))
        XCTAssertEqual(bVl7.version, 1)
        XCTAssertTrue(bVl7.isLan)
        XCTAssertTrue(bVl7.isCompatible)
        let bVl10 = try XCTUnwrap(PsyNetClient.parseLanBeacon("BT1|27777|2|4|coop|HUB|Alice|1|Room|3", senderIp: "192.168.1.10", prefix: "BT1", format: "version_last", protocolVersion: 2))
        XCTAssertEqual(bVl10.version, 3)
        XCTAssertTrue(bVl10.hasPassword)
        XCTAssertFalse(bVl10.isCompatible)
        let bVf9 = try XCTUnwrap(PsyNetClient.parseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|0", senderIp: "10.0.0.5", prefix: "DC1", format: "version_first", protocolVersion: 2))
        XCTAssertEqual(bVf9.version, 2)
        XCTAssertTrue(bVf9.isCompatible)
        let bVf10 = try XCTUnwrap(PsyNetClient.parseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|1|BobRoom", senderIp: "10.0.0.5", prefix: "DC1", format: "version_first", protocolVersion: 2))
        XCTAssertEqual(bVf10.serverName, "BobRoom")
        XCTAssertNil(PsyNetClient.parseLanBeacon("OTHER|27777|1|4|coop|HUB|Alice", senderIp: "192.168.1.10", prefix: "BT1", format: "version_last"))
        XCTAssertNil(PsyNetClient.parseLanBeacon("DC1|2|27778|1|4|coop\u{01}|HUB|Bob|0", senderIp: "10.0.0.5", prefix: "DC1", format: "version_first"))
        XCTAssertNil(PsyNetClient.parseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|maybe", senderIp: "10.0.0.5", prefix: "DC1", format: "version_first"))

        let scanner = LanBeaconScanner(port: 27779, prefix: "BT1", format: "version_last", ttlSeconds: 5.0, protocolVersion: 1, localSubnet24: "192.168.1")
        scanner.feedPacket("BT1|27777|1|4|coop|HUB|SameHost", senderIp: "10.0.0.9", now: 10.0)
        scanner.feedPacket("BT1|27777|1|4|coop|HUB|SameHost", senderIp: "192.168.1.44", now: 10.5)
        scanner.feedPacket("BT1|27777|2|4|coop|HUB|SameHost", senderIp: "10.0.0.9", now: 11.0)
        let rooms = scanner.poll(now: 11.5)
        XCTAssertEqual(rooms.count, 1)
        XCTAssertEqual(rooms[0].hostIp, "192.168.1.44")
        XCTAssertEqual(rooms[0].players, 2)
        scanner.feedPacket("BT1|27778|1|4|coop|HUB|Other", senderIp: "172.16.0.2", now: 20.0)
        scanner.feedPacket("BT1|27778|1|4|coop|HUB|Other", senderIp: "172.17.0.3", now: 21.5)
        XCTAssertEqual(scanner.poll(now: 22.0).first(where: { $0.hostName == "Other" })?.hostIp, "172.16.0.2")
        XCTAssertEqual(scanner.poll(now: 30.0).count, 0)
        for i in 0..<(PsyNetClient.maxRooms + 10) {
            scanner.feedPacket("BT1|\(20000 + i)|1|4|coop|HUB|Host\(i)", senderIp: "192.168.2.\(1 + (i % 200))", now: 40.0 + Double(i) * 0.01)
        }
        XCTAssertEqual(scanner.poll(now: 42.0).count, PsyNetClient.maxRooms)
    }
}
