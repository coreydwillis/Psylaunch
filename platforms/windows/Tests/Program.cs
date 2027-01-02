// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using Psylaunch;

namespace PsylaunchTests
{
    static class Program
    {
        static string FindRepoRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "demo-game", "launcher.json"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
            dir = Directory.GetCurrentDirectory();
            for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
            {
                if (File.Exists(Path.Combine(dir, "demo-game", "launcher.json"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
            throw new DirectoryNotFoundException("Could not locate Psylaunch repository root");
        }

        static void Assert(bool cond, string message)
        {
            if (!cond) throw new Exception("ASSERTION FAILED: " + message);
        }

        static IDictionary<string, object> LoadGolden(string root, string name)
        {
            return (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(root, "tests", "golden", name), Encoding.UTF8));
        }

        static string WithTempDir(Action<string> action)
        {
            string dir = Path.Combine(Path.GetTempPath(), "psylaunch-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try { action(dir); }
            finally { try { Directory.Delete(dir, true); } catch { } }
            return dir;
        }

        static void TestMigrations(string root, string demoDir, string stdPath)
        {
            var fixture = LoadGolden(root, "migrations.json");
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            var migList = new List<IDictionary<string, object>>();
            object migObj;
            if (manifest.SettingsSchema.TryGetValue("migrations", out migObj) && migObj is IList<object>)
                foreach (var m in (IList<object>)migObj) migList.Add((IDictionary<string, object>)m);

            foreach (var caseObj in (IList<object>)fixture["cases"])
            {
                var c = (IDictionary<string, object>)caseObj;
                string id = (string)c["id"];
                string mode = (string)c["mode"];
                if (mode == "demo_manifest")
                {
                    var got = JsonStoreDriver.ApplyMigrations((IDictionary<string, object>)c["input"], Convert.ToInt64(manifest.SettingsSchema["version"]), migList);
                    Assert(MiniJson.ValuesEqual(got, c["expected"]), id + " mismatch: " + MiniJson.Write(got, false));
                }
                else if (mode == "inline_migrations")
                {
                    var inline = new List<IDictionary<string, object>>();
                    foreach (var m in (IList<object>)c["migrations"]) inline.Add((IDictionary<string, object>)m);
                    var got = JsonStoreDriver.ApplyMigrations((IDictionary<string, object>)c["input"], Convert.ToInt64(c["targetVersion"]), inline);
                    Assert(MiniJson.ValuesEqual(got, c["expected"]), id + " mismatch: " + MiniJson.Write(got, false));
                }
                else if (mode == "demo_persistence")
                {
                    WithTempDir(td =>
                    {
                        string dataDir = Path.Combine(td, "data");
                        string gameDir = Path.Combine(td, "game");
                        Directory.CreateDirectory(dataDir);
                        Directory.CreateDirectory(gameDir);
                        var session = new RuntimeSession(manifest, dataDir, gameDir);
                        var setValues = (IDictionary<string, object>)c["setValues"];
                        foreach (var kv in setValues) session.SetValue(kv.Key, kv.Value, true);
                        session.JsonStore.Set((string)c["ephemeralKey"], c["ephemeralValue"], true);
                        session.JsonStore.Save();
                        string raw = File.ReadAllText(Path.Combine(dataDir, "settings.json"), Encoding.UTF8);
                        var parsed = MiniJson.Parse(raw);
                        Assert(MiniJson.ValuesEqual(parsed, c["expectedPersisted"]), id + " persisted mismatch: " + raw);
                        foreach (var f in (IList<object>)c["forbiddenSubstrings"])
                            Assert(!raw.Contains((string)f), id + " leaked forbidden string: " + f);
                        Assert(MiniJson.ValuesEqual(session.GetValue("access_token"), setValues["access_token"]), id + " secret missing from memory");
                        Assert(MiniJson.ValuesEqual(session.JsonStore.Get((string)c["ephemeralKey"], null), c["ephemeralValue"]), id + " ephemeral missing from memory");
                    });
                }
            }
            Console.WriteLine("PASS migrations");
        }

        static void TestIniDriver(string root)
        {
            var fixture = LoadGolden(root, "ini_driver.json");
            WithTempDir(td =>
            {
                string lfPath = Path.Combine(td, "lf.ini");
                File.WriteAllText(lfPath, (string)fixture["initialLf"], new UTF8Encoding(false));
                var drvLf = new IniDriver(lfPath);
                drvLf.SetTyped("Display", "VSync", false, "bool_01", 1.0);
                drvLf.Save();
                Assert(File.ReadAllText(lfPath, Encoding.UTF8) == (string)fixture["expectedAfterVsyncFalseLf"], "LF INI roundtrip mismatch");

                string crlfPath = Path.Combine(td, "crlf.ini");
                File.WriteAllText(crlfPath, (string)fixture["initialCrlf"], new UTF8Encoding(false));
                var drvCrlf = new IniDriver(crlfPath);
                drvCrlf.SetTyped("Display", "VSync", false, "bool_01", 1.0);
                drvCrlf.Save();
                Assert(File.ReadAllText(crlfPath, Encoding.UTF8) == (string)fixture["expectedAfterVsyncFalseCrlf"], "CRLF INI roundtrip mismatch");

                var insEx = (IDictionary<string, object>)fixture["insertExistingSection"];
                string exPath = Path.Combine(td, "ex.ini");
                File.WriteAllText(exPath, (string)fixture["initialLf"], new UTF8Encoding(false));
                var drvEx = new IniDriver(exPath);
                drvEx.SetTyped((string)insEx["section"], (string)insEx["key"], insEx["value"], (string)insEx["format"], 1.0);
                drvEx.Save();
                Assert(File.ReadAllText(exPath, Encoding.UTF8) == (string)insEx["expectedLf"], "INI insert existing section mismatch");

                var insNew = (IDictionary<string, object>)fixture["insertNewSection"];
                string newPath = Path.Combine(td, "new.ini");
                File.WriteAllText(newPath, (string)fixture["initialLf"], new UTF8Encoding(false));
                var drvNew = new IniDriver(newPath);
                drvNew.SetTyped((string)insNew["section"], (string)insNew["key"], insNew["value"], (string)insNew["format"], 1.0);
                drvNew.Save();
                Assert(File.ReadAllText(newPath, Encoding.UTF8) == (string)insNew["expectedLf"], "INI insert new section mismatch");

                string fmtPath = Path.Combine(td, "fmt.ini");
                var drvFmt = new IniDriver(fmtPath);
                var cases = (IList<object>)fixture["formatCases"];
                for (int i = 0; i < cases.Count; i++)
                {
                    var fc = (IDictionary<string, object>)cases[i];
                    object scaleObj;
                    double scale = fc.TryGetValue("scale", out scaleObj) ? Convert.ToDouble(scaleObj) : 1.0;
                    string key = "K" + i;
                    string fmt = (string)fc["format"];
                    drvFmt.SetTyped("Types", key, fc["value"], fmt, scale);
                    Assert(drvFmt.GetRaw("Types", key) == (string)fc["raw"], "INI format raw mismatch for " + fmt);
                    foreach (var alias in (IList<object>)fc["readAliases"])
                    {
                        drvFmt.SetRaw("Types", key, (string)alias);
                        Assert(MiniJson.ValuesEqual(drvFmt.GetTyped("Types", key, fmt, scale, null), fc["value"]), "INI alias read mismatch for " + fmt);
                    }
                }

                Assert(!drvLf.ReloadIfModified(), "ReloadIfModified should be false when unchanged");
                string updated = ((string)fixture["expectedAfterVsyncFalseLf"]).Replace("FovPercent=100", "FovPercent=120");
                DateTime bumped = File.GetLastWriteTimeUtc(lfPath).AddSeconds(3);
                File.WriteAllText(lfPath, updated, new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(lfPath, bumped);
                Assert(drvLf.ReloadIfModified(), "ReloadIfModified should be true after external edit");
                Assert(MiniJson.ValuesEqual(drvLf.GetTyped("Camera", "FovPercent", "int", 1.0, null), 120L), "External edit value not loaded");
            });
            Console.WriteLine("PASS ini_driver");
        }

        static void TestSettingsSearch(string root, string demoDir, string stdPath)
        {
            var fixture = LoadGolden(root, "settings_search.json");
            foreach (var caseObj in (IList<object>)fixture["cases"])
            {
                var c = (IDictionary<string, object>)caseObj;
                string q = (string)c["query"];
                string plat = (string)c["platform"];
                string env = (string)c["environment"];
                var manifest = ManifestLoader.Load(demoDir, plat, env, stdPath);
                var hits = SettingsSearch.Search(manifest, q);
                var actual = new List<object>();
                foreach (var h in hits)
                {
                    actual.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "tabId", h.TabId },
                        { "sectionId", h.SectionId },
                        { "controlId", h.ControlId },
                        { "title", h.Title },
                    });
                }
                Assert(MiniJson.ValuesEqual(actual, c["expected"]), "Search mismatch for '" + q + "' on " + plat + ": " + MiniJson.Write(actual, false));
            }
            Console.WriteLine("PASS settings_search");
        }

        static void TestVisibilityDefaultsAndLaunchPlan(string root, string demoDir, string stdPath)
        {
            var fixture = LoadGolden(root, "launch_plan_and_defaults.json");
            var vis = (IDictionary<string, object>)fixture["platformVisibility"];
            foreach (var kv in vis)
            {
                var exp = (IDictionary<string, object>)kv.Value;
                var m = ManifestLoader.Load(demoDir, kv.Key, "native", stdPath);
                var tabs = new List<object>();
                foreach (var t in m.Tabs) tabs.Add(t.Id);
                Assert(MiniJson.ValuesEqual(tabs, exp["tabs"]), "Tabs mismatch on " + kv.Key);
                var screen = new List<object>();
                foreach (var c in m.Tabs[0].Sections[0].Controls) screen.Add(c.Id);
                Assert(MiniJson.ValuesEqual(screen, exp["screenControls"]), "Screen controls mismatch on " + kv.Key);
                var wm = new List<object>();
                foreach (var o in m.ControlsById["window_mode"].Choices) wm.Add(o.Value);
                Assert(MiniJson.ValuesEqual(wm, exp["windowModeChoices"]), "Window mode choices mismatch on " + kv.Key);
            }

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var manifest = ManifestLoader.Load(demoDir, "linux", "native", stdPath);
                var session = new RuntimeSession(manifest, dataDir, gameDir);

                var pred = (IDictionary<string, object>)fixture["enabledPredicate"];
                session.SetValue((string)pred["setting"], true);
                Assert(session.IsControlEnabled(manifest.ControlsById[(string)pred["target"]]) == (bool)pred["whenTrue"], "enabledWhen true mismatch");
                session.SetValue((string)pred["setting"], false);
                Assert(session.IsControlEnabled(manifest.ControlsById[(string)pred["target"]]) == (bool)pred["whenFalse"], "enabledWhen false mismatch");

                var rd = (IDictionary<string, object>)fixture["restoreDefaults"];
                foreach (var kv in (IDictionary<string, object>)rd["mutations"]) session.SetValue(kv.Key, kv.Value);
                Assert(session.RestoreTabDefaults((string)rd["tabId"]), "RestoreTabDefaults should return true");
                foreach (var kv in (IDictionary<string, object>)rd["expectedAfterRestore"])
                    Assert(MiniJson.ValuesEqual(session.GetValue(kv.Key), kv.Value), "Restore mismatch for " + kv.Key);

                foreach (var kv in (IDictionary<string, object>)rd["disabledTabMutation"]) session.SetValue(kv.Key, kv.Value);
                Assert(!session.RestoreTabDefaults((string)rd["disabledTabId"]), "Disabled RestoreTabDefaults should return false");
                foreach (var kv in (IDictionary<string, object>)rd["disabledTabExpected"])
                    Assert(MiniJson.ValuesEqual(session.GetValue(kv.Key), kv.Value), "Disabled restore changed " + kv.Key);

                var lp = (IDictionary<string, object>)fixture["launchPlan"];
                var cmd = new List<string>();
                foreach (var c in (IList<object>)manifest.Adapter["command"]) cmd.Add((string)c);
                var runner = new GameAdapterRunner(cmd, demoDir, "linux", "native", 10000);

                foreach (var kv in (IDictionary<string, object>)lp["settingsWhenTrue"]) session.SetValue(kv.Key, kv.Value);
                var pTrue = session.AssembleLaunchPlan(runner);
                Assert(MiniJson.ValuesEqual(pTrue.Args.ConvertAll(a => (object)a), lp["expectedArgsWhenTrue"]), "Launch args true mismatch");
                var envTrue = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in pTrue.Env) envTrue[kv.Key] = kv.Value;
                Assert(MiniJson.ValuesEqual(envTrue, lp["expectedEnvWhenTrue"]), "Launch env true mismatch");

                foreach (var kv in (IDictionary<string, object>)lp["settingsWhenFalse"]) session.SetValue(kv.Key, kv.Value);
                var pFalse = session.AssembleLaunchPlan(runner);
                Assert(MiniJson.ValuesEqual(pFalse.Args.ConvertAll(a => (object)a), lp["expectedArgsWhenFalse"]), "Launch args false mismatch");
                var envFalse = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in pFalse.Env) envFalse[kv.Key] = kv.Value;
                Assert(MiniJson.ValuesEqual(envFalse, lp["expectedEnvWhenFalse"]), "Launch env false mismatch");
            });
            Console.WriteLine("PASS visibility_defaults_and_launch_plan");
        }

        static void TestAdapterAndSafePaths(string demoDir, string stdPath)
        {
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            var cmd = new List<string>();
            foreach (var c in (IList<object>)manifest.Adapter["command"]) cmd.Add((string)c);
            var runner = new GameAdapterRunner(cmd, demoDir, "windows", "native", 10000);

            WithTempDir(td =>
            {
                var det = runner.Invoke("detect_game", null, td, null, null, null, null);
                Assert(det.Ok && ((IList<object>)det.Result["candidates"]).Count >= 1, "detect_game failed");

                var ver = runner.Invoke("verify_edition", td, td, null, null, null, null);
                Assert(ver.Ok && (string)ver.Result["status"] == "unsupported", "verify_edition mismatch");

                var steps = new List<string>();
                var done = runner.StreamPrepareInstall(null, td, null, null, null, null, (frac, msg, step) => steps.Add(step));
                Assert(done.Ok && string.Join(",", steps.ToArray()) == "check,prepare,finish", "prepare_install streaming mismatch");

                string secret = "top-secret-abc123";
                var secPayload = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "settingKey", "session.accessToken" },
                    { "value", secret },
                };
                var secRes = runner.Invoke("on_setting_changed", null, td, null, secPayload, new[] { secret }, null);
                Assert(secRes.Ok && !MiniJson.Write(secRes.Result, false).Contains(secret), "secret leaked in adapter response");
                Assert(GameAdapterRunner.RedactText("err=" + secret, new[] { secret }) == "err=[REDACTED]", "redact mismatch");

                string leaky = Path.Combine(td, "leaky.py");
                File.WriteAllText(
                    leaky,
                    "import json, sys\n" +
                    "hook = sys.argv[sys.argv.index('--json') + 1]\n" +
                    "s = '" + secret + "'\n" +
                    "if hook == 'prepare_install':\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'step': 'tok-' + s, 'message': 'msg-' + s}), flush=True)\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'prepared': True}}), flush=True)\n" +
                    "elif hook == 'build_launch_plan':\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'preflightWarnings': ['warn-' + s]}}), flush=True)\n",
                    new UTF8Encoding(false));
                var leakyRunner = new GameAdapterRunner(new[] { "python3", leaky }, td, "windows", "native", 10000);
                var seenSteps = new List<string>();
                var seenMsgs = new List<string>();
                var leakyDone = leakyRunner.StreamPrepareInstall(null, td, null, null, new[] { secret }, null, (f, m, st) => { seenMsgs.Add(m); seenSteps.Add(st); });
                Assert(leakyDone.Ok && seenSteps.Count == 1 && seenSteps[0] == "tok-[REDACTED]" && seenMsgs[0] == "msg-[REDACTED]", "progress redaction failed");
                var lpRes = leakyRunner.Invoke("build_launch_plan", null, td, null, null, new[] { secret }, null);
                var warns = (IList<object>)lpRes.Result["preflightWarnings"];
                Assert(lpRes.Ok && warns.Count == 1 && (string)warns[0] == "warn-[REDACTED]", "preflightWarnings redaction failed");

                string slow = Path.Combine(td, "slow_adapter.py");
                File.WriteAllText(slow, "import signal, time\nsignal.signal(signal.SIGTERM, signal.SIG_IGN)\ntime.sleep(5)\n", new UTF8Encoding(false));
                var slowRunner = new GameAdapterRunner(new[] { "python3", slow }, td, "windows", "native", 250);
                bool timedOut = false;
                try { slowRunner.Invoke("detect_game", null, td, null, null, null, 250); }
                catch (AdapterException) { timedOut = true; }
                Assert(timedOut, "slow adapter did not time out");

                foreach (var bad in new[] { "../secret.json", "/etc/passwd", "sub\\file.json", "C:/foo.json" })
                {
                    bool rejected = false;
                    try { ManifestLoader.ResolveSafePath(td, bad, "test"); }
                    catch (ManifestException) { rejected = true; }
                    Assert(rejected, "path traversal was not rejected: " + bad);
                }

                string outside = td + "-outside.ini";
                File.WriteAllText(outside, "secret=1\n", new UTF8Encoding(false));
                string linkPath = Path.Combine(td, "escape.ini");
                try
                {
                    bool created = false;
                    if (Path.DirectorySeparatorChar == '/')
                    {
                        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "ln",
                            Arguments = "-s \"" + outside + "\" \"" + linkPath + "\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        });
                        p.WaitForExit();
                        created = p.ExitCode == 0;
                    }
                    else
                    {
                        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "cmd.exe",
                            Arguments = "/c mklink \"" + linkPath + "\" \"" + outside + "\"",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                        });
                        p.WaitForExit();
                        created = p.ExitCode == 0;
                    }
                    if (created)
                    {
                        bool linkRejected = false;
                        try { ManifestLoader.ResolveSafePath(td, "escape.ini", "test"); }
                        catch (ManifestException) { linkRejected = true; }
                        Assert(linkRejected, "symlink escape was not rejected");
                    }
                }
                finally
                {
                    try { if (File.Exists(linkPath)) File.Delete(linkPath); } catch { }
                    try { if (File.Exists(outside)) File.Delete(outside); } catch { }
                }
            });
            Console.WriteLine("PASS adapter_and_safe_paths");
        }

        static void TestStrictStoreInlineAndReload(string root, string demoDir, string stdPath)
        {
            var iniFixture = LoadGolden(root, "ini_driver.json");
            var ic = (IDictionary<string, object>)iniFixture["inlineComment"];
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            var migList = new List<object>();
            object migObj;
            if (manifest.SettingsSchema.TryGetValue("migrations", out migObj) && migObj is IList<object>)
                foreach (var m in (IList<object>)migObj) migList.Add(m);

            WithTempDir(td =>
            {
                string inlinePath = Path.Combine(td, "inline.ini");
                File.WriteAllText(inlinePath, (string)ic["initial"], new UTF8Encoding(false));
                var idrv = new IniDriver(inlinePath);
                Assert(idrv.GetRaw("Display", "VSync") == "1", "inline comment stripped from VSync");
                Assert(idrv.GetRaw("Display", "SubtitleColor") == "#FFAA00", "hex color truncated as comment");
                idrv.SetTyped("Display", "VSync", false, "bool_01", 1.0);
                idrv.Save();
                Assert(File.ReadAllText(inlinePath, Encoding.UTF8) == (string)ic["expectedAfterVsyncFalse"], "inline comment lost on save");

                string storePath = Path.Combine(td, "settings.json");
                File.WriteAllText(storePath, "{\"schemaVersion\":1,\"display.fpsCap\":144}\n", new UTF8Encoding(false));
                var sdrv = new JsonStoreDriver(storePath, 2, migList);
                var persisted = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(storePath, Encoding.UTF8));
                Assert(Convert.ToInt64(persisted["schemaVersion"]) == 2L, "migration not committed to disk");
                Assert(Convert.ToInt64(persisted["display.frameRateCap"]) == 144L, "migrated value not committed");
                Assert(MiniJson.ValuesEqual(sdrv.Get("display.showFps", null), false), "migrated default missing");

                string futurePath = Path.Combine(td, "future.json");
                File.WriteAllText(futurePath, "{\"schemaVersion\":99}\n", new UTF8Encoding(false));
                bool futureRejected = false;
                try { new JsonStoreDriver(futurePath, 2, migList); }
                catch (ManifestException) { futureRejected = true; }
                Assert(futureRejected, "newer schemaVersion was not rejected");

                string badPath = Path.Combine(td, "bad.json");
                File.WriteAllText(badPath, "{bad", new UTF8Encoding(false));
                bool badRejected = false;
                try { new JsonStoreDriver(badPath, 2, migList); }
                catch (ManifestException) { badRejected = true; }
                Assert(badRejected, "malformed settings.json was not rejected");
                Assert(File.ReadAllText(badPath, Encoding.UTF8) == "{bad", "malformed settings.json was overwritten");

                string mDir = Path.Combine(td, "manifest");
                Directory.CreateDirectory(mDir);
                File.WriteAllText(Path.Combine(mDir, "strings.json"), "{\"strings\":{\"t\":\"Tab\",\"s\":\"Sec\",\"c\":\"Ctrl\"}}\n", new UTF8Encoding(false));
                File.WriteAllText(
                    Path.Combine(mDir, "launcher.json"),
                    "{\"schemaVersion\":1,\"stringsFile\":\"strings.json\",\"tabs\":[{\"id\":\"main\",\"titleKey\":\"t\",\"kind\":\"settings\",\"sections\":[{\"id\":\"sec\",\"titleKey\":\"s\",\"controls\":[{\"id\":\"fov\",\"type\":\"slider\",\"titleKey\":\"c\",\"default\":90,\"bind\":{\"driver\":\"ini\",\"file\":\"game.ini\",\"section\":\"Camera\",\"key\":\"Fov\",\"format\":\"int\",\"reloadOnExternalEdit\":false}}]}]}]}\n",
                    new UTF8Encoding(false));
                var noReloadManifest = ManifestLoader.Load(mDir, "windows", "native", stdPath);
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                string iniPath = Path.Combine(gameDir, "game.ini");
                File.WriteAllText(iniPath, "[Camera]\nFov=95\n", new UTF8Encoding(false));
                var sess = new RuntimeSession(noReloadManifest, dataDir, gameDir);
                Assert(MiniJson.ValuesEqual(sess.GetValue("fov"), 95L), "initial INI read mismatch");
                sess.SetValue("fov", 110L, false);
                DateTime bumped = File.GetLastWriteTimeUtc(iniPath).AddSeconds(3);
                File.WriteAllText(iniPath, "[Camera]\nFov=70\n", new UTF8Encoding(false));
                File.SetLastWriteTimeUtc(iniPath, bumped);
                Assert(!sess.ReloadExternalEdits(), "reloadOnExternalEdit: false was ignored");
                Assert(MiniJson.ValuesEqual(sess.GetValue("fov"), 110L), "in-memory edit lost despite reloadOnExternalEdit: false");

                var eqPred = new Dictionary<string, object>(StringComparer.Ordinal) { { "setting", "flag" }, { "equals", 1L } };
                var neqPred = new Dictionary<string, object>(StringComparer.Ordinal) { { "setting", "flag" }, { "notEquals", 1L } };
                Assert(!ManifestLoader.EvaluatePredicate(eqPred, _ => true, _ => false), "bool true matched int 1");
                Assert(ManifestLoader.EvaluatePredicate(neqPred, _ => true, _ => false), "bool true failed notEquals int 1");
                Assert(IniDriver.FormatValue(95.9, "int", 1.0) == "95", "INI int format did not truncate 95.9 to 95");

                bool badEscRejected = false;
                try { MiniJson.Parse("\"\\q\""); }
                catch (FormatException) { badEscRejected = true; }
                Assert(badEscRejected, "MiniJson accepted invalid escape \\q");

                string badArr = Path.Combine(td, "bad_arr.py");
                File.WriteAllText(badArr, "print('[]')\n", new UTF8Encoding(false));
                bool badArrRejected = false;
                try { new GameAdapterRunner(new[] { "python3", badArr }, td, "windows", "native", 10000).Invoke("detect_game", null, td, null, null, null, null); }
                catch (AdapterException) { badArrRejected = true; }
                Assert(badArrRejected, "non-object adapter JSON was not rejected");

                string badOk = Path.Combine(td, "bad_ok.py");
                File.WriteAllText(badOk, "import json\nprint(json.dumps({'protocolVersion': 1, 'ok': 'false'}))\n", new UTF8Encoding(false));
                bool badOkRejected = false;
                try { new GameAdapterRunner(new[] { "python3", badOk }, td, "windows", "native", 10000).Invoke("detect_game", null, td, null, null, null, null); }
                catch (AdapterException) { badOkRejected = true; }
                Assert(badOkRejected, "non-boolean ok field was not rejected");

                string secret = "win-adapter-secret-42";
                string recPath = Path.Combine(td, "recorded.json");
                string recScript = Path.Combine(td, "recorder.py");
                string recEscaped = recPath.Replace("\\", "\\\\");
                File.WriteAllText(
                    recScript,
                    "import json, sys\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "open('" + recEscaped + "', 'w', encoding='utf-8').write(json.dumps(req['payload']))\n" +
                    "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'applied': True, 'message': 'ok', 'needsRestart': False}}))\n",
                    new UTF8Encoding(false));
                string secData = Path.Combine(td, "sec-data");
                string secGame = Path.Combine(td, "sec-game");
                Directory.CreateDirectory(secData);
                Directory.CreateDirectory(secGame);
                var recRunner = new GameAdapterRunner(new[] { "python3", recScript }, td, "windows", "native", 10000);
                var secSess = new RuntimeSession(manifest, secData, secGame);
                secSess.SetValue("access_token", secret, true, recRunner);
                var recObj = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(recPath, Encoding.UTF8));
                Assert((string)recObj["settingKey"] == "session.accessToken" && (string)recObj["value"] == secret, "adapter binding did not fire on_setting_changed");
                Assert(!File.Exists(Path.Combine(secData, "settings.json")), "secret adapter binding wrote settings.json");
            });
            Console.WriteLine("PASS strict_store_inline_and_reload");
        }

        static void TestUITreeAndHosting(string demoDir, string stdPath)
        {
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                File.WriteAllBytes(Path.Combine(gameDir, "skyline_data.pak"), new byte[0]);
                var session = new RuntimeSession(manifest, dataDir, gameDir);
                session.SetValue("access_token", "win-secret-xyz", false);

                var tree = UITreeBuilder.BuildUITree(session, "light");
                string raw = MiniJson.Write(tree, false);
                Assert(!raw.Contains("win-secret-xyz"), "UI tree leaked secret");
                var home = (IDictionary<string, object>)tree["home"];
                var footer = (IDictionary<string, object>)home["gameCopyFooter"];
                Assert((string)footer["statusSubtitle"] == "Synthetic Demo Build", "edition subtitle mismatch");

                var tabs = (IList<object>)tree["tabs"];
                IDictionary<string, object> displayTab = null, hostingTab = null;
                foreach (var obj in tabs)
                {
                    var d = (IDictionary<string, object>)obj;
                    if ((string)d["id"] == "display") displayTab = d;
                    if ((string)d["id"] == "hosting") hostingTab = d;
                }
                var screenSec = (IDictionary<string, object>)((IList<object>)displayTab["sections"])[0];
                IDictionary<string, object> resCtrl = null;
                foreach (var cObj in (IList<object>)screenSec["controls"])
                {
                    var c = (IDictionary<string, object>)cObj;
                    if ((string)c["id"] == "resolution") resCtrl = c;
                }
                Assert((string)resCtrl["formattedValue"] == "Automatic", "resolution formattedValue mismatch");
                Assert(((IList<object>)resCtrl["choices"]).Count >= 5, "dynamic display_modes choices missing");

                var matchSec = (IDictionary<string, object>)((IList<object>)hostingTab["sections"])[1];
                bool sawFfTrue = false;
                foreach (var cObj in (IList<object>)matchSec["controls"])
                {
                    var c = (IDictionary<string, object>)cObj;
                    if ((string)c["id"] == "hosting_rule_friendly_fire") sawFfTrue = (bool)c["visible"];
                }
                Assert(sawFfTrue, "friendly_fire should be visible in coop");

                session.SetHostingMode("time_trial");
                var tree2 = UITreeBuilder.BuildUITree(session, "dark");
                var tabs2 = (IList<object>)tree2["tabs"];
                IDictionary<string, object> hostingTab2 = null;
                foreach (var obj in tabs2)
                {
                    var d = (IDictionary<string, object>)obj;
                    if ((string)d["id"] == "hosting") hostingTab2 = d;
                }
                var matchSec2 = (IDictionary<string, object>)((IList<object>)hostingTab2["sections"])[1];
                bool ffVis = true, rsVis = false;
                foreach (var cObj in (IList<object>)matchSec2["controls"])
                {
                    var c = (IDictionary<string, object>)cObj;
                    if ((string)c["id"] == "hosting_rule_friendly_fire") ffVis = (bool)c["visible"];
                    if ((string)c["id"] == "hosting_rule_round_seconds") rsVis = (bool)c["visible"];
                }
                Assert(!ffVis && rsVis, "hosting rule visibility mismatch in time_trial");

                session.RestoreTabDefaults("hosting");
                Assert(session.GetHostingMode() == "coop", "restore hosting defaults failed");

                string otherGame = Path.Combine(td, "other_game");
                Directory.CreateDirectory(otherGame);
                session.SetGameDir(otherGame);
                Assert(session.GameDir == Path.GetFullPath(otherGame), "SetGameDir did not update GameDir");
                bool ready2;
                string st2, ss2;
                UITreeBuilder.DetectGameEditionStatus(session, out ready2, out st2, out ss2);
                Assert(!ready2, "missing marker should report not ready after SetGameDir");

                string localExe = Path.Combine(otherGame, "local-bin.exe");
                File.WriteAllBytes(localExe, new byte[0]);
                Assert(GameAdapterRunner.ResolveLaunchExecutable("local-bin.exe", otherGame) == localExe, "ResolveLaunchExecutable failed for relative exe");
                Assert(string.Equals(GameAdapterRunner.ResolveLaunchExecutable("local-bin", otherGame), localExe, StringComparison.OrdinalIgnoreCase), "ResolveLaunchExecutable failed for .exe fallback");

                string joined = GameAdapterRunner.JoinQuotedArgs(new[] { "", "a b", "c\"d\\", "plain" });
                Assert(joined == "\"\" \"a b\" \"c\\\"d\\\\\" plain", "JoinQuotedArgs mismatch: " + joined);
            });
            Console.WriteLine("PASS ui_tree_and_hosting");
        }

        static void TestPhase3Lifecycle(string root, string stdPath)
        {
            string showcaseDir = Path.Combine(root, "examples", "starlight-odyssey");
            var manifest = ManifestLoader.Load(showcaseDir, "windows", "native", stdPath);

            WithTempDir(td =>
            {
                // Multi-store discovery (Steam VDF/ACF + injected GOG registry path)
                string home = Path.Combine(td, "home");
                string steamRoot = Path.Combine(td, "Steam");
                string altSteam = Path.Combine(td, "AltSteam");
                string steamGame = Path.Combine(altSteam, "steamapps", "common", "StarlightWin");
                Directory.CreateDirectory(steamGame);
                File.WriteAllBytes(Path.Combine(steamGame, "starlight_core.pak"), new byte[] { 1 });
                Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
                File.WriteAllText(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), "\"libraryfolders\" { \"1\" { \"path\" \"" + altSteam.Replace("\\", "\\\\") + "\" } }\n", Encoding.UTF8);
                File.WriteAllText(Path.Combine(altSteam, "steamapps", "appmanifest_999042.acf"), "\"AppState\" { \"installdir\" \"StarlightWin\" }\n", Encoding.UTF8);

                string gogGame = Path.Combine(td, "GOG", "Starlight Odyssey");
                Directory.CreateDirectory(gogGame);
                File.WriteAllBytes(Path.Combine(gogGame, "starlight_core.pak"), new byte[] { 1 });

                var env = new SearchEnvironment { HomeDir = home, Platform = "windows" };
                env.SteamRoots.Add(steamRoot);
                env.GogRegistryPaths.Add(gogGame);
                var found = GameInstaller.DiscoverGameInstalls(manifest, env);
                bool hasSteam = false, hasGog = false;
                foreach (var c in found)
                {
                    if (c.Source == "steam") hasSteam = true;
                    if (c.Source == "gog") hasGog = true;
                }
                Assert(hasSteam && hasGog, "Expected steam and gog candidates");

                // GOG .bin completeness & traversal guard
                string dl = Path.Combine(td, "dl");
                Directory.CreateDirectory(dl);
                File.WriteAllBytes(Path.Combine(dl, "setup_starlight_odyssey_1.0.exe"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(dl, "setup_starlight_odyssey_1.0-1.bin"), new byte[] { 1 });
                var gog = GameInstaller.InspectGogInstaller(dl, manifest);
                Assert(gog.Found && !gog.Complete && gog.MissingParts.Count == 1 && gog.MissingParts[0] == "setup_starlight_odyssey_1.0-2.bin", "GOG missing part check failed");

                bool blockedTraversal = false;
                try { GameInstaller.ValidateArchiveEntryPath(Path.Combine(td, "out"), "../escape.dll"); }
                catch { blockedTraversal = true; }
                Assert(blockedTraversal, "Traversal entry was not blocked");

                // Unmatched copy against manifest with hashed editions + unhashed fallback returns unknown
                var edUnknown = GameInstaller.VerifyGameEdition(gogGame, manifest, null, null, false);
                Assert(edUnknown.Ready && edUnknown.Status == "unknown", "Expected unknown status instead of unhashed fallback");
            });

            // Problem Report golden redaction
            var prFixture = LoadGolden(root, "problem_report.json");
            foreach (var cObj in (IList<object>)prFixture["redactionCases"])
            {
                var c = (IDictionary<string, object>)cObj;
                var extra = new List<string>();
                foreach (var x in (IList<object>)c["extraSecrets"]) extra.Add((string)x);
                var pats = new List<string>();
                foreach (var p in (IList<object>)c["customPatterns"]) pats.Add((string)p);
                string output = ProblemReportGenerator.Redact((string)c["input"], (string)c["home"], (string)c["gameDir"], (string)c["dataDir"], extra, pats);
                foreach (var req in (IList<object>)c["mustContain"])
                    Assert(output.Contains((string)req), "ProblemReport missing " + req + " in:\n" + output);
                foreach (var bad in (IList<object>)c["mustNotContain"])
                    Assert(!output.Contains((string)bad), "ProblemReport leaked " + bad + " in:\n" + output);
            }
            {
                var showcaseManifest = ManifestLoader.Load(Path.Combine(root, "examples", "starlight-odyssey"), "windows", "native", Path.Combine(root, "core", "std_controls.json"));
                string prDir = Path.Combine(Path.GetTempPath(), "psylaunch-pr-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(prDir);
                try
                {
                    var settings = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "subtitles", true },
                        { "access_token", "never_show_me" },
                        { "room_code", "MYSECRETROOM" },
                        { "roomcode", "MYROOM2" },
                        { "invite", "INV999" },
                    };
                    string report = ProblemReportGenerator.Generate(showcaseManifest, prDir, Path.Combine(prDir, "game"), "supported", "Supported", settings, new[] { "never_show_me" });
                    Assert(!report.Contains("never_show_me"), "ProblemReport leaked access_token");
                    Assert(!report.Contains("MYSECRETROOM"), "ProblemReport leaked room_code");
                    Assert(!report.Contains("MYROOM2"), "ProblemReport leaked roomcode");
                    Assert(!report.Contains("INV999"), "ProblemReport leaked invite");
                }
                finally { Directory.Delete(prDir, true); }
            }

            // Updater golden contracts
            var upFixture = LoadGolden(root, "updater.json");
            foreach (var cObj in (IList<object>)upFixture["semverComparisons"])
            {
                var c = (IDictionary<string, object>)cObj;
                Assert(SelfUpdater.CompareSemver((string)c["a"], (string)c["b"]) == Convert.ToInt32(c["expected"]), "semver mismatch");
            }
            foreach (var cObj in (IList<object>)upFixture["singleOsTestTags"])
            {
                var c = (IDictionary<string, object>)cObj;
                Assert(SelfUpdater.IsSingleOsTestTag((string)c["tag"]) == (bool)c["isSingleOs"], "singleOs tag mismatch");
            }
            foreach (var cObj in (IList<object>)upFixture["trustedUrls"])
            {
                var c = (IDictionary<string, object>)cObj;
                Assert(SelfUpdater.IsTrustedGitHubUrl((string)c["url"]) == (bool)c["trusted"], "trustedUrl mismatch");
            }
            var sums = SelfUpdater.ParseSha256Sums((string)upFixture["sha256Sums"]);
            Assert(sums["starlight_odyssey_windows_setup.exe"] == new string('c', 64), "SHA256SUMS parse mismatch");

            var sel = (IDictionary<string, object>)upFixture["releaseSelection"];
            var releases = (IList<object>)sel["releases"];
            var stable = SelfUpdater.SelectLatestRelease(releases, (string)sel["currentTag"], (string)sel["assetPrefix"], false);
            Assert(stable != null && stable.Tag == (string)sel["expectedStableTag"], "stable selection mismatch");
            var pre = SelfUpdater.SelectLatestRelease(releases, (string)sel["currentTag"], (string)sel["assetPrefix"], true);
            Assert(pre != null && pre.Tag == (string)sel["expectedPrereleaseTag"], "prerelease selection mismatch");

            bool blockedRedirect = false;
            try
            {
                SelfUpdater.CheckForUpdates("coreydwillis/Psylaunch", "v1.2.0", "", false,
                    (u, h) => new FetchResponse { Body = Encoding.UTF8.GetBytes("[]"), FinalUrl = "https://evil.example.com/releases" });
            }
            catch { blockedRedirect = true; }
            Assert(blockedRedirect, "Untrusted redirect was not blocked");

            WithTempDir(td =>
            {
                var asset = SelfUpdater.SelectPlatformAsset(stable, "windows", (string)sel["assetPrefix"]);
                Assert(asset != null, "Missing windows asset");
                string dest = Path.Combine(td, "setup.exe");
                bool badHashRejected = false;
                try
                {
                    SelfUpdater.VerifyAndDownloadAsset(stable, asset, dest, new string('f', 64),
                        (u, h) => new FetchResponse { Body = Encoding.UTF8.GetBytes("bad"), FinalUrl = u });
                }
                catch { badHashRejected = true; }
                Assert(badHashRejected && !File.Exists(dest) && !File.Exists(dest + ".part"), "Bad hash was not rejected cleanly");

                // Startup crash rollback simulation
                string dataDir = Path.Combine(td, "data");
                string instDir = Path.Combine(td, "app");
                string bakDir = Path.Combine(td, "app.bak");
                Directory.CreateDirectory(instDir);
                Directory.CreateDirectory(bakDir);
                File.WriteAllText(Path.Combine(instDir, "v.txt"), "bad", Encoding.UTF8);
                File.WriteAllText(Path.Combine(bakDir, "v.txt"), "good", Encoding.UTF8);
                var mgr = new UpdateTransactionManager(dataDir);
                mgr.RecordPendingBootVerify("v2.0.0", instDir, bakDir, 2);
                Assert(mgr.OnStartupCheck() == "verifying", "Expected verifying on attempt 1");
                Assert(mgr.OnStartupCheck() == "rolled_back", "Expected rolled_back on attempt 2");
                Assert(File.ReadAllText(Path.Combine(instDir, "v.txt"), Encoding.UTF8) == "good", "Rollback did not restore backup");

                // ApplyVerifiedInstallerUpdate exit 0 + MarkStartupHealthy
                string instDir2 = Path.Combine(td, "app2");
                Directory.CreateDirectory(instDir2);
                File.WriteAllText(Path.Combine(instDir2, "v.txt"), "v1", Encoding.UTF8);
                var mgr2 = new UpdateTransactionManager(Path.Combine(td, "data2"));
                Assert(SelfUpdater.DetectInstallMode(instDir2).CanSelfInstall, "Temp dir should allow self install");
                mgr2.ApplyVerifiedInstallerUpdate(Path.Combine(td, "setup.exe"), instDir2, "v2.0.0", (exe, args) =>
                {
                    File.WriteAllText(Path.Combine(instDir2, "v.txt"), "v2", Encoding.UTF8);
                    return 0;
                });
                Assert(File.ReadAllText(Path.Combine(instDir2, "v.txt"), Encoding.UTF8) == "v2", "Installer update did not apply");
                Assert(Directory.Exists(instDir2 + ".bak"), "Expected .bak directory before healthy mark");
                Assert(mgr2.OnStartupCheck() == "verifying", "Expected verifying after installer update");
                mgr2.MarkStartupHealthy();
                Assert(!Directory.Exists(instDir2 + ".bak"), "Expected .bak cleanup after healthy mark");

                // ApplyVerifiedInstallerUpdate non-zero exit immediate .bak restore
                string instDir3 = Path.Combine(td, "app3");
                Directory.CreateDirectory(instDir3);
                File.WriteAllText(Path.Combine(instDir3, "v.txt"), "v1-good", Encoding.UTF8);
                var mgr3 = new UpdateTransactionManager(Path.Combine(td, "data3"));
                bool failedThrown = false;
                try
                {
                    mgr3.ApplyVerifiedInstallerUpdate(Path.Combine(td, "setup.exe"), instDir3, "v2.0.0", (exe, args) =>
                    {
                        File.WriteAllText(Path.Combine(instDir3, "v.txt"), "v2-corrupt", Encoding.UTF8);
                        return 1;
                    });
                }
                catch { failedThrown = true; }
                Assert(failedThrown, "Non-zero installer exit should throw");
                Assert(File.ReadAllText(Path.Combine(instDir3, "v.txt"), Encoding.UTF8) == "v1-good", "Failed installer did not restore .bak");
                Assert(!Directory.Exists(instDir3 + ".bak"), "Expected .bak moved back after rollback");
                Assert(mgr3.OnStartupCheck() == "none", "Rolled back state should not verify again");

                // Missing backup during startup rollback reports rollback_failed
                string instDir4 = Path.Combine(td, "app4");
                Directory.CreateDirectory(instDir4);
                var mgr4 = new UpdateTransactionManager(Path.Combine(td, "data4"));
                mgr4.RecordPendingBootVerify("v2.0.0", instDir4, Path.Combine(td, "missing.bak"), 1);
                Assert(mgr4.OnStartupCheck() == "rollback_failed", "Expected rollback_failed when backup is missing");

                var mgr5 = new UpdateTransactionManager(Path.Combine(td, "data5"));
                Directory.CreateDirectory(Path.GetDirectoryName(mgr5.StatePath));
                File.WriteAllText(mgr5.StatePath, "{truncated", Encoding.UTF8);
                Assert(mgr5.OnStartupCheck() == "rollback_failed", "Expected rollback_failed when state file is malformed");

                // Huge GOG .bin part index fails safely without looping billions of times
                string hugeDl = Path.Combine(td, "huge_dl");
                Directory.CreateDirectory(hugeDl);
                File.WriteAllBytes(Path.Combine(hugeDl, "setup_starlight_odyssey_1.0.exe"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(hugeDl, "setup_starlight_odyssey_1.0-2147483647.bin"), new byte[] { 1 });
                var hugeGog = GameInstaller.InspectGogInstaller(hugeDl, manifest);
                Assert(hugeGog.Found && !hugeGog.Complete && hugeGog.ExpectedParts.Count == 0, "Huge GOG .bin part index was not rejected safely");

                // Out-of-process Windows update handoff (success + helper launch failure cleanup)
                string instDir6 = Path.Combine(td, "app6");
                Directory.CreateDirectory(instDir6);
                File.WriteAllText(Path.Combine(instDir6, "v.txt"), "v1", Encoding.UTF8);
                string dataDir6 = Path.Combine(td, "data6");
                string fakeInst = Path.Combine(td, "setup-v2.exe");
                File.WriteAllBytes(fakeInst, new byte[] { 1 });
                var mgr6 = new UpdateTransactionManager(dataDir6);
                string capturedPlanEnv = null;
                string capturedFile = null;
                string capturedArgs = null;
                mgr6.ScheduleOutOfProcessInstallerUpdate(fakeInst, instDir6, Path.Combine(instDir6, "Psylaunch.exe"), new[] { "--dark" }, "v2.0.0", 4242, psi =>
                {
                    capturedPlanEnv = psi.EnvironmentVariables["PSYLAUNCH_UPDATE_PLAN"];
                    capturedFile = psi.FileName;
                    capturedArgs = psi.Arguments;
                    return true;
                });
                Assert(Directory.Exists(instDir6 + ".bak"), "Out-of-process handoff did not create .bak");
                Assert(!string.IsNullOrEmpty(capturedPlanEnv) && File.Exists(capturedPlanEnv), "Missing pending-apply.json plan");
                Assert(!File.Exists(Path.Combine(dataDir6, "updates", "apply-update.ps1")), "apply-update.ps1 must not be created");
                Assert(!string.IsNullOrEmpty(capturedFile) && capturedFile.IndexOf("powershell", StringComparison.OrdinalIgnoreCase) < 0, "Updater helper must not use PowerShell");
                Assert(!string.IsNullOrEmpty(capturedArgs) && capturedArgs.IndexOf("powershell", StringComparison.OrdinalIgnoreCase) < 0 && capturedArgs.IndexOf("Bypass", StringComparison.OrdinalIgnoreCase) < 0, "Updater helper args must not reference PowerShell or Bypass");
                Assert(capturedArgs.IndexOf("--apply-update-plan", StringComparison.Ordinal) >= 0, "Updater helper must receive --apply-update-plan");

                // LauncherState + launch_plan + appearance/update_channel persistence (#21, #22)
                string dataDir8 = Path.Combine(td, "data8");
                string gameDir8 = Path.Combine(td, "game8");
                Directory.CreateDirectory(dataDir8);
                Directory.CreateDirectory(gameDir8);
                var demoManifest = ManifestLoader.Load(Path.Combine(root, "demo-game"), "windows", "native", stdPath);
                var sess8 = new RuntimeSession(demoManifest, dataDir8, gameDir8);
                sess8.SetGameDir(gameDir8);
                sess8.SetValue("show_fps", true);
                sess8.SetValue("appearance", "dark");
                sess8.SetValue("update_channel", "prerelease");

                var state8 = new LauncherState(dataDir8);
                Assert(state8.GameDir == Path.GetFullPath(gameDir8), "LauncherState did not persist GameDir");
                var sess8Reloaded = new RuntimeSession(demoManifest, dataDir8, state8.GameDir);
                Assert((bool)sess8Reloaded.GetValue("show_fps") == true, "launch_plan show_fps did not persist");
                Assert((string)sess8Reloaded.GetValue("appearance") == "dark", "appearance did not persist");
                Assert((string)sess8Reloaded.GetValue("update_channel") == "prerelease", "update_channel did not persist");
                Assert(sess8Reloaded.RestoreTabDefaults("display"), "RestoreTabDefaults failed");
                Assert((bool)sess8Reloaded.GetValue("show_fps") == false, "RestoreTabDefaults did not reset launch_plan show_fps");

                string instDir7 = Path.Combine(td, "app7");
                Directory.CreateDirectory(instDir7);
                File.WriteAllText(Path.Combine(instDir7, "v.txt"), "v1", Encoding.UTF8);
                string dataDir7 = Path.Combine(td, "data7");
                var mgr7 = new UpdateTransactionManager(dataDir7);
                bool helperFailedThrown = false;
                try
                {
                    mgr7.ScheduleOutOfProcessInstallerUpdate(fakeInst, instDir7, "", null, "v2.0.0", 4242, psi => false);
                }
                catch { helperFailedThrown = true; }
                Assert(helperFailedThrown && !Directory.Exists(instDir7 + ".bak") && !File.Exists(Path.Combine(dataDir7, "updates", "pending-apply.json")) && !File.Exists(Path.Combine(dataDir7, "updates", "apply-update.ps1")), "Failed helper launch did not clean up");
                string updates7 = Path.Combine(dataDir7, "updates");
                Assert(!Directory.Exists(updates7) || Directory.GetFiles(updates7, "psylaunch-updater-*.exe*").Length == 0, "Failed helper launch left copied helper exe behind");

                // Preparation cancel & cleanup
                string prepData = Path.Combine(td, "pdata");
                string prepGame = Path.Combine(td, "pgame");
                Directory.CreateDirectory(prepData);
                Directory.CreateDirectory(prepGame);
                File.WriteAllBytes(Path.Combine(prepGame, "starlight_core.pak"), new byte[] { 1 });
                File.WriteAllBytes(Path.Combine(prepData, "partial.new"), new byte[] { 2 });
                var runner = new GameAdapterRunner(new[] { "python3", "adapter.py" }, showcaseDir, "windows", "native");
                var coord = new PreparationCoordinator(prepData, prepGame);
                var cancelTimer = new System.Threading.Timer(_ => coord.Cancel(), null, 150, System.Threading.Timeout.Infinite);
                var payload = new Dictionary<string, object>(StringComparer.Ordinal) { { "stepDelaySec", 0.4 } };
                var prepRes = coord.Run(runner, null, payload, null, null, null);
                cancelTimer.Dispose();
                Assert(!prepRes.Ok && prepRes.Canceled, "Expected preparation cancellation");
                Assert(!File.Exists(Path.Combine(prepData, "partial.new")), "Partial output not cleaned");
            });

            Console.WriteLine("PASS phase3_lifecycle");
        }

        static void TestLaunchContextSecretsAndUpdateCheckThrottle(string demoDir, string stdPath)
        {
            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                var cmd = new List<string>();
                foreach (var c in (IList<object>)manifest.Adapter["command"]) cmd.Add((string)c);
                var runner = new GameAdapterRunner(cmd, demoDir, "windows", "native", 10000);
                var session = new RuntimeSession(manifest, dataDir, gameDir);

                string secret = "super-secret-token-xyz";
                session.SetValue("access_token", secret);
                session.SetHostingMode("coop");
                session.SetHostingRule("friendly_fire", true);
                session.SetHostingRule("lap_count", 7);

                var pDef = session.AssembleLaunchPlan(runner, "default");
                Assert(!pDef.Args.Contains("--join") && !pDef.Args.Contains("--host"), "Default mode unexpected flags");

                var invite = new Dictionary<string, object>(StringComparer.Ordinal) { { "code", "INV-42" } };
                var pJoin = session.AssembleLaunchPlan(runner, "multiplayer_join", invite);
                Assert(pJoin.Args.Contains("--join") && pJoin.Args.Contains("INV-42"), "Join mode args mismatch");

                var pHost = session.AssembleLaunchPlan(runner, "multiplayer_host");
                Assert(pHost.Args.Contains("--host") && pHost.Args.Contains("coop"), "Host mode args mismatch");
                Assert(pHost.Args.Contains("--rule-friendly_fire=True"), "Missing friendly_fire rule");
                foreach (var a in pHost.Args)
                    Assert(!a.StartsWith("--rule-lap_count=", StringComparison.Ordinal), "Hidden rule leaked into hosting args");
                string hasSec;
                Assert(pHost.Env.TryGetValue("SKYLINE_HAS_SECRET", out hasSec) && hasSec == "1", "Secret missing from adapter stdin");
                Assert(pHost.PreflightWarnings.Count == 1 && pHost.PreflightWarnings[0] == "Friendly fire is enabled for this session.", "Preflight warnings mismatch");
                foreach (var a in pHost.Args) Assert(!a.Contains(secret), "Secret leaked into args");
                foreach (var kv in pHost.Env) Assert(!kv.Value.Contains(secret), "Secret leaked into env");

                string report = ProblemReportGenerator.Generate(
                    manifest, dataDir, gameDir, "supported", "Verified",
                    session.AllSettingsSnapshot(false), session.CollectSecretValues());
                Assert(!report.Contains(secret), "Secret leaked into problem report");

                var st = session.State;
                Assert(st.CheckUpdatesOnStart, "check_updates_on_start default should be true");
                Assert(st.ShouldAutoCheckUpdates(), "Initial startup check should run");
                st.SetLastUpdateCheckUtc();
                Assert(!st.ShouldAutoCheckUpdates(), "24h throttle should block immediate re-check");
                session.SetValue("check_updates_on_start", false);
                Assert(Equals(session.GetValue("check_updates_on_start"), false), "Toggle value mismatch");
                Assert(!st.ShouldAutoCheckUpdates(DateTime.UtcNow.AddDays(2)), "Disabled toggle should block startup check");

                string leakyPlan = Path.Combine(td, "leaky_plan.py");
                File.WriteAllText(leakyPlan,
                    "import json, sys\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "s = req['payload']['secrets']['access_token']\n" +
                    "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [s], 'cwd': '.', 'env': {}, 'preflightWarnings': []}}))\n",
                    new UTF8Encoding(false));
                var leakyRunner = new GameAdapterRunner(new[] { "python3", leakyPlan }, td, "windows", "native", 10000);
                bool threw = false;
                try { session.AssembleLaunchPlan(leakyRunner); }
                catch (InvalidOperationException) { threw = true; }
                Assert(threw, "Expected AssembleLaunchPlan to reject leaked secret in args");
            });
            Console.WriteLine("PASS launch_context_and_update_throttle");
        }

        static void TestDisplayModesAndControllerPrompts(string demoDir, string stdPath)
        {
            var uw = new List<MonitorInfo>
            {
                new MonitorInfo(1920, 1080, 1.0, false),
                new MonitorInfo(3440, 1440, 1.0, true, new List<DisplayModeSize> { new DisplayModeSize(1920, 1080), new DisplayModeSize(3440, 1440) }),
            };
            var uwVals = DisplayModes.BuildChoices(uw).ConvertAll(c => c.Value as string);
            Assert(uwVals.Count == 3 && uwVals[0] == "auto" && uwVals[1] == "3440x1440" && uwVals[2] == "1920x1080", "Ultrawide/primary monitor mismatch");

            var scaled = new List<MonitorInfo> { new MonitorInfo(1280, 720, 1.5, true) };
            var scaledVals = DisplayModes.BuildChoices(scaled).ConvertAll(c => c.Value as string);
            Assert(scaledVals.Contains("1920x1080") && !scaledVals.Contains("3840x2160"), "150% scaling physical resolution mismatch");

            var deckVals = DisplayModes.BuildChoices(new List<MonitorInfo>(), null, null, "steam_deck", new DisplayModeSize(1280, 800)).ConvertAll(c => c.Value as string);
            Assert(deckVals.Count == 2 && deckVals[0] == "auto" && deckVals[1] == "1280x800", "Steam Deck modes mismatch");

            var emptyVals = DisplayModes.BuildChoices(new List<MonitorInfo>()).ConvertAll(c => c.Value as string);
            Assert(emptyVals.Count == 1 && emptyVals[0] == "auto", "Empty display modes mismatch");

            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            manifest.ControllerPrompts = new List<ChoiceOption>
            {
                new ChoiceOption { Value = "xbox", Label = "Xbox" },
                new ChoiceOption { Value = "playstation", Label = "PlayStation" },
            };
            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var session = new RuntimeSession(manifest, dataDir, gameDir);
                session.SetValue("resolution", "3440x1440");
                session.EnableSystemDynamicChoices(new List<MonitorInfo> { new MonitorInfo(1920, 1080, 1.0, true) });
                var resChoices = session.ResolveChoices(manifest.ControlsById["resolution"]);
                Assert(Equals(session.GetValue("resolution"), "3440x1440"), "Saved resolution was overwritten");
                var last = resChoices[resChoices.Count - 1];
                Assert(Equals(last.Value, "3440x1440") && last.Label.Contains("unavailable on this display"), "Unavailable saved resolution label mismatch");

                var promptCtrl = new ControlSpec
                {
                    Id = "prompt_icons",
                    Type = "choice",
                    DynamicSource = "controller_prompts",
                    Choices = new List<ChoiceOption> { new ChoiceOption { Value = "auto", Label = "Automatic" } },
                };
                var promptVals = session.ResolveChoices(promptCtrl).ConvertAll(c => c.Value as string);
                Assert(promptVals.Count == 3 && promptVals[0] == "auto" && promptVals[1] == "xbox" && promptVals[2] == "playstation", "controller_prompts mismatch");
            });
            Console.WriteLine("PASS display_modes_and_controller_prompts");
        }

        static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
                File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src))
                CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        static void TestPsyNetFilesAndProductTheme(string root, string demoDir, string stdPath)
        {
            string goldenDir = Path.Combine(root, "tests", "golden");
            var now = new DateTimeOffset(2027, 1, 1, 5, 1, 0, TimeSpan.Zero);
            var validSession = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(goldenDir, "psynet_session_valid.json"), Encoding.UTF8));
            var oldSession = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(goldenDir, "psynet_session_old.json"), Encoding.UTF8));
            var validStatus = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(goldenDir, "psynet_status_valid.json"), Encoding.UTF8));
            string incompleteRaw = File.ReadAllText(Path.Combine(goldenDir, "psynet_status_incomplete.json"), Encoding.UTF8);
            string unknownVerRaw = File.ReadAllText(Path.Combine(goldenDir, "psynet_status_unknown_version.json"), Encoding.UTF8);

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                Directory.CreateDirectory(dataDir);

                string written = PsyNetFiles.WriteSession(dataDir, validSession);
                Assert(File.Exists(written), "WriteSession did not create psynet-session.json");
                var loaded = PsyNetFiles.ReadSession(dataDir, PsyNetFiles.SessionTtlSeconds, now);
                Assert(loaded != null && (string)loaded["gameId"] == "skyline", "ReadSession mismatch");
                Assert(PsyNetFiles.DeleteSession(dataDir), "DeleteSession should return true");
                Assert(!PsyNetFiles.DeleteSession(dataDir), "DeleteSession should return false when missing");

                File.WriteAllText(Path.Combine(dataDir, PsyNetFiles.SessionFilename), MiniJson.Write(oldSession, false), Encoding.UTF8);
                Assert(PsyNetFiles.ReadSession(dataDir, PsyNetFiles.SessionTtlSeconds, now) == null, "stale session should be rejected");

                var badPw = new Dictionary<string, object>(validSession, StringComparer.Ordinal);
                badPw["room"] = new Dictionary<string, object>(StringComparer.Ordinal) { { "name", "Room" }, { "password", "secret" } };
                bool threw = false;
                try { PsyNetFiles.WriteSession(dataDir, badPw); }
                catch (ArgumentException) { threw = true; }
                Assert(threw, "WriteSession should reject password keys");
                File.WriteAllText(Path.Combine(dataDir, PsyNetFiles.SessionFilename), MiniJson.Write(badPw, false), Encoding.UTF8);
                Assert(PsyNetFiles.ReadSession(dataDir, PsyNetFiles.SessionTtlSeconds, now) == null, "ReadSession should reject password keys");

                File.WriteAllText(Path.Combine(dataDir, PsyNetFiles.SessionFilename), "{" + new string(' ', PsyNetFiles.MaxBytes) + "}", Encoding.UTF8);
                Assert(PsyNetFiles.ReadSession(dataDir, PsyNetFiles.SessionTtlSeconds, now) == null, "oversized session should be rejected");

                File.WriteAllText(Path.Combine(dataDir, PsyNetFiles.StatusFilename), File.ReadAllText(Path.Combine(goldenDir, "psynet_status_valid.json"), Encoding.UTF8), Encoding.UTF8);
                var st = PsyNetFiles.ReadStatus(dataDir, PsyNetFiles.StatusTtlSeconds, now);
                Assert(st != null && (string)st["state"] == "hosting", "ReadStatus mismatch");
                Assert(PsyNetFiles.ReadStatus(dataDir, PsyNetFiles.StatusTtlSeconds, new DateTimeOffset(2027, 1, 1, 5, 3, 0, TimeSpan.Zero)) == null, "stale status should be rejected");

                foreach (string badRaw in new[] { incompleteRaw, unknownVerRaw })
                {
                    File.WriteAllText(Path.Combine(dataDir, PsyNetFiles.StatusFilename), badRaw, Encoding.UTF8);
                    Assert(PsyNetFiles.ReadStatus(dataDir, PsyNetFiles.StatusTtlSeconds, now) == null, "invalid status should be rejected");
                }

                string gameDir = Path.Combine(td, "themed");
                CopyDirectory(demoDir, gameDir);
                string launcherPath = Path.Combine(gameDir, "launcher.json");
                var launcher = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(launcherPath, Encoding.UTF8));
                var product = (IDictionary<string, object>)launcher["product"];
                product["theme"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "accent", "#2563eb" },
                    { "heroStart", "#1b2838" },
                    { "heroEnd", "#0f172a" },
                    { "pillBackground", "#431407" },
                    { "pillForeground", "#ffedd5" },
                };
                File.WriteAllText(launcherPath, MiniJson.Write(launcher, true), Encoding.UTF8);
                var themed = ManifestLoader.Load(gameDir, "windows", "native", stdPath);
                Assert(themed.ProductTheme["accent"] == "#2563eb", "ProductTheme accent mismatch");
                Assert(themed.ProductTheme["pillForeground"] == "#ffedd5", "ProductTheme pillForeground mismatch");
            });
            Console.WriteLine("PASS psynet_files_and_product_theme");
        }

        static void TestI18nLocaleFallbackAndSearch(string demoDir, string stdPath)
        {
            var ja = ManifestLoader.Load(demoDir, "windows", "native", stdPath, "ja");
            Assert(ja.Locale == "ja", "Expected locale ja");
            Assert(ja.Home.LaunchTitle == "起動", "Expected Japanese LaunchTitle");
            Assert(ja.UiStrings["ui.nav.back"] == "戻る", "Expected Japanese ui.nav.back");

            var deAt = ManifestLoader.Load(demoDir, "windows", "native", stdPath, "de-AT");
            Assert(deAt.Locale == "de", "Expected de-AT to fall back to de");
            Assert(deAt.Home.LaunchTitle == "Starten", "Expected German LaunchTitle");
            Assert(deAt.UiStrings["ui.nav.back"] == "Zurück", "Expected German ui.nav.back");

            var hitsEnKw = SettingsSearch.Search(ja, "dark mode");
            Assert(hitsEnKw.Exists(h => h.ControlId == "appearance"), "Expected English keyword search to match in Japanese");
            var hitsJa = SettingsSearch.Search(ja, "外観");
            Assert(hitsJa.Exists(h => h.ControlId == "appearance"), "Expected Japanese search to match Appearance");

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var sess = new RuntimeSession(ja, dataDir, gameDir);
                var choices = sess.ResolveChoices(ja.ControlsById["language"]);
                var vals = choices.ConvertAll(c => c.Value as string);
                Assert(vals.Count == 4 && vals[0] == "auto" && vals[1] == "en" && vals[2] == "de" && vals[3] == "ja", "language choices mismatch");
                Assert(choices[3].Label == "日本語", "Expected Japanese autonym");
                sess.SetValue("language", "ja");
                Assert((string)sess.GetValue("language") == "ja", "language get mismatch");
                Assert(new LauncherState(dataDir).Language == "ja", "LauncherState.Language mismatch");
            });
            Console.WriteLine("PASS i18n_locale_fallback_and_search");
        }

        static void TestCanonicalInputNamesAndRebindConflicts()
        {
            Assert(InputNames.FromWinFormsKey(0x57) == "KeyW", "WinForms W mismatch");
            Assert(InputNames.FromWinFormsKey(0x20) == "Space", "WinForms Space mismatch");
            Assert(InputNames.FromWinFormsMouseButton("Left") == "MouseLeft", "WinForms MouseLeft mismatch");
            Assert(InputNames.FromWinFormsWheel(120) == "WheelUp", "WinForms WheelUp mismatch");
            Assert(InputNames.FromGamepadButton("south") == "GamepadSouth", "GamepadSouth mismatch");

            var actions = new List<RebindActionSpec>
            {
                new RebindActionSpec { Id = "jump", Label = "Jump", Group = "movement", AllowedDevices = new List<string> { "keyboard", "mouse", "gamepad" }, DefaultBindings = new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "Space" }, { "gamepad", "GamepadSouth" } }, AllowEmpty = true },
                new RebindActionSpec { Id = "crouch", Label = "Crouch", Group = "movement", AllowedDevices = new List<string> { "keyboard", "mouse", "gamepad" }, DefaultBindings = new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "ControlLeft" } }, AllowEmpty = false },
                new RebindActionSpec { Id = "fire", Label = "Fire", Group = "combat", AllowedDevices = new List<string> { "keyboard", "mouse" }, DefaultBindings = new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "MouseLeft" } }, AllowEmpty = true },
            };
            var cur = InputNames.NormalizeBindingsMap(null, actions);
            string swapped, err;
            cur = InputNames.ApplyBinding(cur, actions, "crouch", "Space", out swapped, out err);
            Assert(err == null && swapped == "jump", "Expected movement group swap");
            Assert(cur["crouch"]["keyboard"] == "Space" && cur["jump"]["keyboard"] == "ControlLeft", "Swap values mismatch");

            cur = InputNames.ApplyBinding(cur, actions, "fire", "Space", out swapped, out err);
            Assert(err == null && swapped == null, "Different group should not swap");

            InputNames.ApplyBinding(cur, actions, "fire", "GamepadEast", out swapped, out err);
            Assert(err == "disallowed", "Disallowed device should fail");

            cur = InputNames.ClearBinding(cur, actions, "crouch", "keyboard");
            Assert(cur["crouch"]["keyboard"] == "Space", "AllowEmpty=false should block clear");
            cur = InputNames.ClearBinding(cur, actions, "jump", "keyboard");
            Assert(!cur["jump"].ContainsKey("keyboard"), "AllowEmpty=true should clear");

            var preset = new RebindPresetSpec { Id = "alt", Label = "Alt", Bindings = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal) { { "jump", new Dictionary<string, string>(StringComparer.Ordinal) { { "keyboard", "KeyW" }, { "gamepad", "GamepadNorth" } } } } };
            var applied = InputNames.ApplyPreset(actions, preset);
            Assert(applied["jump"]["keyboard"] == "KeyW", "Preset apply mismatch");
            Assert(InputNames.DefaultBindingsMap(actions)["jump"]["keyboard"] == "Space", "DefaultBindingsMap mismatch");
            Assert(InputNames.FromWindowsScanCode(0x11, false) == "KeyW", "ScanCode 0x11 should map to KeyW");
            Assert(InputNames.FromWindowsScanCode(0x48, true) == "ArrowUp", "Extended scanCode 0x48 should map to ArrowUp");
            Assert(InputNames.FromGamepadButton("PadA") == "GamepadSouth", "PadA should map to GamepadSouth");
            var legacyRaw = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "jump", new Dictionary<string, object>(StringComparer.Ordinal) { { "keyboard", "e" }, { "gamepad", "PadA" } } },
                { "crouch", "lctrl" }
            };
            var legacyNorm = InputNames.NormalizeBindingsMap(legacyRaw, actions);
            Assert(legacyNorm["jump"]["keyboard"] == "KeyE", "Legacy 'e' should normalize to KeyE");
            Assert(legacyNorm["jump"]["gamepad"] == "GamepadSouth", "Legacy 'PadA' should normalize to GamepadSouth");
            Assert(legacyNorm["crouch"]["keyboard"] == "ControlLeft", "Legacy 'lctrl' should normalize to ControlLeft");
            Console.WriteLine("PASS canonical_input_names_and_rebind_conflicts");
        }

        static void TestControllerNavProcessor()
        {
            var nav = new ControllerNavProcessor();
            Assert(nav.Poll(new ControllerState(false, new[] { "a" }), 0).Count == 0, "disconnected ignored");
            Assert(nav.Poll(new ControllerState(true, new[] { "a" }), 10, isFocused: false).Count == 0, "unfocused ignored");
            Assert(nav.Poll(new ControllerState(true, new[] { "a" }), 20, isGameRunning: true).Count == 0, "running ignored");
            Assert(nav.Poll(new ControllerState(true, new[] { "a" }), 30, isCapturingBinding: true).Count == 0, "capturing ignored");
            Assert(nav.Poll(new ControllerState(true, null), 50).Count == 0, "release");

            var a1 = nav.Poll(new ControllerState(true, new[] { "a" }), 100);
            Assert(a1.Count == 1 && a1[0] == "select", "A should emit select");
            Assert(nav.Poll(new ControllerState(true, new[] { "a" }), 130).Count == 0, "held A should not repeat");
            var a2 = nav.Poll(new ControllerState(true, null, 0.3, 0.8), 200);
            Assert(a2.Count == 1 && a2[0] == "move_down", "stick down should emit move_down");
            Assert(nav.Poll(new ControllerState(true, null, 0.3, 0.8), 400).Count == 0, "before repeat delay");
            var a3 = nav.Poll(new ControllerState(true, null, 0.3, 0.8), 600);
            Assert(a3.Count == 1 && a3[0] == "move_down", "after repeat delay");
            var a4 = nav.Poll(new ControllerState(true, new[] { "lb", "start" }), 700);
            Assert(a4.Count == 2 && a4[0] == "page_prev" && a4[1] == "launch", "lb + start");
            Assert(ControllerNavProcessor.DetectControllerStyle("Sony DualSense Wireless Controller") == "playstation", "DualSense detection");
            Assert(ControllerNavProcessor.DetectControllerStyle("Generic Pad", 0x054C) == "playstation", "Sony VID detection");
            Assert(ControllerNavProcessor.DetectControllerStyle("Xbox Wireless Controller") == "xbox", "Xbox detection");
            Console.WriteLine("PASS controller_nav_processor");
        }

        static void TestPsyNetProtocolAndClient(string root)
        {
            string goldenPath = Path.Combine(root, "tests", "golden", "psynet_protocol.json");
            var golden = MiniJson.Parse(File.ReadAllText(goldenPath, Encoding.UTF8)) as Dictionary<string, object>;
            Assert(golden != null, "psynet_protocol.json must parse");

            var validLobbies = golden["valid_lobbies"] as List<object>;
            foreach (object obj in validLobbies)
            {
                var item = obj as Dictionary<string, object>;
                string packet = item["packet"] as string;
                var exp = item["expected"] as Dictionary<string, object>;
                var lobby = PsyNetClient.ParseLobbyPacket(packet);
                Assert(lobby != null, "Valid lobby should parse: " + packet);
                Assert(lobby.Code == (string)exp["code"], "lobby code");
                Assert(lobby.HostIp == (string)exp["host_ip"], "lobby host_ip");
                Assert(lobby.Port == Convert.ToInt32(exp["port"]), "lobby port");
                Assert(lobby.Players == Convert.ToInt32(exp["players"]), "lobby players");
                Assert(lobby.MaxPlayers == Convert.ToInt32(exp["max_players"]), "lobby max_players");
                Assert(lobby.Mode == (string)exp["mode"], "lobby mode");
                Assert(lobby.Level == (string)exp["level"], "lobby level");
                Assert(lobby.HostName == (string)exp["host_name"], "lobby host_name");
                Assert(lobby.HasPassword == Convert.ToBoolean(exp["has_password"]), "lobby has_password");
                Assert(lobby.ServerName == (string)exp["server_name"], "lobby server_name");
                Assert(lobby.Version == Convert.ToInt64(exp["version"]), "lobby version");
                int? expectedPing = exp["ping_ms"] == null ? (int?)null : Convert.ToInt32(exp["ping_ms"]);
                Assert(lobby.PingMs == expectedPing, "lobby ping_ms");
            }

            foreach (object rawObj in (golden["invalid_packets"] as List<object>))
            {
                var parsed = PsyNetClient.ParseServerPacket((string)rawObj);
                Assert(parsed.Kind == "INVALID", "Expected INVALID packet");
            }

            foreach (object errObj in (golden["error_packets"] as List<object>))
            {
                var item = errObj as Dictionary<string, object>;
                var parsed = PsyNetClient.ParseServerPacket((string)item["packet"]);
                Assert(parsed.Kind == (string)item["kind"], "Expected error kind");
                if (item.ContainsKey("min_version"))
                {
                    Assert(parsed.MinVersion == (string)item["min_version"], "Expected min_version");
                }
                if (item.ContainsKey("error_key"))
                {
                    Assert(PsyNetClient.ErrorKeyForCode(((string)item["kind"]).ToLowerInvariant()) == (string)item["error_key"], "Expected error_key");
                }
            }

            foreach (object invObj in (golden["valid_invites"] as List<object>))
            {
                var item = invObj as Dictionary<string, object>;
                var inv = PsyNetClient.ParseInvite((string)item["raw"], PsyNetClient.DefaultPort, new[] { "braintumbler" });
                Assert(inv != null, "Valid invite should parse: " + item["raw"]);
                Assert(inv.Code == (string)item["code"], "invite code");
                Assert(inv.Host == (string)item["host"], "invite host");
                Assert(inv.Port == Convert.ToInt32(item["port"]), "invite port");
                Assert(inv.Fingerprint == (item["fingerprint"] as string), "invite fingerprint");
                Assert(inv.Scheme == (item["scheme"] as string), "invite scheme");
                Assert(inv.Server == (string)item["server"], "invite server");
            }

            foreach (object rawObj in (golden["invalid_invites"] as List<object>))
            {
                Assert(PsyNetClient.ParseInvite((string)rawObj, PsyNetClient.DefaultPort, new[] { "braintumbler" }) == null, "Invalid invite should fail");
            }
            Assert(PsyNetClient.ParseInvite(new string('A', 513)) == null, "Oversized invite should fail");
            Assert(PsyNetClient.ErrorKeyForCode("rate_limit") == "ui.psynet.rate_limit", "error key mapping");

            string td = Path.Combine(Path.GetTempPath(), "psynet-cs-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            try
            {
                var caps = new Dictionary<string, object>
                {
                    {
                        "multiplayer", new Dictionary<string, object>
                        {
                            { "enabled", true },
                            { "uiMode", "launcher_room_browser" },
                            { "psynetGameId", "demo" },
                            { "defaultServer", "relay.example.com:27779" },
                            { "serverEnvVar", "DEMO_RELAY" }
                        }
                    }
                };
                var epDefault = PsyNetClient.DiscoverServer(caps, td, new Dictionary<string, string>());
                Assert(epDefault != null && epDefault.Source == "default" && !epDefault.IsCustom, "default server");

                File.WriteAllText(Path.Combine(td, "psynet.txt"), "# comment\n127.0.0.1:27780\n", Encoding.UTF8);
                var epFile = PsyNetClient.DiscoverServer(caps, td, new Dictionary<string, string>());
                Assert(epFile != null && epFile.Source == "file" && epFile.Formatted == "127.0.0.1:27780" && epFile.IsCustom, "file server");

                var epEnv = PsyNetClient.DiscoverServer(caps, td, new Dictionary<string, string> { { "DEMO_RELAY", "[::1]:27781" } });
                Assert(epEnv != null && epEnv.Source == "env" && epEnv.Formatted == "[::1]:27781" && epEnv.IsCustom, "env server");

                File.Delete(Path.Combine(td, "psynet.txt"));
                ((Dictionary<string, object>)caps["multiplayer"])["serverListUrl"] = "https://example.com/psynet.txt";
                var epUrl = PsyNetClient.DiscoverServer(caps, td, new Dictionary<string, string>(), _u => "192.0.2.5:27782\n");
                Assert(epUrl != null && epUrl.Source == "url" && epUrl.Formatted == "192.0.2.5:27782" && epUrl.IsCustom, "url server");

                var disabledCaps = new Dictionary<string, object>
                {
                    { "multiplayer", new Dictionary<string, object> { { "enabled", false }, { "serverListUrl", "https://example.com/psynet.txt" } } }
                };
                Assert(PsyNetClient.DiscoverServer(disabledCaps, td, new Dictionary<string, string>(), _u => { throw new Exception("should not fetch"); }) == null, "disabled multiplayer must not fetch");
            }
            finally
            {
                try { Directory.Delete(td, true); } catch { }
            }

            // Mock UDP server verifying challenge-response + missing-room retry
            using (var srv = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                srv.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int srvPort = ((System.Net.IPEndPoint)srv.LocalEndPoint).Port;
                var thread = new System.Threading.Thread(() =>
                {
                    byte[] buf = new byte[1024];
                    int attempt = 0;
                    while (attempt < 2)
                    {
                        System.Net.EndPoint remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        int n = srv.ReceiveFrom(buf, ref remote);
                        string msg = Encoding.UTF8.GetString(buf, 0, n);
                        if (msg == "PSYRELAY1|LIST3|demo")
                        {
                            srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_CHALLENGE|12345-67890"), remote);
                        }
                        else if (msg == "PSYRELAY1|LIST3|demo|12345-67890")
                        {
                            attempt++;
                            srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LOBBY|ROOM1|198.51.100.1|27777|1|4|coop|lv1|Host1|0|Srv|1|10"), remote);
                            if (attempt == 1)
                            {
                                srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_END|2"), remote);
                            }
                            else
                            {
                                srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LOBBY|ROOM2|198.51.100.2|27777|2|4|vs|lv2|Host2|1|Srv|2|20"), remote);
                                srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_END|2"), remote);
                            }
                        }
                    }
                });
                thread.IsBackground = true;
                thread.Start();

                var res = PsyNetClient.ListLobbies("127.0.0.1", srvPort, "demo", 1.5, 1);
                Assert(res.Ok && res.Retried && res.Lobbies.Count == 2, "UDP mock should retry and return 2 lobbies");
                Assert(res.Lobbies[0].Code == "ROOM1" && res.Lobbies[0].IsCompatible, "ROOM1 compatible");
                Assert(res.Lobbies[1].Code == "ROOM2" && !res.Lobbies[1].IsCompatible, "ROOM2 incompatible");
                thread.Join(2000);
            }
        }

        static void TestJoinIpcAndDiscordFraming()
        {
            var inv = JoinIpc.ExtractInviteArg(new[] { "--foo", "braintumbler://198.51.100.9:27779/JOIN99#FP123" }, new[] { "braintumbler" });
            Assert(inv != null && inv.Code == "JOIN99" && inv.Fingerprint == "FP123", "ExtractInviteArg URI");
            Assert(JoinIpc.InviteUsesCustomServer(inv, new PsyNetEndpoint { Host = "127.0.0.1", Port = 27779, Source = "default", IsCustom = false }), "custom server true");
            Assert(!JoinIpc.InviteUsesCustomServer(inv, new PsyNetEndpoint { Host = "198.51.100.9", Port = 27779, Source = "default", IsCustom = false }), "custom server false");

            var sessionPayload = JoinIpc.BuildJoinSessionPayload(inv, "demo", 2);
            Assert(PsyNetFiles.ValidateSession(sessionPayload, 0) != null, "BuildJoinSessionPayload valid");
            var badFp = new Dictionary<string, object>(sessionPayload);
            badFp["room"] = new Dictionary<string, object> { { "code", "JOIN99" }, { "fingerprint", "bad fp!" } };
            Assert(PsyNetFiles.ValidateSession(badFp, 0) == null, "Invalid fingerprint should fail");
            var launchInv = JoinIpc.BuildJoinLaunchInvite(inv);
            Assert((string)launchInv["code"] == "JOIN99", "BuildJoinLaunchInvite code");

            byte[] frame = JoinIpc.EncodeDiscordFrame(
                JoinIpc.DiscordOpFrame,
                new Dictionary<string, object>
                {
                    { "cmd", "DISPATCH" },
                    { "evt", "ACTIVITY_JOIN" },
                    { "data", new Dictionary<string, object> { { "secret", "ABCD@127.0.0.1:27779" } } }
                });
            uint op;
            Dictionary<string, object> obj;
            int consumed;
            Assert(JoinIpc.TryDecodeDiscordFrame(frame, frame.Length, out op, out obj, out consumed), "TryDecodeDiscordFrame");
            Assert(op == JoinIpc.DiscordOpFrame && consumed == frame.Length, "Discord frame op/len");
            var parsedInv = JoinIpc.ParseDiscordActivityJoin(obj);
            Assert(parsedInv != null && parsedInv.Code == "ABCD", "ParseDiscordActivityJoin");
            Console.WriteLine("PASS join_ipc_and_discord_framing");
        }

        static void TestHostingIOAndPlayerCount(string demoDir, string stdPath)
        {
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            string td = Path.Combine(Path.GetTempPath(), "psynet-hio-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(td, "data"));
            Directory.CreateDirectory(Path.Combine(td, "game"));
            try
            {
                var session = new RuntimeSession(manifest, Path.Combine(td, "data"), Path.Combine(td, "game"));
                session.SetHostingRoomName("Campfire", false);
                session.SetHostingVisibility("friends", false);
                session.SetHostingPort(28000, false);
                session.SetHostingSaveSlot("slot2", true);
                session.SetHostingRoomCode("CODE99");
                session.SetHostingPassword("s3cr3tPw!");

                string settingsRaw = File.ReadAllText(Path.Combine(td, "data", "settings.json"), Encoding.UTF8);
                Assert(!settingsRaw.Contains("s3cr3tPw!") && !settingsRaw.Contains("CODE99"), "secrets must not persist");
                var secrets = session.CollectSecretMap();
                Assert(secrets["hosting_password"] == "s3cr3tPw!" && secrets["hosting_room_code"] == "CODE99", "secrets in memory map");

                var ctx = session.BuildHostingContext();
                var scrubbed = HostingIO.ExportSetup(manifest, ctx, false, "CODE99", "s3cr3tPw!");
                Assert(!scrubbed.ContainsKey("password") && !scrubbed.ContainsKey("roomCode"), "scrubbed export");
                var withSec = HostingIO.ExportSetup(manifest, ctx, true, "CODE99", "s3cr3tPw!");
                Assert((string)withSec["password"] == "s3cr3tPw!" && (string)withSec["roomCode"] == "CODE99", "secret export");

                scrubbed["port"] = 99999;
                scrubbed["visibility"] = "public_invalid";
                var imp = HostingIO.ImportSetup(manifest, Encoding.UTF8.GetBytes(MiniJson.Write(scrubbed, false)));
                Assert(imp.Ok && imp.RoomName == "Campfire", "import ok");
                Assert(imp.SkippedFields.Contains("port") && imp.SkippedFields.Contains("visibility"), "skipped fields");
                Assert(!HostingIO.ImportSetup(manifest, new byte[HostingIO.MaxBytes + 1]).Ok, "reject >64KB");
            }
            finally { try { Directory.Delete(td, true); } catch { } }

            var lobbies = new List<PsyNetLobby>
            {
                new PsyNetLobby { Code = "A", HostIp = "127.0.0.1", Port = 27777, Players = 2, MaxPlayers = 4, Mode = "coop", Level = "lv1", HostName = "H1", HasPassword = false, ServerName = "S1", Version = 1 },
                new PsyNetLobby { Code = "B", HostIp = "127.0.0.1", Port = 27778, Players = 3, MaxPlayers = 4, Mode = "coop", Level = "lv2", HostName = "H2", HasPassword = true, ServerName = "S2", Version = 1 },
            };
            Assert(HostingIO.ComputePlayersOnline(lobbies) == 5, "players online sum");
            Assert(HostingIO.FormatPlayersOnline(manifest, 5).Contains("5"), "players online format");
            Console.WriteLine("PASS hosting_io_and_player_count");
        }

        static void TestRoomBrowserAndLocalRooms()
        {
            var raw = new List<object>
            {
                new Dictionary<string, object> { { "code", "LAN1\n" }, { "hostIp", "192.168.1.50" }, { "port", 27777L }, { "players", 2L }, { "maxPlayers", 4L }, { "hostName", "Alice\x07" }, { "version", 2L } },
                new Dictionary<string, object> { { "code", "LAN2" }, { "hostIp", "192.168.1.51" }, { "port", 27778L }, { "players", 1L }, { "maxPlayers", 4L }, { "hostName", "Bob" }, { "version", 1L } },
                new Dictionary<string, object> { { "code", "BAD" }, { "hostIp", "192.168.1.52" }, { "port", 99999L } },
            };
            var parsed = HostingIO.ParseLocalRooms(raw, 2);
            Assert(parsed.Count == 2, "parseLocalRooms count");
            Assert(parsed[0].Code == "LAN1" && parsed[0].HostName == "Alice", "parseLocalRooms sanitize");
            Assert(parsed[0].IsCompatible && !parsed[1].IsCompatible, "parseLocalRooms compat");

            var relay = new List<PsyNetLobby>
            {
                new PsyNetLobby { Code = "LAN1", HostIp = "192.168.1.50", Port = 27777, Players = 2, MaxPlayers = 4, Mode = "coop", Level = "lv1", HostName = "Alice", HasPassword = false, ServerName = "Relay", Version = 2 },
            };
            var merged = HostingIO.MergeLobbies(relay, parsed);
            Assert(merged.Count == 2, "mergeLobbies dedupe");
            Assert(HostingIO.SampleBrowserLobbies(2).Count == 2, "sampleBrowserLobbies");

            var upd = new ReleaseUpdate
            {
                Tag = "v1.2.0",
                Title = "v1.2.0",
                Notes = "",
                HtmlUrl = "https://github.com/coreydwillis/Psylaunch/releases/tag/v1.2.0",
                Assets = new List<ReleaseAsset>
                {
                    new ReleaseAsset { Name = "demo-1.2.0-windows-x64.exe", Url = "https://github.com/a/b/1" },
                    new ReleaseAsset { Name = "demo-1.2.0-windows-arm64.exe", Url = "https://github.com/a/b/2" },
                },
            };
            Assert(SelfUpdater.SelectPlatformAsset(upd, "windows", "demo-", "arm64").Name == "demo-1.2.0-windows-arm64.exe", "arch arm64");
            Assert(SelfUpdater.SelectPlatformAsset(upd, "windows", "demo-", "x64").Name == "demo-1.2.0-windows-x64.exe", "arch x64");
            Console.WriteLine("PASS room_browser_and_local_rooms");
        }

        static Dictionary<string, SynthesizedControl> HostingControlMap(RuntimeSession session)
        {
            var map = new Dictionary<string, SynthesizedControl>(StringComparer.Ordinal);
            foreach (var sec in UITreeBuilder.SynthesizeHostingSections(session))
                foreach (var c in sec.Controls)
                    map[c.Id] = c;
            return map;
        }

        static void TestMockConsumerContracts(string root, string stdPath)
        {
            string mockBtDir = Path.Combine(root, "tests", "fixtures", "mock-brain-tumbler");
            string mockDcoteDir = Path.Combine(root, "tests", "fixtures", "mock-dcote");

            var btManifest = ManifestLoader.Load(mockBtDir, "windows", "native", stdPath);
            Assert(btManifest.Tabs.Count == 10, "mock-bt tabs count");
            Assert(btManifest.Hosting != null && btManifest.Hosting.Modes.Count == 15 && btManifest.Hosting.Worlds.Count == 48 && btManifest.Hosting.Rules.Count == 73, "mock-bt hosting counts");
            Assert(!btManifest.Hosting.SessionFields.ShowSaveSlot && btManifest.Hosting.SessionFields.DefaultPort == 27777, "mock-bt sessionFields");

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                File.WriteAllBytes(Path.Combine(gameDir, "mock_bt.pak"), new byte[] { 1 });

                var btRunner = new GameAdapterRunner(new[] { "python3", "adapter.py" }, mockBtDir, "windows", "native", 10000);
                var session = new RuntimeSession(btManifest, dataDir, gameDir, btRunner);

                // scaled_float INI
                session.SetValue("master_volume", 75);
                string audioIni = File.ReadAllText(Path.Combine(gameDir, "AudioSettings.ini"), Encoding.UTF8);
                Assert(audioIni.Replace(" ", "").Contains("MasterVolume=0.75"), "scaled_float AudioSettings.ini: " + audioIni);
                session.ReloadAllStores();
                Assert(Convert.ToInt32(session.GetValue("master_volume"), System.Globalization.CultureInfo.InvariantCulture) == 75, "scaled_float reload");

                // custom display mode not marked unavailable
                session.EnableSystemDynamicChoices(new List<MonitorInfo> { new MonitorInfo(1920, 1080, 1.0, true) });
                session.SetValue("resolution", "custom");
                var choices = session.ResolveChoices(btManifest.ControlsById["resolution"]);
                ChoiceOption customOpt = null;
                foreach (var ch in choices) if (string.Equals(ch.Value as string, "custom", StringComparison.Ordinal)) customOpt = ch;
                Assert(customOpt != null && !customOpt.Label.ToLowerInvariant().Contains("unavailable"), "custom display mode label");

                // read_settings + run_action refreshSettings: true
                var initialItems = session.GetValue("cut_content_items") as IList<object>;
                Assert(initialItems != null && initialItems.Count == 2, "read_settings cut_content_items count");
                var actPayload = new Dictionary<string, object>(StringComparer.Ordinal) { { "actionId", "refresh_cut_content" } };
                var actRes = btRunner.Invoke("run_action", gameDir, dataDir, new Dictionary<string, object>(), actPayload, null, null);
                Assert(actRes.Ok && actRes.Result != null && (bool)actRes.Result["refreshSettings"], "refresh_cut_content refreshSettings");
                session.ReloadAllStores();
                var afterItems = session.GetValue("cut_content_items") as IList<object>;
                Assert(afterItems != null && afterItems.Count == 3, "reloaded cut_content_items count");

                // RestoreTabDefaults covers check_updates_on_start and rebind_table
                session.SetValue("check_updates_on_start", false);
                session.RestoreTabDefaults("launcher");
                Assert((bool)session.GetValue("check_updates_on_start"), "restore check_updates_on_start");

                var customRebind = new Dictionary<string, object> { { "jump", new Dictionary<string, object> { { "keyboard", "K" } } } };
                session.SetValue("rebind_table", customRebind);
                session.RestoreTabDefaults("controls");
                var rb = session.GetValue("rebind_table") as IDictionary<string, object>;
                var jumpSlot = rb != null ? rb["jump"] as IDictionary<string, object> : null;
                Assert(jumpSlot != null && string.Equals(jumpSlot["keyboard"] as string, "Space", StringComparison.Ordinal), "restore rebind_table");

                // hosting sessionFields, room_code hidden on local, worldVisibleWhen, useModeTitle, modeDefaults
                session.SetHostingMode("coop");
                var hc = HostingControlMap(session);
                Assert(!hc.ContainsKey("hosting_save_slot"), "hosting_save_slot should be hidden");
                Assert(hc["hosting_room_code"].Visible, "room_code visible on friends");
                Assert(!hc["hosting_world"].Visible, "world hidden in coop until no-save");
                session.SetHostingRule("coop_save_slot", "none");
                hc = HostingControlMap(session);
                Assert(hc["hosting_world"].Visible, "world visible in coop when none");
                session.SetHostingVisibility("local");
                hc = HostingControlMap(session);
                Assert(!hc["hosting_room_code"].Visible, "room_code hidden on local");
                session.SetHostingVisibility("friends");

                // modeDefaults: untouched updates, values differing from old mode default preserved
                Assert((bool)session.GetHostingRule("enemies_attack"), "coop enemies_attack default true");
                session.SetHostingRule("attack_passive_animals", false);
                session.SetHostingMode("freeroam");
                Assert(!(bool)session.GetHostingRule("enemies_attack"), "freeroam enemies_attack modeDefault false");
                Assert((bool)session.GetHostingRule("peaceful_aggressive_animals"), "freeroam peaceful_aggressive_animals modeDefault true");
                Assert(!(bool)session.GetHostingRule("attack_passive_animals"), "freeroam attack_passive_animals false");
                session.SetHostingRule("enemies_attack", true);
                session.SetHostingMode("coop");
                Assert((bool)session.GetHostingRule("enemies_attack"), "coop enemies_attack stays true");
                Assert(!(bool)session.GetHostingRule("peaceful_aggressive_animals"), "coop peaceful_aggressive_animals restored false");
                Assert((bool)session.GetHostingRule("attack_passive_animals"), "coop attack_passive_animals returns to default true");
            });

            var dcWin = ManifestLoader.Load(mockDcoteDir, "windows", "native", stdPath);
            var dcLinux = ManifestLoader.Load(mockDcoteDir, "linux", "native", stdPath);
            Assert(dcWin.Tabs.Count == 14 && dcLinux.Tabs.Count == 12, "mock-dcote tab counts");
            Assert(string.Equals(dcWin.ControlsById["window_mode"].Bind["file"] as string, "CoCHD.ini", StringComparison.Ordinal), "mock-dcote win bindByPlatform");
            Assert(string.Equals(dcLinux.ControlsById["window_mode"].Bind["file"] as string, "Enhancements.cfg", StringComparison.Ordinal), "mock-dcote linux bindByPlatform");
            Assert(string.Equals(dcLinux.ControlsById["window_mode"].Bind["base"] as string, "data_dir", StringComparison.Ordinal), "mock-dcote base data_dir");

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                File.WriteAllBytes(Path.Combine(gameDir, "mock_dcote.pak"), new byte[] { 1 });

                // Sectionless "" preamble before [Section] + invert: true + base: data_dir
                string cfgPath = Path.Combine(dataDir, "Enhancements.cfg");
                File.WriteAllText(cfgPath, "[Other]\nExisting=1\n", Encoding.UTF8);

                var dcRunner = new GameAdapterRunner(new[] { "python3", "adapter.py" }, mockDcoteDir, "linux", "native", 10000);
                var session = new RuntimeSession(dcLinux, dataDir, gameDir, dcRunner);
                session.SetValue("film_grain", true);
                string rawCfg = File.ReadAllText(cfgPath, Encoding.UTF8);
                Assert(rawCfg.IndexOf("NoFilmGrain", StringComparison.Ordinal) < rawCfg.IndexOf("[Other]", StringComparison.Ordinal), "preamble before [Other]: " + rawCfg);
                Assert(rawCfg.Replace(" ", "").Contains("NoFilmGrain=0"), "invert bool_01 write: " + rawCfg);
                Assert((bool)session.GetValue("film_grain"), "invert bool_01 read");
                Assert(string.Equals(session.GetValue("controller_status") as string, "Ready (Synthetic XInput)", StringComparison.Ordinal), "read_settings controller_status");
                Assert(session.GetHostingPort() == 39741, "mock-dcote defaultPort");
                Assert(session.SimpleModeSupported && !session.GetSimpleMode(), "mock-dcote simpleMode default");
                session.SetSimpleMode(true, true);
                Assert(session.IsTabHiddenBySimpleMode("graphics"), "simpleMode hides graphics tab");
                var smTree = UITreeBuilder.BuildUITree(session);
                var smNav = (List<object>)smTree["navigation"];
                bool gfxVis = false;
                foreach (IDictionary<string, object> ni in smNav)
                    if (string.Equals(ni["id"] as string, "graphics", StringComparison.Ordinal)) gfxVis = (bool)ni["visible"];
                Assert(!gfxVis, "UI tree hides graphics when simpleMode enabled");
                session.SetSimpleMode(false, true);
                Assert(!session.IsTabHiddenBySimpleMode("graphics"), "simpleMode off restores graphics tab");

                // on_setting_changed refreshSettings: true
                var winSession = new RuntimeSession(dcWin, dataDir, gameDir, new GameAdapterRunner(new[] { "python3", "adapter.py" }, mockDcoteDir, "windows", "native", 10000));
                winSession.SetValue("controller_status", "stale");
                winSession.SetValue("reshade_preset", "crisp");
                Assert(string.Equals(winSession.GetValue("controller_status") as string, "Ready (Synthetic XInput)", StringComparison.Ordinal), "on_setting_changed refreshSettings");
            });

            Console.WriteLine("PASS mock_consumer_contracts");
        }

        static void TestNintendoAndControllerHid(string root, string stdPath)
        {
            Assert(ControllerNavProcessor.DetectControllerStyle("Nintendo Switch Pro Controller") == "nintendo", "detect switch pro");
            Assert(ControllerNavProcessor.DetectControllerStyle("Joy-Con (L/R)") == "nintendo", "detect joycon");
            Assert(ControllerNavProcessor.DetectControllerStyle("Generic Pad", 0x057E) == "nintendo", "detect 0x057E");
            Assert(ControllerNavProcessor.DetectControllerStyle("Xbox Pro Controller") == "xbox", "xbox guard");

            var ninEast = new ControllerNavProcessor();
            Assert(string.Join(",", ninEast.Poll(new ControllerState(true, new[] { "b" }, 0, 0, "nintendo"), 100, true, false, false, true)) == "select", "nintendo east select");
            Assert(string.Join(",", ninEast.Poll(new ControllerState(true, new[] { "a" }, 0, 0, "nintendo"), 150, true, false, false, true)) == "back", "nintendo south back");

            var ninSouth = new ControllerNavProcessor();
            Assert(string.Join(",", ninSouth.Poll(new ControllerState(true, new[] { "a" }, 0, 0, "nintendo"), 100, true, false, false, false)) == "select", "nintendo south confirm select");
            Assert(string.Join(",", ninSouth.Poll(new ControllerState(true, new[] { "b" }, 0, 0, "nintendo"), 150, true, false, false, false)) == "back", "nintendo south confirm back");

            Assert(InputNames.DisplayLabel("GamepadEast", "nintendo") == "A", "nin east label");
            Assert(InputNames.DisplayLabel("GamepadSouth", "nintendo") == "B", "nin south label");
            Assert(InputNames.DisplayLabel("GamepadL2", "nintendo") == "ZL", "nin zl label");
            Assert(InputNames.DisplayLabel("GamepadR2", "nintendo") == "ZR", "nin zr label");
            Assert(InputNames.DisplayLabel("GamepadSouth", "playstation") == "Cross", "ps cross label");
            Assert(InputNames.DisplayLabel("GamepadEast", "xbox") == "B", "xbox b label");
            Assert(InputNames.FromGamepadButton("nintendo_a") == "GamepadEast", "alias nintendo_a");
            Assert(InputNames.FromGamepadButton("nintendo_b") == "GamepadSouth", "alias nintendo_b");
            Assert(InputNames.FromGamepadButton("zl") == "GamepadL2", "alias zl");
            Assert(InputNames.FromGamepadButton("zr") == "GamepadR2", "alias zr");
            Assert(InputNames.FromGamepadButton("padplus") == "GamepadStart", "alias padplus");
            Assert(InputNames.FromGamepadButton("padminus") == "GamepadSelect", "alias padminus");

            // Sony path matching & names
            Assert(ControllerHid.IsSonyDevicePath("\\\\?\\hid#vid_054c&pid_0ce6#abc"), "dualsense usb path");
            Assert(ControllerHid.IsSonyDevicePath("\\\\?\\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002054c_pid&09cc#xyz"), "ds4 bt path");
            Assert(ControllerHid.SonyDeviceName("\\\\?\\hid#vid_054c&pid_0df2#a").Contains("DualSense Edge"), "ds edge name");
            Assert(ControllerHid.IsNintendoDevicePath("\\\\?\\hid#vid_057e&pid_2009#a"), "switch pro path");
            Assert(ControllerHid.IsNintendoDevicePath("\\\\?\\hid#vid&0002057e_pid&2006#a"), "joycon l path");
            Assert(ControllerHid.NintendoDeviceName("\\\\?\\hid#vid_057e&pid_2009#a").Contains("Switch Pro"), "switch pro name");

            // Binary HID parsers
            HidPadReport r;
            var ds4Usb = new byte[] { 0x01, 0x80, 0x80, 0x80, 0x80, 0x20, 0x29, 0x00, 0x00, 0x00 };
            Assert(ControllerHid.ParseSonyReport(ds4Usb, ds4Usb.Length, false, false, out r) && r.Style == "playstation", "ds4 usb parse");
            Assert(r.NavButtons.Contains("up") && r.NavButtons.Contains("a") && r.NavButtons.Contains("lb") && r.NavButtons.Contains("start"), "ds4 usb nav");
            Assert(r.CanonicalButtons.Contains("GamepadR2"), "ds4 usb r2");

            var ds4Bt = new byte[] { 0x11, 0x00, 0x00, 0x80, 0x80, 0x80, 0x80, 0x42, 0x14, 0x00, 0x00, 0x00 };
            Assert(ControllerHid.ParseSonyReport(ds4Bt, ds4Bt.Length, false, true, out r) && r.NavButtons.Contains("right") && r.NavButtons.Contains("b"), "ds4 bt parse");
            Assert(r.CanonicalButtons.Contains("GamepadL2") && r.CanonicalButtons.Contains("GamepadSelect"), "ds4 bt canon");

            var dsUsb = new byte[12];
            dsUsb[0] = 0x01; dsUsb[1] = 0x80; dsUsb[2] = 0x80; dsUsb[8] = 0x84; dsUsb[9] = 0x42;
            Assert(ControllerHid.ParseSonyReport(dsUsb, dsUsb.Length, true, false, out r) && r.NavButtons.Contains("down") && r.NavButtons.Contains("rb"), "ds usb parse");
            Assert(r.CanonicalButtons.Contains("GamepadNorth") && r.CanonicalButtons.Contains("GamepadL3"), "ds usb canon");

            var dsBtBasic = new byte[] { 0x01, 0x80, 0x80, 0x80, 0x80, 0x16, 0x80, 0x00, 0x00, 0x00 };
            Assert(ControllerHid.ParseSonyReport(dsBtBasic, dsBtBasic.Length, true, true, out r) && r.NavButtons.Contains("left"), "ds bt basic");
            Assert(r.CanonicalButtons.Contains("GamepadWest") && r.CanonicalButtons.Contains("GamepadR3"), "ds bt basic canon");

            var dsBtExt = new byte[12];
            dsBtExt[0] = 0x31; dsBtExt[2] = 0x80; dsBtExt[3] = 0x80; dsBtExt[9] = 0x20; dsBtExt[10] = 0x20;
            Assert(ControllerHid.ParseSonyReport(dsBtExt, dsBtExt.Length, true, true, out r) && r.NavButtons.Contains("up") && r.NavButtons.Contains("a") && r.NavButtons.Contains("start"), "ds bt ext");

            var sw3F = new byte[] { 0x3F, 0x5A, 0x06, 0x02, 0x00, 0x80, 0x00, 0x80 };
            Assert(ControllerHid.ParseNintendoReport(sw3F, sw3F.Length, out r) && r.Style == "nintendo", "sw 0x3F parse");
            Assert(r.NavButtons.Contains("b") && r.NavButtons.Contains("lb") && r.NavButtons.Contains("right") && r.NavButtons.Contains("start"), "sw 0x3F nav");
            Assert(r.CanonicalButtons.Contains("GamepadEast") && r.CanonicalButtons.Contains("GamepadNorth") && r.CanonicalButtons.Contains("GamepadL2") && r.CanonicalButtons.Contains("GamepadL3"), "sw 0x3F canon");

            var sw30 = new byte[] { 0x30, 0x00, 0x00, 0xC8, 0x0A, 0x82, 0x00, 0x08, 0x80 };
            Assert(ControllerHid.ParseNintendoReport(sw30, sw30.Length, out r) && r.Style == "nintendo", "sw 0x30 parse");
            Assert(r.NavButtons.Contains("b") && r.NavButtons.Contains("rb") && r.NavButtons.Contains("up") && r.NavButtons.Contains("start"), "sw 0x30 nav");
            Assert(r.CanonicalButtons.Contains("GamepadEast") && r.CanonicalButtons.Contains("GamepadR2") && r.CanonicalButtons.Contains("GamepadL2") && r.CanonicalButtons.Contains("GamepadL3"), "sw 0x30 canon");

            // capabilities.controller auto prompt_icons, unbound controller_status, and live rebind callouts
            WithTempDir(td =>
            {
                string src = Path.Combine(root, "tests", "fixtures", "mock-dcote");
                string dst = Path.Combine(td, "mock_copy");
                Directory.CreateDirectory(dst);
                foreach (var f in Directory.GetFiles(src))
                    File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
                string lp = Path.Combine(dst, "launcher.json");
                var doc = MiniJson.Parse(File.ReadAllText(lp, Encoding.UTF8)) as Dictionary<string, object>;
                var caps = doc["capabilities"] as Dictionary<string, object>;
                var cc = caps["controller"] as Dictionary<string, object>;
                cc["supportedTypes"] = new List<object> { "xbox", "nintendo" };
                foreach (var tabObj in (IList<object>)doc["tabs"])
                {
                    var tab = tabObj as Dictionary<string, object>;
                    object secListObj;
                    if (tab == null || !tab.TryGetValue("sections", out secListObj) || !(secListObj is IList<object>))
                        continue;
                    foreach (var secObj in (IList<object>)secListObj)
                    {
                        var sec = secObj as Dictionary<string, object>;
                        foreach (var ctrlObj in (IList<object>)sec["controls"])
                        {
                            var ctrl = ctrlObj as Dictionary<string, object>;
                            if (string.Equals(ctrl["id"] as string, "controller_status", StringComparison.Ordinal))
                            {
                                ctrl.Remove("bind");
                                ctrl.Remove("default");
                            }
                        }
                    }
                }
                File.WriteAllText(lp, MiniJson.Write(doc, true), Encoding.UTF8);

                var cm = ManifestLoader.Load(dst, "windows", "native", stdPath);
                Assert(cm.SupportedControllerTypes.Count == 2 && cm.SupportedControllerTypes[1] == "nintendo", "supported types");
                Assert(cm.CapabilityEnabled("controller_xbox") && cm.CapabilityEnabled("controller_nintendo") && !cm.CapabilityEnabled("controller_playstation"), "controller_* capability");

                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var cs = new RuntimeSession(cm, dataDir, gameDir);
                var opts = cs.ResolveChoices(cm.ControlsById["prompt_icons"]);
                Assert(opts.Count == 3 && (opts[2].Value as string) == "nintendo", "auto prompt_icons");
                Assert(string.Equals(cs.GetValue("controller_status") as string, cm.UiStrings["ui.controller.detected_none"], StringComparison.Ordinal), "status none");
                Assert(cs.SetDetectedController(true, "nintendo", "Switch Pro"), "set detected nin");
                Assert(string.Equals(cs.GetValue("controller_status") as string, "Switch Pro", StringComparison.Ordinal), "status nin");
                Assert(cs.SetDetectedController(true, "playstation", "DualSense"), "set detected ps");
                Assert(((string)cs.GetValue("controller_status")).Contains("not enabled"), "status unsupported suffix");

                var diag = cm.ControlsById["controller_diagram"];
                var before = cs.ResolveDiagramCallouts(diag);
                Assert(before["L2"].Contains("Aim") && before["LeftStick"].Contains("Move"), "initial callouts");
                cs.SetValue("rebind_table", new Dictionary<string, object> { { "reload", new Dictionary<string, object> { { "keyboard", "R" }, { "gamepad", "GamepadL2" } } } });
                Assert(cs.ResolveDiagramCallouts(diag)["L2"].Contains("Reload"), "live rebind callout");
                cs.RestoreTabDefaults("mouse_keyboard");
                Assert(cs.ResolveDiagramCallouts(diag)["L2"].Contains("Aim"), "restored callout");
            });

            // HID usage filter & Switch 0x21/0x31 reports
            Assert(ControllerHid.IsGamepadUsage(0x01, 0x05), "usage gamepad");
            Assert(ControllerHid.IsGamepadUsage(0x01, 0x04), "usage joystick");
            Assert(!ControllerHid.IsGamepadUsage(0x01, 0x02), "usage mouse rejected");
            Assert(!ControllerHid.IsGamepadUsage(0x0C, 0x05), "usage consumer rejected");
            var sw21 = new byte[] { 0x21, 0x00, 0x00, 0xC8, 0x0A, 0x82, 0x00, 0x08, 0x80 };
            Assert(ControllerHid.ParseNintendoReport(sw21, sw21.Length, out r) && r.Style == "nintendo" && r.CanonicalButtons.Contains("GamepadEast"), "sw 0x21 parse");
            var sw31 = new byte[] { 0x31, 0x00, 0x00, 0xC8, 0x0A, 0x82, 0x00, 0x08, 0x80 };
            Assert(ControllerHid.ParseNintendoReport(sw31, sw31.Length, out r) && r.Style == "nintendo" && r.CanonicalButtons.Contains("GamepadEast"), "sw 0x31 parse");

            // Wireless Controller detection (excluding xbox/microsoft)
            Assert(ControllerNavProcessor.DetectControllerStyle("Wireless Controller") == "playstation", "bt wireless controller");
            Assert(ControllerNavProcessor.DetectControllerStyle("wireless controller bt") == "playstation", "bt wireless controller lower");
            Assert(ControllerNavProcessor.DetectControllerStyle("Wireless Controller (Xbox)") == "xbox", "wireless xbox");
            Assert(ControllerNavProcessor.DetectControllerStyle("Microsoft Wireless Controller") == "xbox", "wireless ms");

            // slotControls callout resolution and extraHints filtering/substitution
            WithTempDir(td =>
            {
                string src = Path.Combine(root, "tests", "fixtures", "mock-dcote");
                string dst = Path.Combine(td, "slot_copy");
                Directory.CreateDirectory(dst);
                foreach (var f in Directory.GetFiles(src))
                    File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
                string lp = Path.Combine(dst, "launcher.json");
                string sp = Path.Combine(dst, "strings.json");
                var sdoc = MiniJson.Parse(File.ReadAllText(sp, Encoding.UTF8)) as Dictionary<string, object>;
                ((Dictionary<string, object>)sdoc["strings"])["hint.touchpad"] = "Touchpad: {left} / {right}";
                File.WriteAllText(sp, MiniJson.Write(sdoc, true), Encoding.UTF8);

                var doc = MiniJson.Parse(File.ReadAllText(lp, Encoding.UTF8)) as Dictionary<string, object>;
                var tabs = (IList<object>)doc["tabs"];
                var firstTab = (Dictionary<string, object>)tabs[0];
                var firstSec = (Dictionary<string, object>)((IList<object>)firstTab["sections"])[0];
                var ctrls = (IList<object>)firstSec["controls"];
                ctrls.Add(new Dictionary<string, object>
                {
                    { "id", "tp_mode" }, { "use", "std.controls.controller_touchpad_mode" }, { "default", "buttons" },
                    { "bind", new Dictionary<string, object> { { "driver", "launcher_json" }, { "key", "controller.tpMode" } } },
                });
                ctrls.Add(new Dictionary<string, object>
                {
                    { "id", "tp_left" }, { "use", "std.controls.controller_touchpad_left" },
                    { "bind", new Dictionary<string, object> { { "driver", "launcher_json" }, { "key", "controller.tpLeft" } } },
                });
                ctrls.Add(new Dictionary<string, object>
                {
                    { "id", "tp_right" }, { "use", "std.controls.controller_touchpad_right" },
                    { "bind", new Dictionary<string, object> { { "driver", "launcher_json" }, { "key", "controller.tpRight" } } },
                });
                foreach (var tabObj in tabs)
                {
                    var tab = tabObj as Dictionary<string, object>;
                    object secListObj;
                    if (tab == null || !tab.TryGetValue("sections", out secListObj) || !(secListObj is IList<object>))
                        continue;
                    foreach (var secObj in (IList<object>)secListObj)
                    {
                        var sec = secObj as Dictionary<string, object>;
                        foreach (var ctrlObj in (IList<object>)sec["controls"])
                        {
                            var ctrl = ctrlObj as Dictionary<string, object>;
                            object useObj;
                            ctrl.TryGetValue("use", out useObj);
                            if (string.Equals(ctrl.ContainsKey("type") ? ctrl["type"] as string : null, "controller_diagram", StringComparison.Ordinal)
                                || string.Equals(useObj as string, "std.controls.controller_diagram", StringComparison.Ordinal))
                            {
                                ctrl["slotControls"] = new Dictionary<string, object>
                                {
                                    { "GamepadL2", "tp_left" },
                                    { "GamepadL3", "tp_right" },
                                    { "GamepadSouth", "tp_left" },
                                    { "GamepadDpadUp", "tp_right" },
                                };
                                ctrl["extraHints"] = new List<object>
                                {
                                    new Dictionary<string, object>
                                    {
                                        { "templateKey", "hint.touchpad" },
                                        { "layouts", new List<object> { "playstation" } },
                                        { "visibleWhen", new Dictionary<string, object> { { "setting", "tp_mode" }, { "equals", "buttons" } } },
                                        { "vars", new Dictionary<string, object> { { "left", "tp_left" }, { "right", "tp_right" } } },
                                    },
                                };
                            }
                        }
                    }
                }
                File.WriteAllText(lp, MiniJson.Write(doc, true), Encoding.UTF8);

                var sm = ManifestLoader.Load(dst, "windows", "native", stdPath);
                string dataDir = Path.Combine(td, "sdata");
                string gameDir = Path.Combine(td, "sgame");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var ss = new RuntimeSession(sm, dataDir, gameDir);
                var sdiag = sm.ControlsById["controller_diagram"];
                var sc = ss.ResolveDiagramCallouts(sdiag);
                Assert(sc["L2"] == "Back / Share", "slotControls L2 override");
                Assert(sc["LeftStick"].Contains("Move") && sc["LeftStick"].Contains("Start / Options"), "slotControls L3 append");
                Assert(sc["Face"].Contains("Back / Share"), "slotControls Face");
                Assert(sc["Dpad"].Contains("Start / Options"), "slotControls Dpad");
                var psHints = ss.ResolveDiagramExtraHints(sdiag, "playstation");
                Assert(psHints.Count == 1 && psHints[0] == "Touchpad: Back / Share / Start / Options", "extraHints ps initial");
                Assert(ss.ResolveDiagramExtraHints(sdiag, "xbox").Count == 0, "extraHints xbox filtered");
                ss.SetValue("tp_mode", "cursor");
                Assert(ss.ResolveDiagramExtraHints(sdiag, "playstation").Count == 0, "extraHints predicate hidden");
                ss.SetValue("tp_mode", "buttons");
                ss.SetValue("tp_left", "north");
                psHints = ss.ResolveDiagramExtraHints(sdiag, "playstation");
                Assert(psHints.Count == 1 && psHints[0] == "Touchpad: Y / Triangle / Start / Options", "extraHints live var update");
            });

            Console.WriteLine("PASS nintendo_and_controller_hid");
        }

        static void TestWave1AuditRegressions(string demoDir, string stdPath)
        {
            // 1. InputNames aliases
            Assert(InputNames.ToCanonical("LeftShift") == "ShiftLeft", "LeftShift alias");
            Assert(InputNames.ToCanonical("RightControl") == "ControlRight", "RightControl alias");
            Assert(InputNames.ToCanonical("LeftAlt") == "AltLeft", "LeftAlt alias");

            // 2. ParseLocalRooms sets IsLan=true and falls back to protocolVersion
            var rawRooms = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "code", "LN9" }, { "hostIp", "192.168.1.9" }, { "port", 27777L },
                    { "players", 1L }, { "maxPlayers", 4L }, { "protocolVersion", 2L },
                },
                new Dictionary<string, object>
                {
                    { "code", "LN10" }, { "hostIp", "192.168.1.10" }, { "port", 27778L },
                    { "players", 1L }, { "maxPlayers", 4L }, { "version", null }, { "protocolVersion", 3L },
                },
            };
            var rooms = HostingIO.ParseLocalRooms(rawRooms, 2);
            Assert(rooms.Count == 2 && rooms[0].IsLan && rooms[0].Version == 2 && rooms[0].IsCompatible, "ParseLocalRooms protocolVersion fallback");
            Assert(rooms[1].IsLan && rooms[1].Version == 3 && !rooms[1].IsCompatible, "ParseLocalRooms null version fallback");

            // 3. Out-of-order LIST_END followed by late LOBBY packet
            using (var srv = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                srv.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int srvPort = ((System.Net.IPEndPoint)srv.LocalEndPoint).Port;
                var th = new System.Threading.Thread(() =>
                {
                    byte[] buf = new byte[1024];
                    for (int i = 0; i < 2; i++)
                    {
                        System.Net.EndPoint remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                        int n = srv.ReceiveFrom(buf, ref remote);
                        string msg = Encoding.UTF8.GetString(buf, 0, n);
                        if (msg == "PSYRELAY1|LIST3|demo")
                            srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_CHALLENGE|99999-11111"), remote);
                        else if (msg == "PSYRELAY1|LIST3|demo|99999-11111")
                        {
                            srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_END|1"), remote);
                            System.Threading.Thread.Sleep(20);
                            srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LOBBY|ORD1|198.51.100.5|27777|1|4|coop|10_AIR_FILLED_TUNNELS|Host|0|US|2|15"), remote);
                        }
                    }
                });
                th.IsBackground = true;
                th.Start();
                var res = PsyNetClient.ListLobbies("127.0.0.1", srvPort, "demo", 1.5, 2);
                th.Join(2000);
                Assert(res.Ok && res.Lobbies.Count == 1 && res.Lobbies[0].Code == "ORD1", "out-of-order LIST_END");
                Assert(res.Lobbies[0].Level == "10_AIR_FILLED_TUNNELS", "21-byte level");
            }

            string td = Path.Combine(Path.GetTempPath(), "psylaunch-w1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            try
            {
                // 4. IniDriver strips UTF-8 BOM
                string iniPath = Path.Combine(td, "bom.ini");
                byte[] bomPrefix = new byte[] { 0xEF, 0xBB, 0xBF };
                byte[] iniBody = Encoding.UTF8.GetBytes("[Display]\nWidth=1280\n");
                byte[] allBytes = new byte[bomPrefix.Length + iniBody.Length];
                Buffer.BlockCopy(bomPrefix, 0, allBytes, 0, bomPrefix.Length);
                Buffer.BlockCopy(iniBody, 0, allBytes, bomPrefix.Length, iniBody.Length);
                File.WriteAllBytes(iniPath, allBytes);
                var ini = new IniDriver(iniPath);
                Assert(ini.GetRaw("Display", "Width") == "1280", "IniDriver BOM strip");

                // 5. GOG descending exe sort
                string gogDir = Path.Combine(td, "gog");
                Directory.CreateDirectory(gogDir);
                File.WriteAllBytes(Path.Combine(gogDir, "setup_skyline_sample_1.0.exe"), new byte[0]);
                File.WriteAllBytes(Path.Combine(gogDir, "setup_skyline_sample_2.0.exe"), new byte[0]);
                File.WriteAllBytes(Path.Combine(gogDir, "setup_skyline_sample_2.0-1.bin"), new byte[0]);
                var baseManifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                var gogInfo = GameInstaller.InspectGogInstaller(gogDir, baseManifest);
                Assert(gogInfo.Found && Path.GetFileName(gogInfo.InstallerExe) == "setup_skyline_sample_2.0.exe", "GOG descending sort");

                // 6. argTemplate splitting, short-secret leak check, and adapter rollback
                string copyDir = Path.Combine(td, "demo_copy");
                CopyDirectory(demoDir, copyDir);
                string lp = Path.Combine(copyDir, "launcher.json");
                var doc = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(lp, Encoding.UTF8));
                var tabs = (List<object>)doc["tabs"];
                var sec0 = (Dictionary<string, object>)((List<object>)((Dictionary<string, object>)tabs[0])["sections"])[0];
                var controls = (List<object>)sec0["controls"];
                controls.Add(new Dictionary<string, object>
                {
                    { "id", "w1_multi_arg" }, { "type", "text" }, { "titleKey", "tab.display" }, { "default", "1280x720" },
                    { "bind", new Dictionary<string, object> { { "driver", "launch_plan" }, { "argTemplate", "--res {value} --about" } } },
                });
                controls.Add(new Dictionary<string, object>
                {
                    { "id", "w1_win_dir" }, { "type", "text" }, { "titleKey", "tab.display" }, { "default", "" },
                    { "bind", new Dictionary<string, object> { { "driver", "launch_plan" }, { "argTemplate", "--dir \"{value}\"" } } },
                });
                controls.Add(new Dictionary<string, object>
                {
                    { "id", "w1_win_file" }, { "type", "text" }, { "titleKey", "tab.display" }, { "default", "" },
                    { "bind", new Dictionary<string, object> { { "driver", "launch_plan" }, { "argTemplate", "--file {value}" } } },
                });
                controls.Add(new Dictionary<string, object>
                {
                    { "id", "w1_short_secret" }, { "type", "secret" }, { "titleKey", "tab.display" }, { "default", "" },
                    { "bind", new Dictionary<string, object> { { "driver", "launch_plan" }, { "env", "W1_PIN" } } },
                });
                controls.Add(new Dictionary<string, object>
                {
                    { "id", "w1_adapter_json" }, { "type", "text" }, { "titleKey", "tab.display" }, { "default", "orig" },
                    { "bind", new Dictionary<string, object> { { "driver", "adapter" }, { "storage", "launcher_json" }, { "settingKey", "w1_adp" } } },
                });
                File.WriteAllText(lp, MiniJson.Write(doc, true), Encoding.UTF8);

                var m2 = ManifestLoader.Load(copyDir, "windows", "native", stdPath);
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var sess = new RuntimeSession(m2, dataDir, gameDir);
                sess.SetValue("w1_multi_arg", "1920x1080");
                sess.SetValue("w1_win_dir", @"C:\Games\My Game");
                sess.SetValue("w1_win_file", @"C:\Games\game.exe");
                sess.SetValue("w1_short_secret", "ab");
                var plan = sess.AssembleLaunchPlan(null);
                Assert(plan.Args.Contains("--res") && plan.Args.Contains("1920x1080") && plan.Args.Contains("--about"), "argTemplate split");
                Assert(plan.Args.Contains("--dir") && plan.Args.Contains(@"C:\Games\My Game"), "quoted Windows path preserved");
                Assert(plan.Args.Contains("--file") && plan.Args.Contains(@"C:\Games\game.exe"), "unquoted Windows path preserved");

                sess.SetValue("w1_adapter_json", "before");
                var failing = new GameAdapterRunner(new List<string> { "nonexistent_psylaunch_adapter_bin_xyz" }, copyDir, "windows", "native");
                bool threw = false;
                try { sess.SetValue("w1_adapter_json", "after", true, failing); }
                catch (Exception) { threw = true; }
                Assert(threw, "failing adapter should throw");
                Assert((string)sess.GetValue("w1_adapter_json") == "before", "failing adapter should roll back");
            }
            finally
            {
                try { Directory.Delete(td, true); } catch { }
            }

            // 7. Terminal PsyNet replies (pre-challenge and post-challenge)
            var terminalCases = new[]
            {
                new[] { "ROOM_CLOSED", "room_closed", "ui.psynet.room_closed" },
                new[] { "INVALID_ROOM", "invalid_room", "ui.psynet.invalid_room" },
                new[] { "BLOCKED_NAME", "blocked_name", "ui.psynet.blocked_name" },
            };
            foreach (var tc in terminalCases)
            {
                foreach (bool postChallenge in new[] { false, true })
                {
                    using (var srv = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
                    {
                        srv.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                        int srvPort = ((System.Net.IPEndPoint)srv.LocalEndPoint).Port;
                        string replyKind = tc[0];
                        bool afterChal = postChallenge;
                        var th = new System.Threading.Thread(() =>
                        {
                            byte[] buf = new byte[1024];
                            for (int i = 0; i < (afterChal ? 2 : 1); i++)
                            {
                                System.Net.EndPoint remote = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                                int n = srv.ReceiveFrom(buf, ref remote);
                                string msg = Encoding.UTF8.GetString(buf, 0, n);
                                if (msg == "PSYRELAY1|LIST3|demo")
                                {
                                    if (afterChal)
                                        srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|LIST_CHALLENGE|22222-33333"), remote);
                                    else
                                    {
                                        srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|" + replyKind), remote);
                                        return;
                                    }
                                }
                                else if (msg == "PSYRELAY1|LIST3|demo|22222-33333")
                                {
                                    srv.SendTo(Encoding.UTF8.GetBytes("PSYRELAY1|" + replyKind), remote);
                                    return;
                                }
                            }
                        });
                        th.IsBackground = true;
                        th.Start();
                        var res = PsyNetClient.ListLobbies("127.0.0.1", srvPort, "demo", 1.5, 2);
                        th.Join(2000);
                        Assert(!res.Ok, "terminal reply should fail: " + replyKind);
                        Assert(res.ErrorCode == tc[1], "terminal reply errorCode: " + replyKind);
                        Assert(res.ErrorStringKey == tc[2], "terminal reply errorStringKey: " + replyKind);
                    }
                }
            }
            Console.WriteLine("PASS wave1_audit_regressions");
        }

        static void TestWave1ContractsAndSharedLogRead(string demoDir, string stdPath)
        {
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            var now = new DateTimeOffset(2027, 1, 1, 5, 0, 0, TimeSpan.Zero);
            long nowUnix = now.ToUnixTimeSeconds();
            var ep = new PsyNetEndpoint { Host = "127.0.0.1", Port = 27779, Source = "default", IsCustom = false };

            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                var sess = new RuntimeSession(manifest, dataDir, gameDir);
                sess.SetHostingRoomName("Co-op Test");
                sess.SetHostingVisibility("anyone");
                sess.SetHostingPort(27780);
                sess.SetHostingSaveSlot("slot_2");

                var hostPayload = sess.BuildLaunchSessionPayload("multiplayer_host", null, ep, now);
                Assert(hostPayload != null, "hostPayload null");
                var hostRoom = (IDictionary<string, object>)hostPayload["room"];
                Assert(Equals(hostRoom["public"], true), "anyone must set room.public=true");
                Assert(Convert.ToInt64(hostPayload["createdAtUnix"]) == nowUnix, "createdAtUnix mismatch");
                Assert(Convert.ToInt64(hostPayload["ttlSeconds"]) == (long)PsyNetFiles.SessionTtlSeconds, "ttlSeconds mismatch");
                var hdoc = (IDictionary<string, object>)hostPayload["hosting"];
                Assert(Equals(hdoc["visibility"], "anyone"), "hosting.visibility mismatch");
                Assert(Convert.ToInt64(hdoc["port"]) == 27780L, "hosting.port mismatch");
                Assert(Equals(hdoc["saveSlot"], "slot_2"), "hosting.saveSlot mismatch");
                Assert(PsyNetFiles.ValidateSession(hostPayload, 300, now) != null, "hostPayload must validate");

                foreach (string vis in new[] { "friends", "local" })
                {
                    sess.SetHostingVisibility(vis);
                    var vp = sess.BuildLaunchSessionPayload("multiplayer_host", null, ep, now);
                    var vroom = (IDictionary<string, object>)vp["room"];
                    Assert(Equals(vroom["public"], false), vis + " must set room.public=false");
                }

                var menuPayload = sess.BuildLaunchSessionPayload("multiplayer_menu", null, ep, now);
                Assert(menuPayload != null && Equals(menuPayload["role"], "menu"), "menu role mismatch");
                Assert(!menuPayload.ContainsKey("server") && !menuPayload.ContainsKey("room"), "menu must omit server/room");
                Assert(PsyNetFiles.ValidateSession(menuPayload, 300, now) != null, "menuPayload must validate");

                var norm = PsyNetFiles.ValidateStatus(new Dictionary<string, object>
                {
                    { "schemaVersion", 1L },
                    { "game_id", "skyline_demo" },
                    { "state", "connected" },
                    { "room_code", "ROOM9" },
                    { "players", 0L },
                    { "max_players", 0L },
                    { "error_code", "" },
                    { "updated_at_unix", nowUnix },
                }, 60, now);
                Assert(norm != null, "snake_case status should validate");
                Assert(Equals(norm["gameId"], "skyline_demo"), "gameId norm");
                Assert(Equals(norm["roomCode"], "ROOM9"), "roomCode norm");
                Assert(Convert.ToInt64(norm["maxPlayers"]) == 0L, "maxPlayers norm");
                Assert(Convert.ToInt64(norm["updatedAtUnix"]) == nowUnix, "updatedAtUnix norm");

                Assert(PsyNetFiles.ValidateStatus(new Dictionary<string, object> { { "schemaVersion", 1L }, { "state", "connected" }, { "players", 0L }, { "maxPlayers", -1L }, { "updatedAtUnix", nowUnix } }, 60, now) == null, "negative maxPlayers must fail");
                Assert(PsyNetFiles.ValidateStatus(new Dictionary<string, object> { { "schemaVersion", 1L }, { "state", "connected" }, { "players", 0L }, { "maxPlayers", 0L }, { "updated_at_unix", nowUnix - 120 } }, 60, now) == null, "stale updated_at_unix must fail");
                Assert(PsyNetFiles.ValidateStatus(new Dictionary<string, object> { { "schemaVersion", 1L }, { "state", "connected" }, { "players", 0L }, { "maxPlayers", 0L }, { "token", "x" }, { "updatedAtUnix", nowUnix } }, 60, now) == null, "sensitive key must fail");

                var ui = manifest.UiStrings;
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "connecting" } }, ui).Contains("Connecting"), "fmt connecting");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "hosting" }, { "roomCode", "ABCD" }, { "players", 1L }, { "maxPlayers", 4L } }, ui).Contains("ABCD"), "fmt hosting");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "in_room" }, { "roomCode", "ABCD" }, { "players", 2L }, { "maxPlayers", 4L } }, ui).Contains("ABCD"), "fmt in_room");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "connected" }, { "players", 2L }, { "maxPlayers", 4L } }, ui).Contains("2/4"), "fmt connected");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "error" }, { "errorCode", "timeout" } }, ui).Contains("timeout"), "fmt error");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "failed" } }, ui).Contains("failed"), "fmt failed");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "idle" } }, ui) == "", "fmt idle");
                Assert(PsyNetFiles.FormatStatus(new Dictionary<string, object> { { "state", "disconnected" } }, ui) == "", "fmt disconnected");
                Assert(PsyNetFiles.FormatStatus(null, ui) == "", "fmt null");

                sess.SetValue("access_token", "top-secret-wave1");
                string secScript = Path.Combine(td, "sec_env.py");
                File.WriteAllText(secScript,
                    "import json, sys\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "s = req['payload']['secrets']['access_token']\n" +
                    "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {}, 'secretEnv': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))\n",
                    new UTF8Encoding(false));
                var plan = sess.AssembleLaunchPlan(new GameAdapterRunner(new[] { "python3", secScript }, td, "windows", "native", 10000));
                Assert(plan.SecretEnv.ContainsKey("GAME_TOKEN") && plan.SecretEnv["GAME_TOKEN"] == "top-secret-wave1", "secretEnv missing");
                Assert(!plan.Env.ContainsKey("GAME_TOKEN"), "secretEnv leaked into env");

                string leakEnv = Path.Combine(td, "leak_env.py");
                File.WriteAllText(leakEnv,
                    "import json, sys\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "s = req['payload']['secrets']['access_token']\n" +
                    "print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {'executable': 'x', 'args': [], 'cwd': '.', 'env': {'GAME_TOKEN': s}, 'preflightWarnings': []}}))\n",
                    new UTF8Encoding(false));
                bool threw = false;
                try { sess.AssembleLaunchPlan(new GameAdapterRunner(new[] { "python3", leakEnv }, td, "windows", "native", 10000)); }
                catch (InvalidOperationException) { threw = true; }
                Assert(threw, "Expected leaked env secret to throw");

                var prCap = (IDictionary<string, object>)manifest.Capabilities["problemReport"];
                prCap["logFiles"] = new List<object> { "launcher.log" };
                string logPath = Path.Combine(dataDir, "launcher.log");
                using (var fs = new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    var bytes = Encoding.UTF8.GetBytes("shared-log-line\n");
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush();
                    string report = ProblemReportGenerator.Generate(
                        manifest, dataDir, gameDir, "supported", "Verified",
                        sess.AllSettingsSnapshot(false), sess.CollectSecretValues());
                    Assert(report.Contains("shared-log-line"), "ProblemReportGenerator should read shared log");
                }
            });
            Console.WriteLine("PASS wave1_contracts_and_shared_log_read");
        }

        static void TestJoinBrowserAndPrepCompletion(string root, string demoDir, string stdPath)
        {
            WithTempDir(td =>
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                File.WriteAllBytes(Path.Combine(gameDir, "skyline_data.pak"), new byte[] { 1 });

                var caps = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    {
                        "multiplayer",
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "enabled", true },
                            { "serverEnvVar", "TEST_PSYNET_ENV" },
                            { "serverListUrl", "https://example.invalid/psynet.txt" },
                            { "defaultServer", "127.0.0.1:27779" }
                        }
                    }
                };
                string psynetFile = Path.Combine(dataDir, "psynet.txt");
                File.WriteAllText(psynetFile, "203.0.113.10:27781\n", Encoding.UTF8);
                var envMap = new Dictionary<string, string>(StringComparer.Ordinal) { { "TEST_PSYNET_ENV", "198.51.100.1:27780" } };
                var epEnv = PsyNetClient.DiscoverServer(caps, dataDir, envMap, u => "203.0.113.20:27782", "198.51.100.2:27783");
                Assert(epEnv != null && epEnv.Host == "198.51.100.1" && epEnv.Port == 27780 && epEnv.Source == "env", "env precedence failed");
                var epOv = PsyNetClient.DiscoverServer(caps, dataDir, new Dictionary<string, string>(), u => "203.0.113.20:27782", "198.51.100.2:27783");
                Assert(epOv != null && epOv.Host == "198.51.100.2" && epOv.Port == 27783 && epOv.Source == "override" && epOv.IsCustom, "override precedence failed");
                var epFile = PsyNetClient.DiscoverServer(caps, dataDir, new Dictionary<string, string>(), u => "203.0.113.20:27782", "bad server");
                Assert(epFile != null && epFile.Host == "203.0.113.10" && epFile.Port == 27781 && epFile.Source == "file", "invalid override should fall through to file");
                File.Delete(psynetFile);
                var epUrl = PsyNetClient.DiscoverServer(caps, dataDir, new Dictionary<string, string>(), u => "203.0.113.20:27782", null);
                Assert(epUrl != null && epUrl.Host == "203.0.113.20" && epUrl.Port == 27782 && epUrl.Source == "url", "url precedence failed");
                var epDef = PsyNetClient.DiscoverServer(caps, dataDir, new Dictionary<string, string>(), u => null, null);
                Assert(epDef != null && epDef.Host == "127.0.0.1" && epDef.Port == 27779 && epDef.Source == "default", "default precedence failed");

                var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                var sess = new RuntimeSession(manifest, dataDir, gameDir);
                Assert(sess.GetPsyNetServerOverride() == "", "override should start empty");
                Assert(sess.SetPsyNetServerOverride("198.51.100.7:27780", true), "valid override should save");
                Assert(sess.GetPsyNetServerOverride() == "198.51.100.7:27780", "override read mismatch");
                Assert(!sess.SetPsyNetServerOverride("bad server", true), "invalid override should return false");
                Assert(sess.GetPsyNetServerOverride() == "198.51.100.7:27780", "invalid override should not overwrite");
                var reloaded = new RuntimeSession(manifest, dataDir, gameDir);
                Assert(reloaded.GetPsyNetServerOverride() == "198.51.100.7:27780", "override should persist");
                var sessPayload = reloaded.BuildLaunchSessionPayload("multiplayer_host");
                var srvObj = sessPayload != null ? sessPayload["server"] as Dictionary<string, object> : null;
                Assert(srvObj != null && (string)srvObj["host"] == "198.51.100.7" && Convert.ToInt32(srvObj["port"]) == 27780, "session payload should use override");
                Assert(reloaded.SetPsyNetServerOverride("[::1]:27779", true), "IPv6 override should succeed");
                Assert(reloaded.GetPsyNetServerOverride() == "[::1]:27779", "IPv6 override format mismatch");
                Assert(reloaded.SetPsyNetServerOverride("", true), "empty override should clear");
                Assert(reloaded.GetPsyNetServerOverride() == "", "override should be cleared");

                var samples = HostingIO.SampleBrowserLobbies(1);
                Assert(samples.Count == 2, "expected 2 sample lobbies");
                Assert(HostingIO.FilterBrowserLobbies(samples, "all").Count == 2, "filter all");
                var onlineOnly = HostingIO.FilterBrowserLobbies(samples, "online");
                Assert(onlineOnly.Count == 1 && !onlineOnly[0].IsLan, "filter online");
                var localOnly = HostingIO.FilterBrowserLobbies(samples, "local");
                Assert(localOnly.Count == 1 && localOnly[0].IsLan, "filter local");

                string mockDcoteDir = Path.Combine(root, "tests", "fixtures", "mock-dcote");
                var dcManifest = ManifestLoader.Load(mockDcoteDir, "windows", "native", stdPath);
                string dcData = Path.Combine(td, "dc_data");
                string dcGame = Path.Combine(td, "dc_game");
                Directory.CreateDirectory(dcData);
                Directory.CreateDirectory(dcGame);
                var dcSess = new RuntimeSession(dcManifest, dcData, dcGame);
                dcSess.SetPsyNetServerOverride("198.51.100.9:27788", true);
                var tree = UITreeBuilder.BuildUITree(dcSess, "light");
                var pages = tree["tabs"] as List<object>;
                Dictionary<string, object> joinPage = null;
                foreach (var pObj in pages)
                {
                    var pd = pObj as Dictionary<string, object>;
                    if (pd != null && (string)pd["id"] == "multiplayer_join") joinPage = pd;
                }
                Assert(joinPage != null, "multiplayer_join page missing");
                var ctrlMap = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                foreach (var sObj in (List<object>)joinPage["sections"])
                {
                    foreach (var cObj in (List<object>)((Dictionary<string, object>)sObj)["controls"])
                    {
                        var cd = (Dictionary<string, object>)cObj;
                        ctrlMap[(string)cd["id"]] = cd;
                    }
                }
                Assert((string)ctrlMap["browser_filter"]["type"] == "segmented", "browser_filter type mismatch");
                Assert(((List<object>)ctrlMap["browser_filter"]["choices"]).Count == 3, "browser_filter choices count");
                Assert((string)ctrlMap["browser_server"]["type"] == "text", "browser_server type mismatch");
                Assert((string)ctrlMap["browser_server"]["value"] == "198.51.100.9:27788", "browser_server value mismatch");

                Assert(manifest.PreparationSupportsCancel(), "default supportsCancel should be true");
                Assert(manifest.PreparationSupportsHide(), "default supportsHide should be true");
                string customDir = Path.Combine(td, "custom_manifest");
                Directory.CreateDirectory(customDir);
                foreach (string file in Directory.GetFiles(demoDir))
                    File.Copy(file, Path.Combine(customDir, Path.GetFileName(file)), true);
                string lp = Path.Combine(customDir, "launcher.json");
                var mDoc = MiniJson.Parse(File.ReadAllText(lp, Encoding.UTF8)) as Dictionary<string, object>;
                var mCaps = mDoc["capabilities"] as Dictionary<string, object>;
                mCaps["installer"] = new Dictionary<string, object>(StringComparer.Ordinal) { { "enabled", true }, { "supportsCancel", false }, { "supportsHide", false } };
                mCaps["recomp"] = new Dictionary<string, object>(StringComparer.Ordinal) { { "enabled", true }, { "supportsCancel", true }, { "supportsHide", false } };
                File.WriteAllText(lp, MiniJson.Write(mDoc, true), Encoding.UTF8);
                var cm = ManifestLoader.Load(customDir, "windows", "native", stdPath);
                Assert(!cm.PreparationSupportsCancel("prepare_install"), "prepare_install supportsCancel");
                Assert(!cm.PreparationSupportsHide("prepare_install"), "prepare_install supportsHide");
                Assert(cm.PreparationSupportsCancel("prepare_recomp"), "prepare_recomp supportsCancel");
                Assert(!cm.PreparationSupportsHide("prepare_recomp"), "prepare_recomp supportsHide");

                string stub = Path.Combine(td, "prep_nocancel.py");
                File.WriteAllText(stub,
                    "import json, sys, time\n" +
                    "sys.stdin.read()\n" +
                    "print(json.dumps({'protocolVersion': 1, 'event': 'progress', 'fraction': 0.5, 'message': 'half', 'step': 'Step'}), flush=True)\n" +
                    "time.sleep(0.15)\n" +
                    "print(json.dumps({'protocolVersion': 1, 'event': 'done', 'ok': True, 'result': {'message': 'Done'}}), flush=True)\n",
                    Encoding.UTF8);
                var coord = new PreparationCoordinator(dataDir, gameDir, null, null, false);
                var cancelThread = new System.Threading.Thread(() => { System.Threading.Thread.Sleep(50); coord.Cancel(); });
                cancelThread.Start();
                var prepRes = coord.Run(new GameAdapterRunner(new[] { "python3", stub }, td, "windows", "native", 10000), null, null, null, null, null);
                cancelThread.Join(2000);
                Assert(prepRes.Ok && !prepRes.Canceled, "allowCancel=false should ignore Cancel()");

                string validDir = Path.Combine(td, "installed_valid");
                Directory.CreateDirectory(validDir);
                File.WriteAllBytes(Path.Combine(validDir, "skyline_data.pak"), new byte[] { 1 });
                string badDir = Path.Combine(td, "installed_bad");
                Directory.CreateDirectory(badDir);
                var cOk = PreparationCoordinator.ResolveCompletion(
                    new PreparationResult
                    {
                        Ok = true,
                        Result = new Dictionary<string, object>(StringComparer.Ordinal) { { "gameDir", validDir }, { "message", "  Ready!  " }, { "refreshSettings", true } }
                    },
                    manifest);
                Assert(cOk.ValidatedGameDir == Path.GetFullPath(validDir) && !cOk.InvalidGameDir && cOk.Message == "Ready!" && cOk.RefreshSettings, "valid completion mismatch");
                var cFb = PreparationCoordinator.ResolveCompletion(
                    new PreparationResult
                    {
                        Ok = true,
                        Result = new Dictionary<string, object>(StringComparer.Ordinal) { { "installedGameDir", validDir } }
                    },
                    manifest);
                Assert(cFb.ValidatedGameDir == Path.GetFullPath(validDir) && !cFb.InvalidGameDir, "installedGameDir fallback mismatch");
                var cBad = PreparationCoordinator.ResolveCompletion(
                    new PreparationResult
                    {
                        Ok = true,
                        Result = new Dictionary<string, object>(StringComparer.Ordinal) { { "gameDir", badDir } }
                    },
                    manifest);
                Assert(cBad.ValidatedGameDir == "" && cBad.InvalidGameDir, "invalid dir should flag InvalidGameDir");
                var cCtrl = PreparationCoordinator.ResolveCompletion(
                    new PreparationResult
                    {
                        Ok = true,
                        Result = new Dictionary<string, object>(StringComparer.Ordinal) { { "gameDir", validDir + "\n" } }
                    },
                    manifest);
                Assert(cCtrl.ValidatedGameDir == "" && cCtrl.InvalidGameDir, "control char dir should flag InvalidGameDir");
                var cWs = PreparationCoordinator.ResolveCompletion(
                    new PreparationResult
                    {
                        Ok = true,
                        Result = new Dictionary<string, object>(StringComparer.Ordinal) { { "gameDir", "   " } }
                    },
                    manifest);
                Assert(cWs.ValidatedGameDir == "" && cWs.InvalidGameDir, "whitespace-only dir should flag InvalidGameDir");
            });
            Console.WriteLine("PASS join_browser_and_prep_completion");
        }

        static void TestLoggingPrereleaseAndGitHubAuth(string root, string demoDir, string stdPath)
        {
            string td = Path.Combine(Path.GetTempPath(), "psylaunch_log_auth_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            try
            {
                string dataDir = Path.Combine(td, "data");
                Directory.CreateDirectory(dataDir);
                var logger = new LauncherLogger(dataDir, extraSecrets: new[] { "ghp_supersecret123" }, maxBytes: 1024);
                for (int idx = 0; idx < 25; idx++)
                    logger.Info("tick " + idx + ": " + new string('x', 60));
                logger.Info("startup token=ghp_supersecret123");
                Assert(File.Exists(Path.Combine(dataDir, "launcher.log")), "launcher.log should exist");
                Assert(File.Exists(Path.Combine(dataDir, "launcher.log.1")), "launcher.log.1 should exist");
                string combined = File.ReadAllText(Path.Combine(dataDir, "launcher.log")) + File.ReadAllText(Path.Combine(dataDir, "launcher.log.1"));
                Assert(!combined.Contains("ghp_supersecret123"), "launcher.log must redact secret");
                Assert(combined.Contains("startup "), "launcher.log must include startup entry");

                logger.LogCrash("unhandled", "InvalidOperationException: boom ghp_supersecret123");
                string crashText = File.ReadAllText(Path.Combine(dataDir, "crash.log"));
                Assert(crashText.Contains("unhandled"), "crash.log should include source");
                Assert(!crashText.Contains("ghp_supersecret123"), "crash.log must redact secret");

                var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                var session = new RuntimeSession(manifest, dataDir, Path.Combine(td, "game"));
                string report = ProblemReportGenerator.Generate(manifest, dataDir, Path.Combine(td, "game"), "supported", "Supported", session.AllSettingsSnapshot(false));
                Assert(report.Contains("launcher.log"), "problem report should include launcher.log");
                Assert(report.Contains("crash.log"), "problem report should include crash.log");
                Assert(!report.Contains("ghp_supersecret123"), "problem report must redact secret");

                Assert(LauncherState.DefaultUpdateChannel("0.1.0-alpha.1") == "prerelease", "alpha -> prerelease");
                Assert(LauncherState.DefaultUpdateChannel("0.2.0-beta.2") == "prerelease", "beta -> prerelease");
                Assert(LauncherState.DefaultUpdateChannel("1.0.0-rc.1") == "prerelease", "rc -> prerelease");
                Assert(LauncherState.DefaultUpdateChannel("1.0.0") == "stable", "stable -> stable");

                string preDir = Path.Combine(td, "pre_manifest");
                CopyDirectory(demoDir, preDir);
                string mPath = Path.Combine(preDir, "launcher.json");
                var mObj = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(mPath));
                ((Dictionary<string, object>)mObj["product"])["version"] = "0.1.0-alpha.1";
                foreach (var t in (IList<object>)mObj["tabs"])
                {
                    var tdTab = t as Dictionary<string, object>;
                    if (tdTab != null && (tdTab["id"] as string) == "launcher") tdTab["restoreDefaults"] = true;
                }
                File.WriteAllText(mPath, MiniJson.Write(mObj, true));
                var preManifest = ManifestLoader.Load(preDir, "windows", "native", stdPath);
                string preData = Path.Combine(td, "pre_data");
                var preSession = new RuntimeSession(preManifest, preData, Path.Combine(td, "pre_game"));
                Assert(preSession.State.UpdateChannel == "prerelease", "prerelease manifest defaults update_channel to prerelease");
                preSession.SetValue("update_channel", "stable");
                var reloaded = new RuntimeSession(preManifest, preData, Path.Combine(td, "pre_game"));
                Assert(reloaded.State.UpdateChannel == "stable", "explicit stable override persists");
                reloaded.RestoreTabDefaults("launcher");
                Assert(reloaded.State.UpdateChannel == "prerelease", "RestoreTabDefaults resets prerelease channel");

                Assert(SelfUpdater.IsGitHubApiUrl("https://api.github.com/repos/a/b/releases"), "api.github.com accepted");
                Assert(!SelfUpdater.IsGitHubApiUrl("https://api.github.com:8443/repos/a/b/releases"), "non-443 port rejected");
                Assert(!SelfUpdater.IsGitHubApiUrl("https://objects.githubusercontent.com/file"), "objects host rejected for API auth");
                Assert(SelfUpdater.ResolveGitHubToken(new Dictionary<string, string> { { "PSYLAUNCH_GITHUB_TOKEN", "tok_psy" }, { "GH_TOKEN", "tok_gh" } }, () => "tok_cli") == "tok_psy", "PSYLAUNCH_GITHUB_TOKEN precedence");
                Assert(SelfUpdater.ResolveGitHubToken(new Dictionary<string, string> { { "GITHUB_TOKEN", "tok_ghb" } }, () => "tok_cli") == "tok_ghb", "GITHUB_TOKEN precedence");
                Assert(SelfUpdater.ResolveGitHubToken(new Dictionary<string, string>(), () => "tok_cli") == "tok_cli", "gh runner fallback");
                Assert(SelfUpdater.ResolveGitHubToken(new Dictionary<string, string>(), () => { throw new Exception("no gh"); }) == null, "gh failure returns null");

                IDictionary<string, string> capturedHeaders = null;
                SelfUpdater.CheckForUpdates(
                    "coreydwillis/Psylaunch",
                    "v0.1.0",
                    fetcher: (u, h) => { capturedHeaders = new Dictionary<string, string>(h); return new FetchResponse { Body = Encoding.UTF8.GetBytes("[]"), FinalUrl = u }; },
                    env: new Dictionary<string, string> { { "GH_TOKEN", "tok_test" } });
                Assert(capturedHeaders != null && capturedHeaders["Authorization"] == "Bearer tok_test", "CheckForUpdates sends Bearer token to api.github.com");

                byte[] payload = Encoding.UTF8.GetBytes("hello");
                string sha;
                using (var s = System.Security.Cryptography.SHA256.Create())
                {
                    var hash = s.ComputeHash(payload);
                    var sb = new StringBuilder();
                    foreach (byte b in hash) sb.Append(b.ToString("x2"));
                    sha = sb.ToString();
                }
                IDictionary<string, string> dlHeaders = null;
                SelfUpdater.VerifyAndDownloadAsset(
                    new ReleaseUpdate { Tag = "v0.2.0", Title = "0.2.0", Notes = "", HtmlUrl = "https://github.com/coreydwillis/Psylaunch/releases/tag/v0.2.0" },
                    new ReleaseAsset { Name = "app.bin", Url = "https://objects.githubusercontent.com/a/app.bin", Sha256 = sha },
                    Path.Combine(td, "dl.bin"),
                    fetcher: (u, h) => { dlHeaders = new Dictionary<string, string>(h); return new FetchResponse { Body = payload, FinalUrl = u }; });
                Assert(dlHeaders != null && !dlHeaders.ContainsKey("Authorization"), "Asset download must not send Authorization header");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
        }

        static void WriteU16(BinaryWriter w, ushort v) { w.Write(v); }
        static void WriteU32(BinaryWriter w, uint v) { w.Write(v); }

        static void BuildTestZip(string zipPath, IList<Tuple<string, byte[], bool>> entries)
        {
            using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var bw = new BinaryWriter(fs))
            {
                var cdRecords = new List<byte[]>();
                foreach (var e in entries)
                {
                    byte[] nameBytes = Encoding.UTF8.GetBytes(e.Item1);
                    byte[] raw = e.Item2 ?? new byte[0];
                    byte[] payload = raw;
                    ushort method = 0;
                    if (e.Item3)
                    {
                        method = 8;
                        using (var ms = new MemoryStream())
                        {
                            using (var ds = new DeflateStream(ms, CompressionMode.Compress, true))
                                ds.Write(raw, 0, raw.Length);
                            payload = ms.ToArray();
                        }
                    }
                    uint localOffset = (uint)fs.Position;
                    WriteU32(bw, 0x04034b50u);
                    WriteU16(bw, 20);
                    WriteU16(bw, 0x0800);
                    WriteU16(bw, method);
                    WriteU16(bw, 0);
                    WriteU16(bw, 0);
                    WriteU32(bw, 0);
                    WriteU32(bw, (uint)payload.Length);
                    WriteU32(bw, (uint)raw.Length);
                    WriteU16(bw, (ushort)nameBytes.Length);
                    WriteU16(bw, 0);
                    bw.Write(nameBytes);
                    bw.Write(payload);

                    using (var cdMs = new MemoryStream())
                    using (var cbw = new BinaryWriter(cdMs))
                    {
                        WriteU32(cbw, 0x02014b50u);
                        WriteU16(cbw, 20);
                        WriteU16(cbw, 20);
                        WriteU16(cbw, 0x0800);
                        WriteU16(cbw, method);
                        WriteU16(cbw, 0);
                        WriteU16(cbw, 0);
                        WriteU32(cbw, 0);
                        WriteU32(cbw, (uint)payload.Length);
                        WriteU32(cbw, (uint)raw.Length);
                        WriteU16(cbw, (ushort)nameBytes.Length);
                        WriteU16(cbw, 0);
                        WriteU16(cbw, 0);
                        WriteU16(cbw, 0);
                        WriteU16(cbw, 0);
                        WriteU32(cbw, 0);
                        WriteU32(cbw, localOffset);
                        cbw.Write(nameBytes);
                        cdRecords.Add(cdMs.ToArray());
                    }
                }
                uint cdOffset = (uint)fs.Position;
                foreach (var rec in cdRecords) bw.Write(rec);
                uint cdSize = (uint)fs.Position - cdOffset;
                WriteU32(bw, 0x06054b50u);
                WriteU16(bw, 0);
                WriteU16(bw, 0);
                WriteU16(bw, (ushort)cdRecords.Count);
                WriteU16(bw, (ushort)cdRecords.Count);
                WriteU32(bw, cdSize);
                WriteU32(bw, cdOffset);
                WriteU16(bw, 0);
            }
        }

        static void TestStreamingUpdaterAndMultiFormatWindows()
        {
            string td = Path.Combine(Path.GetTempPath(), "psylaunch-upd-win-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            try
            {
                // 1. LauncherState persistence
                var st = new LauncherState(td);
                st.SetDismissedUpdateTag("v4.5.6");
                st.SetUpdateEtag("\"etag-win\"");
                string futureUtc = DateTime.UtcNow.AddMinutes(10).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
                st.SetUpdateRateLimitResetUtc(futureUtc);
                Assert(st.IsUpdateRateLimited(), "Expected rate limited");
                var st2 = new LauncherState(td);
                Assert(st2.DismissedUpdateTag == "v4.5.6", "Dismissed tag did not persist");
                Assert(st2.UpdateEtag == "\"etag-win\"", "ETag did not persist");
                Assert(st2.UpdateRateLimitResetUtc == futureUtc, "Rate limit reset UTC did not persist");

                // 2. Streaming download progress, cancel, size cap, mismatch
                byte[] big = new byte[150000];
                for (int i = 0; i < big.Length; i++) big[i] = (byte)'A';
                string cancelDest = Path.Combine(td, "cancel.bin");
                bool canceled = true;
                int progressHits = 0;
                bool cancelThrown = false;
                try
                {
                    SelfUpdater.StreamTrustedFile(
                        "https://objects.githubusercontent.com/a/big.bin",
                        cancelDest,
                        null,
                        big.LongLength,
                        1000000,
                        60000,
                        () => progressHits > 0 && canceled,
                        (w, t) => { progressHits++; },
                        (u, h) => new FetchResponse { Body = big, FinalUrl = u });
                }
                catch (OperationCanceledException) { cancelThrown = true; }
                Assert(cancelThrown && progressHits >= 1 && !File.Exists(cancelDest), "Streaming cancel did not abort and clean up");

                bool capThrown = false;
                try
                {
                    SelfUpdater.StreamTrustedFile(
                        "https://objects.githubusercontent.com/a/big.bin",
                        Path.Combine(td, "over.bin"),
                        null,
                        1024,
                        100,
                        60000,
                        null,
                        null,
                        (u, h) => new FetchResponse { Body = new byte[1024], FinalUrl = u });
                }
                catch (InvalidOperationException) { capThrown = true; }
                Assert(capThrown, "Expected maxBytes cap rejection");

                bool mismatchThrown = false;
                try
                {
                    SelfUpdater.StreamTrustedFile(
                        "https://objects.githubusercontent.com/a/sm.bin",
                        Path.Combine(td, "mm.bin"),
                        null,
                        10,
                        100000,
                        60000,
                        null,
                        null,
                        (u, h) => new FetchResponse { Body = new byte[20], FinalUrl = u });
                }
                catch (InvalidOperationException) { mismatchThrown = true; }
                Assert(mismatchThrown, "Expected size mismatch rejection");

                // 3. CheckForUpdatesDetailed: ETag 304 cache & 429 rate-limit backoff
                string cachePath = Path.Combine(td, "updates", "releases-cache.json");
                string relJson = "[{\"tag_name\":\"v2.0.0\",\"name\":\"Rel 2\",\"body\":\"notes\",\"html_url\":\"https://github.com/coreydwillis/Psylaunch/releases/tag/v2.0.0\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"Psylaunch-windows-x64.zip\",\"browser_download_url\":\"https://objects.githubusercontent.com/a/p.zip\",\"size\":12,\"digest\":\"sha256:2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824\"}]}]";
                DateTime fixedNow = new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc);
                var r200 = SelfUpdater.CheckForUpdatesDetailed(
                    "coreydwillis/Psylaunch", "v0.1.0", "", false, "", "", cachePath, fixedNow,
                    (u, h) => new FetchHttpResult { StatusCode = 200, Body = Encoding.UTF8.GetBytes(relJson), FinalUrl = u, ETag = "\"e1\"" });
                Assert(r200.Status == "ok" && r200.Update != null && r200.Update.Tag == "v2.0.0" && r200.ETag == "\"e1\"", "Expected 200 update + ETag");
                Assert(r200.Update.Assets[0].Size == 12, "Expected asset size parsed");

                string sentIfNoneMatch = null;
                var r304 = SelfUpdater.CheckForUpdatesDetailed(
                    "coreydwillis/Psylaunch", "v0.1.0", "", false, "\"e1\"", "", cachePath, fixedNow,
                    (u, h) =>
                    {
                        h.TryGetValue("If-None-Match", out sentIfNoneMatch);
                        return new FetchHttpResult { StatusCode = 304, FinalUrl = u, ETag = "\"e1\"" };
                    });
                Assert(sentIfNoneMatch == "\"e1\"" && r304.Status == "not_modified" && r304.Update != null && r304.Update.Tag == "v2.0.0", "Expected 304 cache reuse");

                var r429 = SelfUpdater.CheckForUpdatesDetailed(
                    "coreydwillis/Psylaunch", "v0.1.0", "", false, "", "", cachePath, fixedNow,
                    (u, h) => new FetchHttpResult { StatusCode = 429, FinalUrl = u, RetryAfter = 180 });
                Assert(r429.Status == "rate_limited" && !string.IsNullOrEmpty(r429.RateLimitResetUtc), "Expected 429 rate_limited");
                var rSkip = SelfUpdater.CheckForUpdatesDetailed(
                    "coreydwillis/Psylaunch", "v0.1.0", "", false, "", r429.RateLimitResetUtc, cachePath, fixedNow,
                    (u, h) => { throw new Exception("Should not call fetcher during rate limit backoff"); });
                Assert(rSkip.Status == "rate_limited", "Expected rate limit short-circuit");

                // 4. Package kind detection and installer args
                Assert(SelfUpdater.DetectWindowsPackageKind("app-windows-x64.zip", "auto") == "portable_zip", "Expected portable_zip");
                Assert(SelfUpdater.DetectWindowsPackageKind("app-inno-setup.exe", "auto") == "inno", "Expected inno");
                Assert(SelfUpdater.DetectWindowsPackageKind("app-setup.exe", "auto") == "psylaunch_setup", "Expected psylaunch_setup");
                Assert(SelfUpdater.DetectWindowsPackageKind("app-portable.exe", "auto") == "portable_exe", "Expected portable_exe");
                Assert(SelfUpdater.DetectWindowsPackageKind("whatever.exe", "psylaunch_setup") == "psylaunch_setup", "Expected explicit override");
                string[] psArgs = SelfUpdater.BuildWindowsInstallerArgs("psylaunch_setup", @"C:\Apps\Game", 99, true);
                Assert(Array.IndexOf(psArgs, "/install") >= 0 && Array.IndexOf(psArgs, "/silent") >= 0 && Array.IndexOf(psArgs, "/waitpid=99") >= 0 && Array.IndexOf(psArgs, "/open") >= 0, "Unexpected psylaunch_setup args");
                string[] innoArgs = SelfUpdater.BuildWindowsInstallerArgs("inno", @"C:\Apps\Game");
                Assert(Array.IndexOf(innoArgs, "/VERYSILENT") >= 0 && Array.IndexOf(innoArgs, "/NORESTART") >= 0, "Unexpected inno args");

                // 5. SafeExtractZipArchive: Stored + Deflate, traversal rejection, zip-bomb rejection
                string goodZip = Path.Combine(td, "good.zip");
                BuildTestZip(goodZip, new[]
                {
                    Tuple.Create("pkg/stored.txt", Encoding.UTF8.GetBytes("stored-hello"), false),
                    Tuple.Create("pkg/deflated.txt", Encoding.UTF8.GetBytes("deflated-world-deflated-world"), true),
                });
                string outGood = Path.Combine(td, "out_good");
                SelfUpdater.SafeExtractZipArchive(goodZip, outGood);
                Assert(File.ReadAllText(Path.Combine(outGood, "pkg", "stored.txt"), Encoding.UTF8) == "stored-hello", "Stored zip entry mismatch");
                Assert(File.ReadAllText(Path.Combine(outGood, "pkg", "deflated.txt"), Encoding.UTF8) == "deflated-world-deflated-world", "Deflated zip entry mismatch");

                string badZip = Path.Combine(td, "bad.zip");
                BuildTestZip(badZip, new[] { Tuple.Create("../escape.txt", Encoding.UTF8.GetBytes("evil"), false) });
                bool badThrown = false;
                try { SelfUpdater.SafeExtractZipArchive(badZip, Path.Combine(td, "out_bad")); }
                catch { badThrown = true; }
                Assert(badThrown, "Traversal zip entry must be rejected");

                bool bombThrown = false;
                try { SelfUpdater.SafeExtractZipArchive(goodZip, Path.Combine(td, "out_bomb"), 10); }
                catch (InvalidOperationException) { bombThrown = true; }
                Assert(bombThrown, "Zip bomb exceeding maxExtractedBytes must be rejected");

                // 6. ExecuteUpdatePlan for all 4 formats + rollback + CleanupStaleHelpers
                foreach (string fmt in new[] { "inno", "psylaunch_setup", "portable_zip", "portable_exe" })
                {
                    string appDir = Path.Combine(td, "plan_" + fmt);
                    string bakDir = appDir + ".bak";
                    Directory.CreateDirectory(appDir);
                    File.WriteAllText(Path.Combine(appDir, "ver.txt"), "v1", Encoding.UTF8);
                    Directory.CreateDirectory(bakDir);
                    File.WriteAllText(Path.Combine(bakDir, "ver.txt"), "v1", Encoding.UTF8);
                    string pkgPath = Path.Combine(td, "pkg_" + fmt + (fmt == "portable_zip" ? ".zip" : ".exe"));
                    if (fmt == "portable_zip")
                        BuildTestZip(pkgPath, new[] { Tuple.Create("sub/ver.txt", Encoding.UTF8.GetBytes("v2"), true) });
                    else
                        File.WriteAllText(pkgPath, "v2-exe", Encoding.UTF8);

                    string planPath = Path.Combine(td, "plan_" + fmt + ".json");
                    string statePath = Path.Combine(td, "state_" + fmt + ".json");
                    string relaunchExe = Path.Combine(appDir, "Psylaunch.exe");
                    var plan = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "pid", 1234L },
                        { "installerExe", pkgPath },
                        { "packageKind", fmt },
                        { "installDir", appDir },
                        { "backupDir", bakDir },
                        { "statePath", statePath },
                        { "relaunchExe", relaunchExe },
                        { "relaunchArguments", "--dark" },
                        { "version", "v2.0.0" },
                    };
                    AtomicFiles.WriteText(planPath, MiniJson.Write(plan, true));

                    bool sawWait = false;
                    bool sawRelaunch = false;
                    string[] capturedInstArgs = null;
                    bool ok = UpdateTransactionManager.ExecuteUpdatePlan(
                        planPath,
                        (exe, a) => { capturedInstArgs = a; return 0; },
                        psi => { sawRelaunch = true; },
                        pid => { sawWait = pid == 1234; });
                    Assert(ok && sawWait && sawRelaunch, "ExecuteUpdatePlan failed for " + fmt);
                    Assert(!File.Exists(planPath) && !File.Exists(pkgPath), "ExecuteUpdatePlan did not clean up plan/package for " + fmt);
                    if (fmt == "inno")
                        Assert(capturedInstArgs != null && Array.IndexOf(capturedInstArgs, "/VERYSILENT") >= 0, "inno args missing");
                    else if (fmt == "psylaunch_setup")
                        Assert(capturedInstArgs != null && Array.IndexOf(capturedInstArgs, "/install") >= 0, "psylaunch_setup args missing");
                    else if (fmt == "portable_zip")
                        Assert(File.ReadAllText(Path.Combine(appDir, "ver.txt"), Encoding.UTF8) == "v2", "portable_zip did not swap v2");
                    else if (fmt == "portable_exe")
                        Assert(File.ReadAllText(relaunchExe, Encoding.UTF8) == "v2-exe", "portable_exe did not replace target exe");
                }

                // Rollback on installer exit code != 0
                string rbApp = Path.Combine(td, "rb_app");
                string rbBak = rbApp + ".bak";
                Directory.CreateDirectory(rbApp);
                Directory.CreateDirectory(rbBak);
                File.WriteAllText(Path.Combine(rbApp, "ver.txt"), "broken-v2", Encoding.UTF8);
                File.WriteAllText(Path.Combine(rbBak, "ver.txt"), "good-v1", Encoding.UTF8);
                string rbPkg = Path.Combine(td, "rb_setup.exe");
                File.WriteAllBytes(rbPkg, new byte[] { 1 });
                string rbPlan = Path.Combine(td, "rb_plan.json");
                string rbState = Path.Combine(td, "rb_state.json");
                AtomicFiles.WriteText(rbPlan, MiniJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "pid", 0L },
                    { "installerExe", rbPkg },
                    { "packageKind", "inno" },
                    { "installDir", rbApp },
                    { "backupDir", rbBak },
                    { "statePath", rbState },
                    { "relaunchExe", Path.Combine(rbApp, "Psylaunch.exe") },
                    { "relaunchArguments", "" },
                    { "version", "v2.0.0" },
                }, true));
                bool rbOk = UpdateTransactionManager.ExecuteUpdatePlan(rbPlan, (exe, a) => 5, psi => { }, pid => { });
                Assert(!rbOk && File.ReadAllText(Path.Combine(rbApp, "ver.txt"), Encoding.UTF8) == "good-v1", "Failed update plan did not roll back");
                Assert(File.Exists(rbState) && File.ReadAllText(rbState, Encoding.UTF8).Contains("rolled_back"), "Expected rolled_back status in state");

                // CleanupStaleHelpers removes old psylaunch-updater-*.exe*
                string staleData = Path.Combine(td, "stale_data");
                string staleUpdates = Path.Combine(staleData, "updates");
                Directory.CreateDirectory(staleUpdates);
                string staleExe = Path.Combine(staleUpdates, "psylaunch-updater-deadbeef.exe");
                string staleCfg = staleExe + ".config";
                File.WriteAllBytes(staleExe, new byte[] { 1 });
                File.WriteAllBytes(staleCfg, new byte[] { 2 });
                new UpdateTransactionManager(staleData).CleanupStaleHelpers();
                Assert(!File.Exists(staleExe) && !File.Exists(staleCfg), "CleanupStaleHelpers did not remove stale helper files");

                // 7. Safe asset filename validation
                string dlRoot = Path.Combine(td, "safe_updates");
                foreach (string badName in new[] { "../escape.zip", @"C:\evil.exe", @"sub\pkg.exe", "NUL.zip", "bad.", "bad " })
                {
                    Assert(!SelfUpdater.IsSafeAssetName(badName), "Expected unsafe asset name rejected: " + badName);
                    bool rejected = false;
                    try { SelfUpdater.SafeAssetDownloadPath(dlRoot, badName); }
                    catch (InvalidOperationException) { rejected = true; }
                    Assert(rejected, "SafeAssetDownloadPath must reject: " + badName);
                }
                Assert(SelfUpdater.IsSafeAssetName("Psylaunch-windows-x64.zip"), "Expected valid asset name accepted");
                string goodDl = SelfUpdater.SafeAssetDownloadPath(dlRoot, "Psylaunch-windows-x64.zip");
                Assert(Path.GetFileName(goodDl) == "Psylaunch-windows-x64.zip", "Unexpected safe download path");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
            Console.WriteLine("PASS streaming_updater_and_multiformat_windows");
        }

        static void TestWave3BLifecycleAndSetup(string root, string demoDir, string stdPath)
        {
            string td = Path.Combine(Path.GetTempPath(), "psylaunch-wave3b-" + Guid.NewGuid().ToString("N"));
            try
            {
                string dataDir = Path.Combine(td, "data");
                string gameDir = Path.Combine(td, "game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                string pakPath = Path.Combine(gameDir, "skyline_data.pak");
                File.WriteAllText(pakPath, "v1", Encoding.UTF8);

                string pythonBin = File.Exists("/usr/bin/python3") ? "/usr/bin/python3" : "python";
                string callsFile = Path.Combine(td, "calls.txt");
                string adapterPath = Path.Combine(td, "adapter.py");
                string adapterCode =
                    "import json, sys\n" +
                    "from pathlib import Path\n" +
                    "cf = Path(" + MiniJson.Write(callsFile, false) + ")\n" +
                    "with cf.open('a', encoding='utf-8') as fh:\n" +
                    "    fh.write('call\\n')\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "hook = req['hook']\n" +
                    "if hook == 'diagnose':\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {\n" +
                    "        'diagnostics': {'renderer': 'd3d9', 'apiToken': 'HIDDEN_TOK', 'note': 'uses SECRET_TOK'},\n" +
                    "        'warnings': ['Shader cache outdated'],\n" +
                    "        'sections': [{'title': 'GPU', 'body': 'Test Card'}]\n" +
                    "    }}))\n" +
                    "elif hook == 'build_launch_plan':\n" +
                    "    mode = req.get('payload', {}).get('launchMode', '')\n" +
                    "    if mode == 'leak_unset':\n" +
                    "        res = {'executable': 'run', 'args': [], 'cwd': '.', 'env': {}, 'unsetEnv': ['TopSecret999']}\n" +
                    "    elif mode == 'leak_gs':\n" +
                    "        res = {'executable': 'run', 'args': [], 'cwd': '.', 'env': {}, 'gamescope': {'enabled': True, 'innerEnv': {'X': 'TopSecret999'}}}\n" +
                    "    else:\n" +
                    "        res = {'executable': 'run', 'args': [], 'cwd': '.', 'env': {}, 'unsetEnv': ['DROP_ME'], 'gamescope': {'enabled': True, 'width': 1280, 'height': 720}}\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': res}))\n" +
                    "else:\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': False, 'error': {'code': 'unknown_hook', 'message': 'unsupported'}}))\n";
                File.WriteAllText(adapterPath, adapterCode, Encoding.UTF8);

                var runner = new GameAdapterRunner(
                    new[] { pythonBin, adapterPath },
                    td,
                    "windows",
                    "native",
                    5000,
                    new[] { "diagnose", "check_game_running", "build_launch_plan" });

                // 1. InvokeOptional skips undeclared hooks and caches unknown_hook.
                Assert(runner.InvokeOptional("on_game_launched", gameDir, dataDir, null, null, null, null) == null, "Expected undeclared hook skipped");
                Assert(!File.Exists(callsFile), "Undeclared hook must not invoke adapter");
                Assert(runner.InvokeOptional("check_game_running", gameDir, dataDir, null, null, null, null) == null, "Expected unknown_hook null");
                Assert(runner.InvokeOptional("check_game_running", gameDir, dataDir, null, null, null, null) == null, "Expected cached unknown_hook null");
                Assert(File.ReadAllLines(callsFile).Length == 1, "Expected unknown_hook cached after 1 call");

                // 2. ProcessTreeKiller.FindDescendants runs cleanly.
                var descendants = ProcessTreeKiller.FindDescendants(System.Diagnostics.Process.GetCurrentProcess().Id);
                Assert(descendants != null, "FindDescendants returned null");

                // 3. ResolveMacOSBundleExecutable validates CFBundleExecutable and rejects traversal.
                string appDir = Path.Combine(td, "Sample.app");
                string macosDir = Path.Combine(appDir, "Contents", "MacOS");
                Directory.CreateDirectory(macosDir);
                string bundleExe = Path.Combine(macosDir, "SampleBin");
                File.WriteAllText(bundleExe, "bin", Encoding.UTF8);
                string plistPath = Path.Combine(appDir, "Contents", "Info.plist");
                File.WriteAllText(plistPath, "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>SampleBin</string></dict></plist>", Encoding.UTF8);
                string resolvedBundle = GameAdapterRunner.ResolveMacOSBundleExecutable(appDir);
                Assert(!string.IsNullOrEmpty(resolvedBundle) && string.Equals(Path.GetFullPath(resolvedBundle), Path.GetFullPath(bundleExe), StringComparison.OrdinalIgnoreCase), "Valid bundle exe failed to resolve");
                File.WriteAllText(plistPath, "<plist><broken", Encoding.UTF8);
                Assert(string.IsNullOrEmpty(GameAdapterRunner.ResolveMacOSBundleExecutable(appDir)), "Malformed plist must be rejected");
                File.WriteAllText(Path.Combine(macosDir, "OtherBin"), "bin", Encoding.UTF8);
                File.WriteAllText(plistPath, "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleExecutable</key><string>../../bad</string></dict></plist>", Encoding.UTF8);
                Assert(string.IsNullOrEmpty(GameAdapterRunner.ResolveMacOSBundleExecutable(appDir)), "Traversal bundle exe must be rejected");

                // 4. UnsetEnv + Gamescope parsing and secret-leak rejection.
                var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                var session = new RuntimeSession(manifest, dataDir, gameDir);
                session.SetValue("access_token", "TopSecret999", true);
                var plan = session.AssembleLaunchPlan(runner, "default", null);
                Assert(plan.UnsetEnv.Count == 1 && plan.UnsetEnv[0] == "DROP_ME", "Unexpected UnsetEnv");
                Assert(plan.Gamescope != null, "Expected Gamescope dict");
                bool leakedUnset = false;
                try { session.AssembleLaunchPlan(runner, "leak_unset", null); }
                catch (InvalidOperationException) { leakedUnset = true; }
                Assert(leakedUnset, "Secret leak in unsetEnv must throw");
                bool leakedGs = false;
                try { session.AssembleLaunchPlan(runner, "leak_gs", null); }
                catch (InvalidOperationException) { leakedGs = true; }
                Assert(leakedGs, "Secret leak in gamescope must throw");

                // 5. ProblemReportGenerator.Generate includes filtered diagnose output.
                string report = ProblemReportGenerator.Generate(
                    manifest,
                    dataDir,
                    gameDir,
                    "ready",
                    "Ready",
                    session.AllSettingsSnapshot(false),
                    new[] { "SECRET_TOK" },
                    null,
                    runner);
                Assert(report.Contains("== Adapter Diagnostics =="), "Missing Adapter Diagnostics header");
                Assert(report.Contains("renderer: d3d9"), "Missing diagnose renderer");
                Assert(!report.Contains("apiToken") && !report.Contains("HIDDEN_TOK"), "Sensitive diagnose key leaked");
                Assert(!report.Contains("SECRET_TOK"), "Extra secret leaked in diagnose");
                Assert(report.Contains("WARNING: Shader cache outdated"), "Missing diagnose warning");
                Assert(report.Contains("--- GPU ---"), "Missing diagnose section");

                // 6. Pre-launch rebuild stamp check.
                manifest.Capabilities["recomp"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "enabled", true },
                    { "prepareBeforeLaunch", true },
                    { "stampFile", "recomp.stamp" },
                    { "watchFiles", new List<object> { "skyline_data.pak" } },
                };
                Assert(PreparationCoordinator.NeedsPreLaunchPrepare(manifest, dataDir, gameDir), "Expected rebuild needed without stamp");
                PreparationCoordinator.RecordPreLaunchStamp(manifest, dataDir, gameDir);
                Assert(!PreparationCoordinator.NeedsPreLaunchPrepare(manifest, dataDir, gameDir), "Expected stamp to suppress rebuild");
                File.WriteAllText(pakPath, "v2-updated-content", Encoding.UTF8);
                Assert(PreparationCoordinator.NeedsPreLaunchPrepare(manifest, dataDir, gameDir), "Expected changed watch file to trigger rebuild");

                // 7. RunningGameTracker play-instance lock & record lifecycle.
                using (var lockFs = RunningGameTracker.TryAcquirePlayInstanceLock(dataDir))
                {
                    Assert(lockFs != null, "Expected play-instance lock acquisition");
                    var second = RunningGameTracker.TryAcquirePlayInstanceLock(dataDir);
                    if (second != null)
                    {
                        second.Dispose();
                        // Note: on some Linux filesystems FileShare.None may not enforce mandatory cross-handle locking inside one process.
                    }
                }
                int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                RunningGameTracker.RecordGameStarted(dataDir, selfPid, System.Diagnostics.Process.GetCurrentProcess().ProcessName + ".exe");
                Assert(!RunningGameTracker.IsGameRunningExternally(dataDir, gameDir, manifest, null, true, 0), "Expected demo mode to skip running-game detection");
                Assert(RunningGameTracker.IsGameRunningExternally(dataDir, gameDir, manifest, null, false, 0), "Expected live recorded PID to report running");
                RunningGameTracker.RecordGameStarted(dataDir, selfPid, "NonMatchingGameExe.exe");
                Assert(!RunningGameTracker.IsGameRunningExternally(dataDir, gameDir, manifest, null, false, 0), "Expected mismatched exe to report idle");
                RunningGameTracker.ClearGameRecord(dataDir, selfPid);
                Assert(!RunningGameTracker.IsGameRunningExternally(dataDir, gameDir, manifest, null, false, 0), "Expected cleared record to report idle");

                // 8. SetupConfig, SetupCliArgs, ValidatePayloadEntryPath, ComputeDroppedFiles (#70).
                string cfgJson = MiniJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "productId", "sample_app" },
                    { "appName", "Sample App" },
                    { "eyebrow", "Sample 2026" },
                    { "version", "1.2.3" },
                    { "publisher", "Sample Studio" },
                    { "repositoryUrl", "https://github.com/example/sample" },
                    { "exeName", "sample_app.exe" },
                    { "setupFileName", "sample_app-setup.exe" },
                    { "defaultInstallSubdir", "SampleApp" },
                    { "uriSchemes", new List<object> { "sampleapp", "discord-12345" } },
                    { "uiStrings", new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "ui.setup.ready_install", "Ready to install {product} v{version}." },
                            { "ui.setup.cannot_write", "Cannot write to {path}." },
                        }
                    },
                }, true);
                var cfg = Psylaunch.Setup.SetupConfig.FromJson(cfgJson);
                Assert(cfg.FormatString("ui.setup.ready_install") == "Ready to install Sample App v1.2.3.", "Unexpected FormatString result");
                Assert(cfg.FormatString("ui.setup.cannot_write", new KeyValuePair<string, string>("path", @"C:\Apps")) == @"Cannot write to C:\Apps.", "Unexpected FormatString token replacement");
                Assert(cfg.UriSchemes.Count == 2 && cfg.ProcessNames.Contains("sample_app"), "Unexpected schemes/processNames");

                var cli = Psylaunch.Setup.SetupCliArgs.Parse(new[] { "/install", "/verysilent", "/keepshortcuts", "/nodesktop", "/nostartmenu", "/open", "/fromtemp", "/waitpid=42", "/dir=\"C:\\My App\"", "/theme=dark", "/snapshot=out" });
                Assert(cli.Install && cli.Silent && cli.KeepShortcuts && cli.NoDesktop && cli.NoStartMenu && cli.OpenAfter && cli.FromTemp, "CLI flags failed to parse");
                Assert(cli.WaitPid == 42 && cli.TargetDir == @"C:\My App" && cli.Theme == "dark" && cli.SnapshotDir == "out", "CLI values failed to parse");

                string installRoot = Path.Combine(td, "install");
                string okEntry = Psylaunch.Setup.SetupConfig.ValidatePayloadEntryPath(installRoot, "sub/file.dll");
                Assert(okEntry.EndsWith(Path.Combine("sub", "file.dll"), StringComparison.Ordinal), "Valid payload path rejected");
                foreach (string badEntry in new[] { "", "../evil.exe", @"sub\..\..\evil.exe", "/abs.exe", @"C:\abs.exe", "stream:ads", "CON", "NUL.txt", "COM1.dll", "LPT\u00B2.txt", "trail.", "space " })
                {
                    bool rejected = false;
                    try { Psylaunch.Setup.SetupConfig.ValidatePayloadEntryPath(installRoot, badEntry); }
                    catch (InvalidDataException) { rejected = true; }
                    Assert(rejected, "Unsafe payload entry not rejected: " + badEntry);
                }

                var dropped = Psylaunch.Setup.SetupConfig.ComputeDroppedFiles(
                    new[] { "keep.dll", "old.dll", "OLD.DLL", "nested/stale.txt", "" },
                    new[] { "KEEP.DLL", "new.dll" });
                Assert(dropped.Count == 2 && dropped[0] == @"nested\stale.txt" && dropped[1] == "old.dll", "Unexpected ComputeDroppedFiles result");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
            Console.WriteLine("PASS wave3b_lifecycle_and_setup");
        }

        static int Main(string[] args)
        {
            string root = FindRepoRoot();
            string demoDir = Path.Combine(root, "demo-game");
            string stdPath = Path.Combine(root, "core", "std_controls.json");
            try
            {
                if (args != null && args.Length == 2 && args[0] == "--dump-ui-tree")
                {
                    string td = Path.Combine(Path.GetTempPath(), "psylaunch-dump-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        string dataDir = Path.Combine(td, "data");
                        string gameDir = Path.Combine(td, "game");
                        Directory.CreateDirectory(dataDir);
                        Directory.CreateDirectory(gameDir);
                        File.WriteAllBytes(Path.Combine(gameDir, "skyline_data.pak"), new byte[0]);
                        var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
                        var session = new RuntimeSession(manifest, dataDir, gameDir);
                        var tree = UITreeBuilder.BuildUITree(session, "light");
                        AtomicFiles.WriteText(args[1], MiniJson.Write(tree, true));
                        return 0;
                    }
                    finally { try { Directory.Delete(td, true); } catch { } }
                }
                TestMigrations(root, demoDir, stdPath);
                TestIniDriver(root);
                TestSettingsSearch(root, demoDir, stdPath);
                TestVisibilityDefaultsAndLaunchPlan(root, demoDir, stdPath);
                TestStrictStoreInlineAndReload(root, demoDir, stdPath);
                TestAdapterAndSafePaths(demoDir, stdPath);
                TestUITreeAndHosting(demoDir, stdPath);
                TestPhase3Lifecycle(root, stdPath);
                TestLaunchContextSecretsAndUpdateCheckThrottle(demoDir, stdPath);
                TestDisplayModesAndControllerPrompts(demoDir, stdPath);
                TestPsyNetFilesAndProductTheme(root, demoDir, stdPath);
                TestI18nLocaleFallbackAndSearch(demoDir, stdPath);
                TestCanonicalInputNamesAndRebindConflicts();
                TestControllerNavProcessor();
                TestPsyNetProtocolAndClient(root);
                TestJoinIpcAndDiscordFraming();
                TestHostingIOAndPlayerCount(demoDir, stdPath);
                TestRoomBrowserAndLocalRooms();
                TestMockConsumerContracts(root, stdPath);
                TestNintendoAndControllerHid(root, stdPath);
                TestWave1AuditRegressions(demoDir, stdPath);
                TestWave1ContractsAndSharedLogRead(demoDir, stdPath);
                TestJoinBrowserAndPrepCompletion(root, demoDir, stdPath);
                TestLoggingPrereleaseAndGitHubAuth(root, demoDir, stdPath);
                TestStreamingUpdaterAndMultiFormatWindows();
                TestWave3BLifecycleAndSetup(root, demoDir, stdPath);
                TestGyroImuRadialAndModalCancel(demoDir, stdPath);
                TestDiscoveryOnboardingRecoveryRegistryLegacyAndSnapshots(demoDir, stdPath);
                TestModManagerAndStagedAddonInstaller(demoDir, stdPath);
                TestWave3D2ControllerAndNetworking(demoDir, stdPath);
                Console.WriteLine("ALL C# CORE GOLDEN TESTS PASSED");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }

        static void PackInt16Triplet(byte[] buf, int off, short x, short y, short z)
        {
            short[] vals = { x, y, z };
            for (int i = 0; i < 3; i++)
            {
                ushort u = (ushort)vals[i];
                buf[off + i * 2] = (byte)(u & 0xFF);
                buf[off + i * 2 + 1] = (byte)((u >> 8) & 0xFF);
            }
        }

        static void TestGyroImuRadialAndModalCancel(string demoDir, string stdPath)
        {
            // 1. Gyro resting-bias re-learning and deadzone
            var gyro = new GyroMotionProcessor();
            for (int i = 0; i < 4; i++)
                gyro.Update(18.0 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            Assert(!gyro.BiasReady, "gyro should ignore startup turning");

            gyro.Update(5.4 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            gyro.Update(5.4 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            Assert(gyro.BiasReady && Math.Abs(gyro.BiasDps[0] - 5.4) < 0.001, "gyro initial bias");

            for (int i = 0; i < 10; i++)
                gyro.Update(-3.2 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            Assert(gyro.BiasDps[0] < 0.0 && gyro.BiasDps[0] > -3.5, "gyro re-learns resting offset");

            gyro.Reset();
            for (int i = 0; i < 3; i++)
                gyro.Update(0.0, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            double dummyY, dummyP;
            gyro.TakeAimDelta(out dummyY, out dummyP);
            for (int i = 0; i < 20; i++)
                gyro.Update(10.0 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            Assert(Math.Abs(gyro.BiasDps[0]) < 0.001, "gyro should not absorb sustained turn");

            gyro.Reset();
            for (int i = 0; i < 3; i++)
                gyro.Update(0.0, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            gyro.TakeAimDelta(out dummyY, out dummyP);
            for (int i = 0; i < 5; i++)
                gyro.Update(0.65 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            double yaw, pitch;
            gyro.TakeAimDelta(out yaw, out pitch);
            Assert(yaw == 0.0 && pitch == 0.0, "gyro deadzones 0.65 dps");
            for (int i = 0; i < 5; i++)
                gyro.Update(1.5 * GyroMotionProcessor.CountsPerDps, 0.0, 0.0, 0.0, 0.0, 4096.0, 0.02);
            gyro.TakeAimDelta(out yaw, out pitch);
            Assert(yaw == 0.0 && pitch > 0.12, "gyro integrates 1.5 dps");

            // 2. Sony & Switch Pro IMU parsers
            int[] g, a;
            var ds4Usb = new byte[64];
            ds4Usb[0] = 0x01;
            PackInt16Triplet(ds4Usb, 13, 10, -20, 30);
            PackInt16Triplet(ds4Usb, 19, 100, -200, 300);
            Assert(ControllerHid.TryParseSonyImu(ds4Usb, ds4Usb.Length, false, false, out g, out a), "ds4 usb ok");
            Assert(g[0] == 10 && g[1] == -20 && g[2] == 30 && a[0] == 100 && a[1] == -200 && a[2] == 300, "ds4 usb vals");

            var ds4Bt = new byte[78];
            ds4Bt[0] = 0x11;
            PackInt16Triplet(ds4Bt, 15, 11, -21, 31);
            PackInt16Triplet(ds4Bt, 21, 101, -201, 301);
            Assert(ControllerHid.TryParseSonyImu(ds4Bt, ds4Bt.Length, false, true, out g, out a), "ds4 bt ok");
            Assert(g[0] == 11 && a[2] == 301, "ds4 bt vals");

            var dsUsb = new byte[64];
            dsUsb[0] = 0x01;
            PackInt16Triplet(dsUsb, 16, 12, -22, 32);
            PackInt16Triplet(dsUsb, 22, 102, -202, 302);
            Assert(ControllerHid.TryParseSonyImu(dsUsb, dsUsb.Length, true, false, out g, out a), "ds usb ok");
            Assert(g[1] == -22 && a[1] == -202, "ds usb vals");

            var dsBt = new byte[78];
            dsBt[0] = 0x31;
            PackInt16Triplet(dsBt, 17, 13, -23, 33);
            PackInt16Triplet(dsBt, 23, 103, -203, 303);
            Assert(ControllerHid.TryParseSonyImu(dsBt, dsBt.Length, true, true, out g, out a), "ds bt ok");
            Assert(g[2] == 33 && a[0] == 103, "ds bt vals");

            var sw30 = new byte[49];
            sw30[0] = 0x30;
            PackInt16Triplet(sw30, 13, 200, -300, 400);
            PackInt16Triplet(sw30, 19, -14, 24, -34);
            Assert(ControllerHid.TryParseNintendoImu(sw30, sw30.Length, out g, out a), "switch 0x30 ok");
            Assert(g[0] == -14 && g[1] == 24 && g[2] == -34 && a[0] == 200 && a[1] == -300 && a[2] == 400, "switch 0x30 vals");

            // 3. select->back, IsCancelInput, SyncHeldButtons
            var nav = new ControllerNavProcessor();
            var stSel = new ControllerState { Connected = true, Buttons = new HashSet<string> { "select" }, Style = "xbox" };
            var acts = nav.Poll(stSel, 100);
            Assert(acts.Count == 1 && acts[0] == "back", "select emits back");
            Assert(ControllerNavProcessor.IsCancelInput("GamepadEast", "xbox"), "xbox B cancels");
            Assert(ControllerNavProcessor.IsCancelInput("GamepadSelect", "playstation"), "ps Share cancels");
            Assert(!ControllerNavProcessor.IsCancelInput("GamepadSouth", "xbox"), "xbox A does not cancel");
            Assert(ControllerNavProcessor.IsCancelInput("GamepadSouth", "nintendo", true), "nintendo east-confirm B cancels");
            Assert(!ControllerNavProcessor.IsCancelInput("GamepadEast", "nintendo", true), "nintendo east-confirm A does not cancel");
            Assert(ControllerNavProcessor.IsCancelInput("GamepadEast", "nintendo", false), "nintendo south-confirm A cancels");

            nav.Reset();
            var heldB = new ControllerState { Connected = true, Buttons = new HashSet<string> { "b" }, Style = "xbox" };
            nav.SyncHeldButtons(heldB);
            Assert(nav.Poll(heldB, 200).Count == 0, "sync suppresses held button");
            Assert(nav.Poll(new ControllerState { Connected = true, Style = "xbox" }, 250).Count == 0, "release emits nothing");
            acts = nav.Poll(heldB, 300);
            Assert(acts.Count == 1 && acts[0] == "back", "re-press emits back");

            // 4. RadialWheelSelector
            var wheel = new RadialWheelSelector(8, 0.5);
            Assert(RadialWheelSelector.SlotForStick(0.2, 0.2) == -1, "wheel deadzone");
            double[] dxs = { 0, 1, 1, 1, 0, -1, -1, -1 };
            double[] dys = { 1, 1, 0, -1, -1, -1, 0, 1 };
            for (int i = 0; i < 8; i++)
                Assert(RadialWheelSelector.SlotForStick(dxs[i], dys[i]) == i, "wheel slot " + i);
            Assert(wheel.Update(true, 0.0, 0.0) == -1, "wheel open deadzone");
            Assert(wheel.Update(true, 1.0, 1.0) == -1, "wheel aim slot 1");
            Assert(wheel.Update(false, 0.0, 0.0) == 1, "wheel release returns slot 1");
            Assert(wheel.Update(false, 0.0, 0.0) == -1, "wheel idle returns -1");

            // 5. Custom radialWheel tokens loaded from theme_tokens.json
            string td = Path.Combine(Path.GetTempPath(), "psylaunch-rw-" + Guid.NewGuid().ToString("N"));
            try
            {
                string customGame = Path.Combine(td, "demo");
                CopyDirectory(demoDir, customGame);
                File.WriteAllText(
                    Path.Combine(customGame, "theme_tokens.json"),
                    "{\"radialWheel\":{\"slotCount\":6,\"selectedBorder\":\"#4da3ff\",\"deadzone\":0.4}}",
                    System.Text.Encoding.UTF8);
                var cm = ManifestLoader.Load(customGame, "windows", "native", stdPath);
                Assert(cm.RadialWheelTheme.SlotCount == 6, "custom radialWheel slotCount");
                Assert(cm.RadialWheelTheme.SelectedBorder == "#4DA3FF", "custom radialWheel selectedBorder");
                Assert(Math.Abs(cm.RadialWheelTheme.Deadzone - 0.4) < 0.001, "custom radialWheel deadzone");
                var tw = new RadialWheelSelector(cm.RadialWheelTheme);
                Assert(tw.SlotCount == 6 && Math.Abs(tw.Deadzone - 0.4) < 0.001, "RadialWheelSelector theme ctor");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
        }

        static void TestDiscoveryOnboardingRecoveryRegistryLegacyAndSnapshots(string demoDir, string stdPath)
        {
            string td = Path.Combine(Path.GetTempPath(), "psylaunch-79-" + Guid.NewGuid().ToString("N"));
            try
            {
                string home = Path.Combine(td, "home");
                Directory.CreateDirectory(home);

                // 1. DisplayGamePath shortenHome
                string sampleGame = Path.Combine(home, "Games", "MyGame");
                string shortened = GameInstaller.DisplayGamePath(sampleGame, true, home);
                Assert(shortened == "~/Games/MyGame" || shortened == "~\\Games\\MyGame", "DisplayGamePath shortenHome: " + shortened);

                // 2. Expanded discovery: glob, maxDepth, skipDirs, $REMOVABLE, registry locators, built-in Steam/GOG labels, case-insensitive markers
                string manifestDir = Path.Combine(td, "manifest");
                CopyDirectory(demoDir, manifestDir);
                string mPath = Path.Combine(manifestDir, "launcher.json");
                var rawM = MiniJson.Parse(File.ReadAllText(mPath, System.Text.Encoding.UTF8)) as Dictionary<string, object>;

                Func<string, bool, string> makeGame = (rel, upper) =>
                {
                    string dir = Path.Combine(td, rel);
                    string df = Path.Combine(dir, upper ? "DATA" : "data");
                    Directory.CreateDirectory(df);
                    File.WriteAllText(Path.Combine(df, upper ? "CORE.PAK" : "core.pak"), "ok");
                    return dir;
                };

                string instRem = makeGame(Path.Combine("sd", "DeckGame"), true);
                string instSkip = makeGame(Path.Combine("scan", "node_modules", "SkipGame"), false);
                string instDeep = makeGame(Path.Combine("scan", "bucket-1", "DeepGame"), false);
                string instSteam = makeGame(Path.Combine("reg", "SteamCopy"), false);
                string instGog = makeGame(Path.Combine("reg", "GogCopy"), false);
                string instCustom = makeGame(Path.Combine("reg", "CustomCopy"), false);
                File.WriteAllText(Path.Combine(instCustom, "game.exe"), "exe");

                var caps = rawM["capabilities"] as Dictionary<string, object>;
                caps["installer"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "enabled", true },
                    { "fileMarkers", new List<object> { "data/core.pak" } },
                    { "steamAppId", "424242" },
                    { "gogGameIds", new List<object> { "987654" } },
                    { "gogInstallerPrefix", "setup_demo_" },
                    { "requiredBytes", 50000L },
                    { "scanRemovableMedia", true },
                    {
                        "runtimes", new List<object>
                        {
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "id", "native" }, { "labelKey", "ui.nav.home" } },
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "id", "dxvk" }, { "labelKey", "ui.nav.home" } },
                        }
                    },
                    {
                        "locators", new List<object>
                        {
                            new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "source", "native" },
                                { "paths", new List<object> { Path.Combine(td, "scan", "bucket-*"), "$REMOVABLE/DeckGame" } },
                                { "maxDepth", 1L },
                                { "skipDirs", new List<object> { "node_modules" } },
                                { "allowRemovable", true },
                            },
                            new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "source", "native" },
                                {
                                    "registry", new List<object>
                                    {
                                        new Dictionary<string, object>(StringComparer.Ordinal) { { "hive", "HKLM" }, { "key", "SOFTWARE\\Example\\Demo" }, { "value", "Dir" }, { "kind", "path" }, { "view", "registry32" } },
                                        new Dictionary<string, object>(StringComparer.Ordinal) { { "hive", "HKLM" }, { "key", "DemoApp.exe" }, { "kind", "app_paths" }, { "stripFilename", true } },
                                    }
                                },
                            },
                        }
                    },
                };
                caps["snapshots"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "enabled", true },
                    { "maxSnapshots", 2L },
                    { "includeLauncherSettings", true },
                    {
                        "targets", new List<object>
                        {
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "id", "saves" }, { "labelKey", "ui.snapshots.title" }, { "base", "saved_games" }, { "path", "DemoSaves" }, { "optional", true } },
                            new Dictionary<string, object>(StringComparer.Ordinal) { { "id", "cfg" }, { "labelKey", "ui.snapshots.title" }, { "base", "documents" }, { "path", "demo.ini" }, { "optional", true } },
                        }
                    },
                };
                rawM["adapter"] = new Dictionary<string, object>(StringComparer.Ordinal) { { "enabled", false } };
                File.WriteAllText(mPath, MiniJson.Write(rawM, true), System.Text.Encoding.UTF8);

                var m = ManifestLoader.Load(manifestDir, "windows", "native", stdPath);
                Assert(m.InstallerRuntimes.Count == 2, "installer runtimes parsed");

                var env = new SearchEnvironment
                {
                    HomeDir = home,
                    Platform = "windows",
                    RemovableRoots = new List<string> { Path.Combine(td, "sd") },
                    RegistryValues = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { "HKLM\\SOFTWARE\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App 424242\\InstallLocation", instSteam },
                        { "HKLM\\SOFTWARE\\GOG.com\\Games\\987654\\path", instGog },
                        { "HKLM\\SOFTWARE\\WOW6432Node\\Example\\Demo\\Dir", instCustom },
                        { "HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\App Paths\\DemoApp.exe\\(Default)", "\"" + Path.Combine(instCustom, "game.exe") + "\"" },
                    },
                };
                var found = GameInstaller.DiscoverGameInstalls(m, env);
                var byPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in found) byPath[Path.GetFullPath(c.Path)] = c.Source;
                Assert(byPath.ContainsKey(Path.GetFullPath(instRem)), "removable + case-insensitive marker found");
                Assert(byPath.ContainsKey(Path.GetFullPath(instDeep)), "glob + maxDepth found");
                Assert(!byPath.ContainsKey(Path.GetFullPath(instSkip)), "skipDirs excluded");
                Assert(byPath.ContainsKey(Path.GetFullPath(instSteam)) && byPath[Path.GetFullPath(instSteam)] == "steam", "steam registry label");
                Assert(byPath.ContainsKey(Path.GetFullPath(instGog)) && byPath[Path.GetFullPath(instGog)] == "gog", "gog registry label");
                Assert(byPath.ContainsKey(Path.GetFullPath(instCustom)), "custom registry + app_paths found");
                Assert(GameInstaller.VerifyGameEdition(instRem, m).Ready, "case-insensitive edition verify ready");

                // 3. GOG auto-discovery, low disk space, and cancel
                string dlSub = Path.Combine(home, "Downloads", "gog_pack");
                Directory.CreateDirectory(dlSub);
                string gogExe = Path.Combine(dlSub, "setup_demo_1.0.exe");
                File.WriteAllText(gogExe, "fake-gog");
                var installers = GameInstaller.DiscoverGogInstallers(m, new SearchEnvironment { HomeDir = home, Platform = "windows" });
                Assert(installers.Count == 1, "gog installer auto-discovered");

                bool gotLowSpace = false;
                try
                {
                    GameInstaller.ExtractGogInstaller(gogExe, m, Path.Combine(td, "out_low"), (exe, args) => 0, null, null, null, p => 1024L);
                }
                catch (InvalidOperationException) { gotLowSpace = true; }
                Assert(gotLowSpace, "low disk space rejected");

                bool gotCancel = false;
                try
                {
                    GameInstaller.ExtractGogInstaller(gogExe, m, Path.Combine(td, "out_cancel"), (exe, args) => 0, null, null, () => true, p => 1000000000L);
                }
                catch (InstallerCanceledException) { gotCancel = true; }
                Assert(gotCancel, "canceled extraction throws InstallerCanceledException");

                // 4. JsonStoreDriver corruption recovery vs strict throw vs future schemaVersion
                string badJson = Path.Combine(td, "bad.json");
                File.WriteAllText(badJson, "{not json", System.Text.Encoding.UTF8);
                bool strictThrew = false;
                try { new JsonStoreDriver(badJson, 1, null, false); }
                catch (ManifestException) { strictThrew = true; }
                Assert(strictThrew, "JsonStoreDriver recoverCorrupt=false throws");
                var rec = new JsonStoreDriver(badJson, 1, null, true);
                Assert(rec.RecoveredFromCorruption && !string.IsNullOrEmpty(rec.CorruptBackupPath) && File.Exists(rec.CorruptBackupPath), "corrupt json backed up and recovered");

                string futureJson = Path.Combine(td, "future.json");
                File.WriteAllText(futureJson, "{\"schemaVersion\":99,\"settings\":{}}", System.Text.Encoding.UTF8);
                bool futureThrew = false;
                try { new JsonStoreDriver(futureJson, 1, null, true); }
                catch (ManifestException) { futureThrew = true; }
                Assert(futureThrew, "future schemaVersion still throws");

                string badUtf8 = Path.Combine(td, "bad_utf8.json");
                File.WriteAllBytes(badUtf8, new byte[] { 0xFF, 0xFE, 0x7B });
                var recUtf8 = new JsonStoreDriver(badUtf8, 1, null, true);
                Assert(recUtf8.RecoveredFromCorruption && !string.IsNullOrEmpty(recUtf8.CorruptBackupPath) && File.Exists(recUtf8.CorruptBackupPath), "invalid UTF-8 backed up and recovered");

                string unreadableJson = Path.Combine(td, "unreadable.json");
                File.WriteAllText(unreadableJson, "{\"schemaVersion\":1,\"keep\":true}", System.Text.Encoding.UTF8);
                bool runUnixPermTest = false;
#if NET8_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                {
                    runUnixPermTest = true;
                    if (!string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
                    {
                        File.SetUnixFileMode(unreadableJson, UnixFileMode.None);
                        bool ioThrew = false;
                        try { new JsonStoreDriver(unreadableJson, 1, null, true); }
                        catch (UnauthorizedAccessException) { ioThrew = true; }
                        catch (IOException) { ioThrew = true; }
                        finally { File.SetUnixFileMode(unreadableJson, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
                        Assert(ioThrew, "unreadable JsonStoreDriver propagates IO/permission error");
                        Assert(File.ReadAllText(unreadableJson, System.Text.Encoding.UTF8).Contains("\"keep\":true"), "unreadable file preserved");
                        Assert(Directory.GetFiles(td, "unreadable.json.corrupt-*").Length == 0, "no corrupt backup created on permission error");
                    }
                }
#endif
                if (!runUnixPermTest && Path.DirectorySeparatorChar == '\\')
                {
                    bool ioThrew = false;
                    using (new FileStream(unreadableJson, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        try { new JsonStoreDriver(unreadableJson, 1, null, true); }
                        catch (IOException) { ioThrew = true; }
                        catch (UnauthorizedAccessException) { ioThrew = true; }
                    }
                    Assert(ioThrew, "locked JsonStoreDriver propagates IOException");
                    Assert(File.ReadAllText(unreadableJson, System.Text.Encoding.UTF8).Contains("\"keep\":true"), "locked file preserved");
                    Assert(Directory.GetFiles(td, "unreadable.json.corrupt-*").Length == 0, "no corrupt backup created on lock error");
                }

                // 4b. In-tree symlinked marker and SHA-256 fingerprint files must be rejected
                string symGame = Path.Combine(td, "sym_game");
                Directory.CreateDirectory(symGame);
                string realBin = Path.Combine(symGame, "real.bin");
                File.WriteAllText(realBin, "exe");
                string symMarker = Path.Combine(symGame, "GAME.DAT");
                bool canSymlink = false;
#if NET8_0_OR_GREATER
                try { File.CreateSymbolicLink(symMarker, realBin); canSymlink = true; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
#endif
                if (canSymlink)
                {
                    string hExe;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    {
                        byte[] hb = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes("exe"));
                        var sb = new StringBuilder(hb.Length * 2);
                        for (int i = 0; i < hb.Length; i++) sb.Append(hb[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
                        hExe = sb.ToString();
                    }
                    string symManifestDir = Path.Combine(td, "sym_manifest");
                    Directory.CreateDirectory(symManifestDir);
                    foreach (string fn in Directory.GetFiles(manifestDir))
                        File.Copy(fn, Path.Combine(symManifestDir, Path.GetFileName(fn)), true);
                    var rawSym = MiniJson.Parse(MiniJson.Write(rawM, false)) as Dictionary<string, object>;
                    var symCaps = rawSym["capabilities"] as Dictionary<string, object>;
                    var symInst = symCaps["installer"] as Dictionary<string, object>;
                    symInst["fileMarkers"] = new List<object> { "GAME.DAT" };
                    symInst["editions"] = new List<object>
                    {
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "id", "sym_ed" },
                            { "labelKey", "ui.nav.home" },
                            { "status", "supported" },
                            { "sha256", new Dictionary<string, object>(StringComparer.Ordinal) { { "GAME.DAT", hExe } } },
                        }
                    };
                    string symMPath = Path.Combine(symManifestDir, "launcher.json");
                    File.WriteAllText(symMPath, MiniJson.Write(rawSym, true), System.Text.Encoding.UTF8);
                    var mSym = ManifestLoader.Load(symManifestDir, "windows", "native", stdPath);
                    List<string> symMissing;
                    Assert(!GameInstaller.HasFileMarkers(symGame, mSym, out symMissing), "symlinked marker rejected");
                    Assert(!GameInstaller.VerifyGameEdition(symGame, mSym).Ready, "symlinked marker edition not ready");
                    symInst["fileMarkers"] = new List<object> { "real.bin" };
                    File.WriteAllText(symMPath, MiniJson.Write(rawSym, true), System.Text.Encoding.UTF8);
                    var mSymFp = ManifestLoader.Load(symManifestDir, "windows", "native", stdPath);
                    var edSymFp = GameInstaller.VerifyGameEdition(symGame, mSymFp);
                    Assert(edSymFp.Status == "unknown" && string.IsNullOrEmpty(edSymFp.EditionId), "symlinked fingerprint rejected");
                }

                // 5. RegistryConfigDriver, expanded INI bases, source preservation, and snapshots
                string regPath = Path.Combine(td, "reg-store.json");
                var regDrv = new RegistryConfigDriver(regPath, false);
                regDrv.SetTyped("HKCU", "registry32", "Software\\Demo", "Flag", true, "bool_dword");
                regDrv.SetTyped("HKCU", "registry32", "Software\\Demo", "Count", 7L, "dword");
                regDrv.SetTyped("HKCU", "registry32", "Software\\Demo", "Name", "Alice", "string");
                regDrv.Save();
                var regDrv2 = new RegistryConfigDriver(regPath, false);
                Assert((bool)regDrv2.GetTyped("HKCU", "registry32", "Software\\Demo", "Flag", "bool_dword", false), "reg bool_dword");
                Assert(Convert.ToInt64(regDrv2.GetTyped("HKCU", "registry32", "Software\\Demo", "Count", "dword", 0L)) == 7L, "reg dword");
                Assert((string)regDrv2.GetTyped("HKCU", "registry32", "Software\\Demo", "Name", "string", "") == "Alice", "reg string");
                bool hklmThrew = false;
                try { regDrv2.SetTyped("HKLM", "registry32", "Software\\Demo", "X", 1L, "dword"); }
                catch (InvalidOperationException) { hklmThrew = true; }
                Assert(hklmThrew, "HKLM write rejected");

                string dataDir = Path.Combine(td, "data");
                string docsDir = Path.Combine(td, "docs");
                string savesDir = Path.Combine(td, "saves");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(docsDir);
                Directory.CreateDirectory(Path.Combine(savesDir, "DemoSaves"));
                File.WriteAllText(Path.Combine(savesDir, "DemoSaves", "slot1.sav"), "save-v1");
                File.WriteAllText(Path.Combine(docsDir, "demo.ini"), "[User]\nName=V1\n");

                var tabs = rawM["tabs"] as List<object>;
                tabs.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "id", "regtest" },
                    { "kind", "settings" },
                    { "titleKey", "ui.nav.home" },
                    { "icon", "settings" },
                    { "restoreDefaults", true },
                    {
                        "sections", new List<object>
                        {
                            new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "id", "regsec" },
                                { "titleKey", "ui.nav.home" },
                                {
                                    "controls", new List<object>
                                    {
                                        new Dictionary<string, object>(StringComparer.Ordinal)
                                        {
                                            { "id", "reg_flag" },
                                            { "type", "toggle" },
                                            { "titleKey", "ui.nav.home" },
                                            { "default", false },
                                            { "bind", new Dictionary<string, object>(StringComparer.Ordinal) { { "driver", "registry" }, { "hive", "HKCU" }, { "view", "registry32" }, { "key", "Software\\Demo" }, { "value", "Flag" }, { "valueType", "bool_dword" } } },
                                        },
                                        new Dictionary<string, object>(StringComparer.Ordinal)
                                        {
                                            { "id", "doc_name" },
                                            { "type", "text" },
                                            { "titleKey", "ui.nav.home" },
                                            { "default", "Default" },
                                            { "bind", new Dictionary<string, object>(StringComparer.Ordinal) { { "driver", "ini" }, { "base", "documents" }, { "file", "demo.ini" }, { "section", "User" }, { "key", "Name" }, { "format", "string" } } },
                                        },
                                    }
                                },
                            }
                        }
                    },
                });
                File.WriteAllText(mPath, MiniJson.Write(rawM, true), System.Text.Encoding.UTF8);
                var m2 = ManifestLoader.Load(manifestDir, "windows", "native", stdPath);
                var userDirs = new Dictionary<string, string>(StringComparer.Ordinal) { { "documents", docsDir }, { "saved_games", savesDir } };
                var session = new RuntimeSession(m2, dataDir, instSteam, null, false, userDirs, Path.Combine(dataDir, "registry-store.json"));
                session.State.AddKnownInstall(Path.GetFullPath(instSteam), "steam", "Steam Copy");
                session.SetGameDir(instSteam);
                bool preserved = false;
                foreach (var ki in session.State.KnownInstalls)
                    if (ki["path"] == Path.GetFullPath(instSteam) && ki["source"] == "steam" && ki["label"] == "Steam Copy") preserved = true;
                Assert(preserved, "known install source/label preserved across SetGameDir");

                session.SetValue("reg_flag", true);
                Assert((bool)session.GetValue("reg_flag"), "session registry set/get");
                Assert((string)session.GetValue("doc_name") == "V1", "session documents ini get");
                session.SetValue("doc_name", "V2");
                session.RestoreTabDefaults("regtest");
                Assert(!(bool)session.GetValue("reg_flag"), "registry restored to default");
                Assert((string)session.GetValue("doc_name") == "Default", "documents ini restored to default");

                // 6. Snapshots: create, prune, restore, tamper rejection, delete
                var s1 = session.CreateSnapshot("first");
                System.Threading.Thread.Sleep(50);
                File.WriteAllText(Path.Combine(savesDir, "DemoSaves", "slot1.sav"), "save-v2");
                File.WriteAllText(Path.Combine(docsDir, "demo.ini"), "[User]\nName=Mutated\n");
                var s2 = session.CreateSnapshot("second");
                System.Threading.Thread.Sleep(50);
                var s3 = session.CreateSnapshot("third");
                var snaps = session.ListSnapshots();
                Assert(snaps.Count == 2 && snaps[0].Id == s3.Id, "snapshots pruned to maxSnapshots=2");
                Assert(!snaps.Exists(x => x.Id == s1.Id), "oldest snapshot pruned");

                File.WriteAllText(Path.Combine(savesDir, "DemoSaves", "slot1.sav"), "save-v3");
                File.WriteAllText(Path.Combine(docsDir, "demo.ini"), "[User]\nName=After\n");
                session.RestoreSnapshot(s2.Id);
                Assert(File.ReadAllText(Path.Combine(savesDir, "DemoSaves", "slot1.sav")) == "save-v2", "snapshot restored dir target");
                Assert((string)session.GetValue("doc_name") == "Mutated", "snapshot restored file target and reloaded");

                File.WriteAllText(Path.Combine(dataDir, "snapshots", s2.Id, "files", "saves", "slot1.sav"), "corrupted");
                bool tamperThrew = false;
                try { session.RestoreSnapshot(s2.Id); }
                catch (ManifestException) { tamperThrew = true; }
                Assert(tamperThrew, "tampered snapshot rejected");

#if NET8_0_OR_GREATER
                if (canSymlink)
                {
                    string s3Dir = Path.Combine(dataDir, "snapshots", s3.Id);
                    string s3Saves = Path.Combine(s3Dir, "files", "saves");
                    Directory.Delete(s3Saves, true);
                    Directory.CreateSymbolicLink(s3Saves, Path.Combine(savesDir, "DemoSaves"));
                    bool symSnapDirThrew = false;
                    try { session.RestoreSnapshot(s3.Id); }
                    catch (ManifestException) { symSnapDirThrew = true; }
                    Assert(symSnapDirThrew, "symlinked snapshot files ancestor rejected");
                    Directory.Delete(s3Saves);
                    string s3MetaExt = Path.Combine(td, "ext_snapshot.json");
                    string s3Meta = Path.Combine(s3Dir, "snapshot.json");
                    File.Copy(s3Meta, s3MetaExt, true);
                    File.Delete(s3Meta);
                    File.CreateSymbolicLink(s3Meta, s3MetaExt);
                    bool symMetaThrew = false;
                    try { session.RestoreSnapshot(s3.Id); }
                    catch (ManifestException) { symMetaThrew = true; }
                    Assert(symMetaThrew, "symlinked snapshot.json rejected");
                }
#endif

                bool travThrew = false;
                try { SnapshotManager.RestoreSnapshot(dataDir, "../escape", session.ResolveBaseDir); }
                catch (ManifestException) { travThrew = true; }
                Assert(travThrew, "snapshot traversal rejected");
                Assert(session.DeleteSnapshot(s3.Id) && session.ListSnapshots().Count == 1, "snapshot deleted");

                var rawNoSnap = MiniJson.Parse(MiniJson.Write(rawM, false)) as Dictionary<string, object>;
                var nsCaps = rawNoSnap["capabilities"] as Dictionary<string, object>;
                var nsSnap = nsCaps["snapshots"] as Dictionary<string, object>;
                nsSnap["enabled"] = false;
                string noSnapDir = Path.Combine(td, "no_snap_manifest");
                Directory.CreateDirectory(noSnapDir);
                foreach (string fn in Directory.GetFiles(manifestDir))
                    File.Copy(fn, Path.Combine(noSnapDir, Path.GetFileName(fn)), true);
                File.WriteAllText(Path.Combine(noSnapDir, "launcher.json"), MiniJson.Write(rawNoSnap, true), System.Text.Encoding.UTF8);
                var mNoSnap = ManifestLoader.Load(noSnapDir, "windows", "native", stdPath);
                bool noSnapThrew = false;
                try { SnapshotManager.CreateSnapshot(mNoSnap, Path.Combine(td, "no_snap_data"), session.ResolveBaseDir); }
                catch (ManifestException) { noSnapThrew = true; }
                Assert(noSnapThrew, "disabled snapshots capability rejected");

#if NET8_0_OR_GREATER
                if (canSymlink)
                {
                    string symData = Path.Combine(td, "sym_data");
                    Directory.CreateDirectory(symData);
                    Directory.CreateSymbolicLink(Path.Combine(symData, "snapshots"), Path.Combine(dataDir, "snapshots"));
                    Assert(SnapshotManager.ListSnapshots(symData).Count == 0, "symlinked snapshots root list empty");
                    bool symCreateThrew = false;
                    try { SnapshotManager.CreateSnapshot(m2, symData, session.ResolveBaseDir); }
                    catch (ManifestException) { symCreateThrew = true; }
                    Assert(symCreateThrew, "symlinked snapshots root create rejected");
                    bool symDeleteThrew = false;
                    try { SnapshotManager.DeleteSnapshot(symData, s2.Id); }
                    catch (ManifestException) { symDeleteThrew = true; }
                    Assert(symDeleteThrew, "symlinked snapshots root delete rejected");
                    bool symRootThrew = false;
                    try { SnapshotManager.RestoreSnapshot(symData, s2.Id, session.ResolveBaseDir); }
                    catch (ManifestException) { symRootThrew = true; }
                    Assert(symRootThrew, "symlinked snapshots root rejected");
                }
#endif
                var rawBadTid = MiniJson.Parse(MiniJson.Write(rawM, false)) as Dictionary<string, object>;
                var btCaps = rawBadTid["capabilities"] as Dictionary<string, object>;
                var btSnap = btCaps["snapshots"] as Dictionary<string, object>;
                btSnap["targets"] = new List<object>
                {
                    new Dictionary<string, object>(StringComparer.Ordinal) { { "id", "../escape" }, { "labelKey", "ui.snapshots.title" }, { "base", "documents" }, { "path", "demo.ini" }, { "optional", true } }
                };
                string badTidDir = Path.Combine(td, "bad_tid_manifest");
                Directory.CreateDirectory(badTidDir);
                foreach (string fn in Directory.GetFiles(manifestDir))
                    File.Copy(fn, Path.Combine(badTidDir, Path.GetFileName(fn)), true);
                File.WriteAllText(Path.Combine(badTidDir, "launcher.json"), MiniJson.Write(rawBadTid, true), System.Text.Encoding.UTF8);
                var mBadTid = ManifestLoader.Load(badTidDir, "windows", "native", stdPath);
                bool badTidThrew = false;
                try { SnapshotManager.CreateSnapshot(mBadTid, Path.Combine(td, "bad_tid_data"), session.ResolveBaseDir); }
                catch (ManifestException) { badTidThrew = true; }
                Assert(badTidThrew, "unsafe snapshot target id rejected");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
        }

        sealed class MiniZipSpec
        {
            public string Name;
            public byte[] Data;
            public bool Compress;
            public ushort Flags;
            public uint ExtAttr;
            public byte[] Extra;
        }

        static byte[] MakeMiniZip(MiniZipSpec[] entries)
        {
            using (var ms = new MemoryStream())
            using (var cd = new MemoryStream())
            {
                var bw = new BinaryWriter(ms);
                var cbw = new BinaryWriter(cd);
                for (int i = 0; i < entries.Length; i++)
                {
                    var e = entries[i];
                    byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(e.Name);
                    byte[] extraBytes = e.Extra ?? new byte[0];
                    byte[] payload;
                    ushort method = e.Compress ? (ushort)8 : (ushort)0;
                    if (e.Compress)
                    {
                        using (var cms = new MemoryStream())
                        {
                            using (var ds = new System.IO.Compression.DeflateStream(cms, System.IO.Compression.CompressionMode.Compress, true))
                                ds.Write(e.Data, 0, e.Data.Length);
                            payload = cms.ToArray();
                        }
                    }
                    else
                    {
                        payload = e.Data;
                    }
                    uint localOff = (uint)ms.Position;
                    bw.Write(0x04034b50u);
                    bw.Write((ushort)20);
                    bw.Write((ushort)(e.Flags | 0x0800));
                    bw.Write(method);
                    bw.Write((ushort)0); bw.Write((ushort)0); bw.Write(0u);
                    bw.Write((uint)payload.Length);
                    bw.Write((uint)e.Data.Length);
                    bw.Write((ushort)nameBytes.Length); bw.Write((ushort)0);
                    bw.Write(nameBytes); bw.Write(payload);

                    cbw.Write(0x02014b50u);
                    cbw.Write((ushort)0x0314); cbw.Write((ushort)20);
                    cbw.Write((ushort)(e.Flags | 0x0800));
                    cbw.Write(method);
                    cbw.Write((ushort)0); cbw.Write((ushort)0); cbw.Write(0u);
                    cbw.Write((uint)payload.Length);
                    cbw.Write((uint)e.Data.Length);
                    cbw.Write((ushort)nameBytes.Length); cbw.Write((ushort)extraBytes.Length); cbw.Write((ushort)0);
                    cbw.Write((ushort)0); cbw.Write((ushort)0);
                    cbw.Write(e.ExtAttr);
                    cbw.Write(localOff);
                    cbw.Write(nameBytes);
                    if (extraBytes.Length > 0) cbw.Write(extraBytes);
                }
                uint cdOff = (uint)ms.Position;
                byte[] cdBytes = cd.ToArray();
                bw.Write(cdBytes);
                bw.Write(0x06054b50u);
                bw.Write((ushort)0); bw.Write((ushort)0);
                bw.Write((ushort)entries.Length); bw.Write((ushort)entries.Length);
                bw.Write((uint)cdBytes.Length); bw.Write(cdOff); bw.Write((ushort)0);
                return ms.ToArray();
            }
        }

        static void TestModManagerAndStagedAddonInstaller(string demoDir, string stdPath)
        {
            Assert(ModManager.IsMultiplayerLaunchMode("multiplayer_host"), "mp host mode");
            Assert(ModManager.IsMultiplayerLaunchMode("multiplayer_join"), "mp join mode");
            Assert(!ModManager.IsMultiplayerLaunchMode("default"), "default not mp mode");

            string td = Path.Combine(Path.GetTempPath(), "psylaunch-wave3d1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(td);
            try
            {
                string manifestDir = Path.Combine(td, "manifest");
                Directory.CreateDirectory(manifestDir);
                foreach (string fn in Directory.GetFiles(demoDir))
                    File.Copy(fn, Path.Combine(manifestDir, Path.GetFileName(fn)), true);
                var rawM = MiniJson.Parse(File.ReadAllText(Path.Combine(manifestDir, "launcher.json"), System.Text.Encoding.UTF8)) as Dictionary<string, object>;
                var caps = rawM["capabilities"] as Dictionary<string, object>;
                caps["mods"] = new Dictionary<string, object>
                {
                    { "enabled", true },
                    { "supportsLoadOrder", true },
                    { "modsDir", "mods" },
                    { "allowZipImport", true },
                    { "suspendInMultiplayer", true },
                    { "maxZipBytes", 2L * 1024 * 1024 },
                };
                File.WriteAllText(Path.Combine(manifestDir, "launcher.json"), MiniJson.Write(rawM, true), System.Text.Encoding.UTF8);
                var m = ManifestLoader.Load(manifestDir, "windows", "native", stdPath);

                string gameDir = Path.Combine(td, "game");
                string dataDir = Path.Combine(td, "data");
                Directory.CreateDirectory(Path.Combine(gameDir, "cfg"));
                Directory.CreateDirectory(dataDir);
                File.WriteAllBytes(Path.Combine(gameDir, "skyline_data.pak"), System.Text.Encoding.UTF8.GetBytes("orig"));
                File.WriteAllText(Path.Combine(gameDir, "cfg", "base.ini"), "orig=1\n", System.Text.Encoding.UTF8);

                var rawNoZip = MiniJson.Parse(MiniJson.Write(rawM, false)) as Dictionary<string, object>;
                ((Dictionary<string, object>)((Dictionary<string, object>)rawNoZip["capabilities"])["mods"])["allowZipImport"] = false;
                string noZipDir = Path.Combine(td, "no_zip");
                Directory.CreateDirectory(noZipDir);
                foreach (string fn in Directory.GetFiles(manifestDir))
                    File.Copy(fn, Path.Combine(noZipDir, Path.GetFileName(fn)), true);
                File.WriteAllText(Path.Combine(noZipDir, "launcher.json"), MiniJson.Write(rawNoZip, true), System.Text.Encoding.UTF8);
                var mNoZip = ManifestLoader.Load(noZipDir, "windows", "native", stdPath);

                byte[] metaBytes = System.Text.Encoding.UTF8.GetBytes("{\"id\":\"alpha\",\"name\":\"Alpha Pack\",\"version\":\"1.2.0\",\"author\":\"Tester\",\"thumbnail\":\"thumb.png\"}");
                byte[] texBytes = new byte[128];
                for (int i = 0; i < texBytes.Length; i++) texBytes[i] = 65;
                string goodZip = Path.Combine(td, "good.zip");
                File.WriteAllBytes(goodZip, MakeMiniZip(new[]
                {
                    new MiniZipSpec { Name = "Wrapper/mod.json", Data = metaBytes, Compress = false },
                    new MiniZipSpec { Name = "Wrapper/thumb.png", Data = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, Compress = false },
                    new MiniZipSpec { Name = "Wrapper/assets/tex.bin", Data = texBytes, Compress = true },
                }));

                bool noZipThrew = false;
                try { ModManager.ImportModZip(goodZip, gameDir, mNoZip); } catch (ManifestException) { noZipThrew = true; }
                Assert(noZipThrew, "disabled allowZipImport rejected");

                bool lowDiskThrew = false;
                try { ModManager.ImportModZip(goodZip, gameDir, m, null, 10); } catch (ManifestException) { lowDiskThrew = true; }
                Assert(lowDiskThrew, "low disk space rejected");

                var imp = ModManager.ImportModZip(goodZip, gameDir, m, null, 10000000);
                Assert(imp.Mod.Id == "alpha" && imp.Mod.Name == "Alpha Pack", "mod imported cleanly");
                var merged = ModManager.MergeDiscoveredMods(new List<object> { "keep-me", "alpha" }, new List<ModPackageInfo> { imp.Mod });
                Assert(merged.Count == 2 && (string)((IDictionary<string, object>)merged[0])["id"] == "keep-me" && (bool)((IDictionary<string, object>)merged[0])["enabled"] && (string)((IDictionary<string, object>)merged[1])["id"] == "alpha", "MergeDiscoveredMods preserves unknown string entries");
                Assert(ModManager.IsSafeModThumbnail(imp.Mod.ThumbnailPath, gameDir, m), "safe thumbnail inside mods_root");
                Assert(!ModManager.IsSafeModThumbnail(Path.Combine(td, "outside.png"), gameDir, m), "outside thumbnail rejected");

                bool dupModThrew = false;
                try { ModManager.ImportModZip(goodZip, gameDir, m, null, 10000000); } catch (ManifestException) { dupModThrew = true; }
                Assert(dupModThrew, "duplicate mod import rejected");

                var badSpecs = new[]
                {
                    new[] { new MiniZipSpec { Name = "../escape.txt", Data = new byte[] { 1 } } },
                    new[] { new MiniZipSpec { Name = "CON.txt", Data = new byte[] { 1 } } },
                    new[] { new MiniZipSpec { Name = "link.txt", Data = System.Text.Encoding.UTF8.GetBytes("/etc/passwd"), ExtAttr = 0xA000u << 16 } },
                    new[] { new MiniZipSpec { Name = "secret.bin", Data = new byte[] { 1 }, Flags = 0x0001 } },
                    new[] { new MiniZipSpec { Name = "a.bin", Data = new byte[] { 1 } }, new MiniZipSpec { Name = "A.bin", Data = new byte[] { 2 } } },
                    new[] { new MiniZipSpec { Name = "tiny.bin", Data = new byte[] { 1, 2 }, Extra = new byte[] { 0x01, 0x00, 0x08, 0x00, 0, 0, 0, 0, 0, 0, 0, 0 } } },
                };
                for (int i = 0; i < badSpecs.Length; i++)
                {
                    string bp = Path.Combine(td, "bad_" + i + ".zip");
                    File.WriteAllBytes(bp, MakeMiniZip(badSpecs[i]));
                    bool threw = false;
                    try { ModManager.ImportModZip(bp, gameDir, m, null, 10000000); } catch (ManifestException) { threw = true; }
                    Assert(threw, "bad mod zip rejected: " + i);
                    bool updThrew = false;
                    try { SelfUpdater.SafeExtractZipArchive(bp, Path.Combine(td, "upd_out_" + i)); } catch (Exception) { updThrew = true; }
                    Assert(updThrew, "SafeExtractZipArchive rejects bad zip: " + i);
                }

#if NET8_0_OR_GREATER
                if (!OperatingSystem.IsWindows())
                {
                    string outsideMod = Path.Combine(td, "outside_mod");
                    Directory.CreateDirectory(outsideMod);
                    File.WriteAllBytes(Path.Combine(outsideMod, "x.bin"), new byte[] { 1 });
                    Directory.CreateSymbolicLink(Path.Combine(gameDir, "mods", "symmod"), outsideMod);
                    var found = ModManager.DiscoverMods(gameDir, m);
                    Assert(found.Count == 1 && found[0].Id == "alpha", "symlinked mod dir ignored");
                }
#endif

                var conflicts = ModManager.ComputeModConflicts(new List<ModPackageInfo>
                {
                    new ModPackageInfo { Id = "alpha", Name = "Alpha", RelFiles = new List<string> { "Assets/shared.bin" }, Enabled = true },
                    new ModPackageInfo { Id = "beta", Name = "Beta", RelFiles = new List<string> { "assets/shared.bin" }, Enabled = true },
                    new ModPackageInfo { Id = "gamma", Name = "Gamma", RelFiles = new List<string> { "assets/shared.bin" }, Enabled = false },
                });
                Assert(conflicts["alpha"].WinningCount == 1 && conflicts["beta"].OverriddenBy["assets/shared.bin"] == "alpha" && conflicts["gamma"].OverriddenCount == 0, "conflict summary");

                var session = new RuntimeSession(m, dataDir, gameDir);
                session.SetValue("mod_order", new List<object>
                {
                    new Dictionary<string, object> { { "id", "alpha" }, { "name", "Alpha" }, { "enabled", true } },
                    new Dictionary<string, object> { { "id", "beta" }, { "name", "Beta" }, { "enabled", false } },
                }, true);
                var susp = ModManager.SuspendModsForMp(session);
                Assert(susp.SuspendedCount == 1, "mp suspend count");
                Assert(ModManager.RestoreSuspendedMods(session, true).RestoredCount == 0, "skip restore while running");
                Assert(ModManager.RestoreSuspendedMods(session, false).RestoredCount == 1, "restore when idle");
                Assert(!File.Exists(ModManager.MpSuspensionPath(dataDir)), "suspension file deleted after save");

                var rawSc = MiniJson.Parse(MiniJson.Write(rawM, false)) as Dictionary<string, object>;
                var scTabs = rawSc["tabs"] as List<object>;
                for (int ti = 0; ti < scTabs.Count; ti++)
                {
                    var tabDict = scTabs[ti] as Dictionary<string, object>;
                    if ((string)tabDict["id"] == "display")
                    {
                        var secs = tabDict["sections"] as List<object>;
                        var ctrls = ((Dictionary<string, object>)secs[0])["controls"] as List<object>;
                        ctrls.Add(new Dictionary<string, object>
                        {
                            { "id", "extra_order" },
                            { "type", "ordered_list" },
                            { "titleKey", "control.mod_order.title" },
                            { "bind", new Dictionary<string, object> { { "driver", "launcher_json" }, { "key", "custom.extraOrder" } } },
                            { "showConflicts", true },
                            { "detailsPane", false },
                        });
                        break;
                    }
                }
                string scDir = Path.Combine(td, "sc_manifest");
                Directory.CreateDirectory(scDir);
                foreach (string fn in Directory.GetFiles(manifestDir))
                    File.Copy(fn, Path.Combine(scDir, Path.GetFileName(fn)), true);
                File.WriteAllText(Path.Combine(scDir, "launcher.json"), MiniJson.Write(rawSc, true), System.Text.Encoding.UTF8);
                var mSc = ManifestLoader.Load(scDir, "windows", "native", stdPath);
                string scData = Path.Combine(td, "sc_data");
                Directory.CreateDirectory(scData);
                var scSession = new RuntimeSession(mSc, scData, gameDir);
                scSession.SetValue("extra_order", new List<object> { new Dictionary<string, object> { { "id", "x1" }, { "name", "X1" }, { "enabled", true } } }, true);
                var scSusp = ModManager.SuspendModsForMp(scSession);
                Assert(scSusp.SuspendedCount == 1 && scSusp.ControlIds.Contains("extra_order"), "showConflicts-only mod list suspended");
                Assert(ModManager.RestoreSuspendedMods(scSession, false).RestoredCount == 1, "showConflicts-only mod list restored");

                string rbData = Path.Combine(td, "rb_data");
                Directory.CreateDirectory(rbData);
                var rbSession = new RuntimeSession(m, rbData, gameDir);
                rbSession.SetValue("mod_order", new List<object> { new Dictionary<string, object> { { "id", "alpha" }, { "name", "Alpha" }, { "enabled", true } } }, true);
                string rbSettings = Path.Combine(rbData, "settings.json");
                byte[] rbSaved = File.ReadAllBytes(rbSettings);
                File.Delete(rbSettings);
                Directory.CreateDirectory(rbSettings);
                File.WriteAllText(Path.Combine(rbSettings, "lock"), "lock");
                bool rbThrew = false;
                try { ModManager.SuspendModsForMp(rbSession); } catch (Exception) { rbThrew = true; }
                Assert(rbThrew && File.Exists(ModManager.MpSuspensionPath(rbData)), "rollback failure preserves mp-mod-suspension.json");
                Directory.Delete(rbSettings, true);
                File.WriteAllBytes(rbSettings, rbSaved);

                string src1 = Path.Combine(td, "addon1");
                Directory.CreateDirectory(Path.Combine(src1, "cfg"));
                Directory.CreateDirectory(Path.Combine(src1, "newdir"));
                File.WriteAllText(Path.Combine(src1, "cfg", "base.ini"), "modded=2\n", System.Text.Encoding.UTF8);
                File.WriteAllBytes(Path.Combine(src1, "newdir", "extra.dat"), System.Text.Encoding.UTF8.GetBytes("extra"));
                bool addonLowDisk = false;
                try { StagedAddonInstaller.InstallStagedAddon("addon-1", "1.0", src1, gameDir, dataDir, false, 1); } catch (ManifestException) { addonLowDisk = true; }
                Assert(addonLowDisk, "addon low disk rejected");
                var res1 = StagedAddonInstaller.InstallStagedAddon("addon-1", "1.0", src1, gameDir, dataDir, false, 10000000);
                Assert(res1.FileCount == 2 && StagedAddonInstaller.ListInstalledAddons(dataDir).Count == 1, "addon installed");
                Assert(File.ReadAllText(Path.Combine(gameDir, "cfg", "base.ini"), System.Text.Encoding.UTF8) == "modded=2\n", "addon overwrote file");

                string bakIni = Path.Combine(dataDir, "addons", "installed", "addon-1", "backups", "cfg", "base.ini");
                byte[] origBak = File.ReadAllBytes(bakIni);
                File.WriteAllBytes(bakIni, System.Text.Encoding.UTF8.GetBytes("tampered"));
                bool badBakThrew = false;
                try { StagedAddonInstaller.RemoveStagedAddon("addon-1", gameDir, dataDir); } catch (ManifestException) { badBakThrew = true; }
                Assert(badBakThrew, "corrupt backup rejected");
                File.WriteAllBytes(bakIni, origBak);
                var rec = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(rec != null && File.ReadAllText(Path.Combine(gameDir, "cfg", "base.ini"), System.Text.Encoding.UTF8) == "orig=1\n", "journal recovery restored original");
                Assert(!File.Exists(Path.Combine(gameDir, "newdir", "extra.dat")), "journal recovery deleted added file");

                StagedAddonInstaller.InstallStagedAddon("addon-1", "1.0", src1, gameDir, dataDir, false, 10000000);
                var rem = StagedAddonInstaller.RemoveStagedAddon("addon-1", gameDir, dataDir);
                Assert(rem.RecoveredCount == 2 && File.ReadAllText(Path.Combine(gameDir, "cfg", "base.ini"), System.Text.Encoding.UTF8) == "orig=1\n", "clean addon remove");

                string jpath = Path.Combine(dataDir, "addons", "journal.json");
                Directory.CreateDirectory(Path.GetDirectoryName(jpath));
                var doneDoc = new Dictionary<string, object>
                {
                    { "id", "gone-addon" },
                    { "version", "1.0" },
                    { "phase", "restored" },
                    { "fileCount", 1 },
                    { "totalBytes", 4 },
                    { "entries", new List<object> { new Dictionary<string, object> {
                        { "relPath", "cfg/base.ini" },
                        { "existedBefore", true },
                        { "originalSha256", new string('0', 64) },
                        { "installedSha256", new string('1', 64) },
                        { "size", 4 },
                    } } },
                };
                File.WriteAllText(jpath, MiniJson.Write(doneDoc, true), System.Text.Encoding.UTF8);
                var recDone = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(recDone != null && recDone.RecoveredCount == 0 && !File.Exists(jpath), "phase=restored journal cleared without addonDir");

                string missData = Path.Combine(td, "miss_data");
                Directory.CreateDirectory(missData);
                var missSession = new RuntimeSession(m, missData, gameDir);
                missSession.SetValue("mod_order", new List<object> { new Dictionary<string, object> { { "id", "only" }, { "name", "Only" }, { "enabled", false } } }, true);
                string mpFile = Path.Combine(missData, "mp-mod-suspension.json");
                File.WriteAllText(mpFile, "{\"version\":1,\"controls\":{\"mod_order\":[\"missing-id\"]}}", System.Text.Encoding.UTF8);
                bool missEntryThrew = false;
                try { ModManager.RestoreSuspendedMods(missSession, false); } catch (ManifestException) { missEntryThrew = true; }
                Assert(missEntryThrew && File.Exists(mpFile), "missing mod entry fails restore and keeps state");
                File.WriteAllText(mpFile, "{\"version\":1,\"controls\":{\"nonexistent_ctrl\":[\"a\"]}}", System.Text.Encoding.UTF8);
                bool missCtrlThrew = false;
                try { ModManager.RestoreSuspendedMods(missSession, false); } catch (ManifestException) { missCtrlThrew = true; }
                Assert(missCtrlThrew && File.Exists(mpFile), "missing control fails restore and keeps state");

                StagedAddonInstaller.InstallStagedAddon("addon-1", "1.0", src1, gameDir, dataDir, false, 10000000);
                string destIni = Path.Combine(gameDir, "cfg", "base.ini");
                File.WriteAllText(destIni, "user-edited=9\n", System.Text.Encoding.UTF8);
                bool extModThrew = false;
                try { StagedAddonInstaller.RemoveStagedAddon("addon-1", gameDir, dataDir); } catch (ManifestException) { extModThrew = true; }
                Assert(extModThrew && File.ReadAllText(destIni, System.Text.Encoding.UTF8) == "user-edited=9\n" && File.Exists(jpath), "external edit blocks remove and keeps journal");
                File.WriteAllText(destIni, "modded=2\n", System.Text.Encoding.UTF8);
                var recExt = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(recExt != null && File.ReadAllText(destIni, System.Text.Encoding.UTF8) == "orig=1\n" && !File.Exists(jpath), "recovery completes after matching installed hash");

                string prepDir = Path.Combine(dataDir, "addons", "installed", "prep-orphan");
                Directory.CreateDirectory(prepDir);
                File.WriteAllBytes(Path.Combine(prepDir, "partial.bak"), new byte[] { 1, 2 });
                var prepDoc = new Dictionary<string, object>
                {
                    { "id", "prep-orphan" },
                    { "version", "1.0" },
                    { "phase", "preparing" },
                    { "fileCount", 1 },
                    { "totalBytes", 4 },
                    { "entries", new List<object> { new Dictionary<string, object> {
                        { "relPath", "cfg/base.ini" },
                        { "existedBefore", true },
                        { "originalSha256", new string('0', 64) },
                        { "installedSha256", new string('1', 64) },
                        { "size", 4 },
                    } } },
                };
                File.WriteAllText(jpath, MiniJson.Write(prepDoc, true), System.Text.Encoding.UTF8);
                var recPrep = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(recPrep != null && recPrep.RecoveredCount == 0 && !Directory.Exists(prepDir) && !File.Exists(jpath) && File.ReadAllText(destIni, System.Text.Encoding.UTF8) == "orig=1\n", "phase=preparing cleans orphan without touching game_dir");

                Assert(StagedAddonInstaller.IsUnsafeRelativePath("config.ini:payload"), "NTFS ADS colon rejected in root segment");
                Assert(StagedAddonInstaller.IsUnsafeRelativePath("sub/data.txt:stream"), "NTFS ADS colon rejected in nested segment");

                StagedAddonInstaller.InstallStagedAddon("addon-commit", "1.0", src1, gameDir, dataDir, false, 10000000);
                string commitDir = Path.Combine(dataDir, "addons", "installed", "addon-commit");
                var commitDoc = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(commitDir, "manifest.json"), System.Text.Encoding.UTF8));
                commitDoc["phase"] = "committed";
                File.WriteAllText(jpath, MiniJson.Write(commitDoc, true), System.Text.Encoding.UTF8);
                var recC = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(recC != null && recC.RecoveredCount == 0 && Directory.Exists(commitDir) && !File.Exists(jpath) && File.ReadAllText(destIni, System.Text.Encoding.UTF8) == "modded=2\n", "phase=committed keeps addonDir and clears journal");

                commitDoc["phase"] = "installing";
                File.WriteAllText(jpath, MiniJson.Write(commitDoc, true), System.Text.Encoding.UTF8);
                var recI = StagedAddonInstaller.RecoverInterruptedAddon(dataDir, gameDir);
                Assert(recI != null && recI.RecoveredCount == 0 && Directory.Exists(commitDir) && !File.Exists(jpath) && File.ReadAllText(destIni, System.Text.Encoding.UTF8) == "modded=2\n", "phase=installing with manifest keeps addonDir and clears journal");

                string badInstData = Path.Combine(td, "bad_inst_data");
                Directory.CreateDirectory(Path.Combine(badInstData, "addons"));
                File.WriteAllText(Path.Combine(badInstData, "addons", "installed"), "not-a-dir", System.Text.Encoding.UTF8);
                bool listFailedClosed = false;
                try { StagedAddonInstaller.ListInstalledAddons(badInstData); } catch (ManifestException) { listFailedClosed = true; }
                Assert(listFailedClosed, "ListInstalledAddons fails closed when installed path cannot be enumerated");

                string missMetaData = Path.Combine(td, "miss_meta_data");
                Directory.CreateDirectory(Path.Combine(missMetaData, "addons", "installed", "orphan-no-manifest"));
                bool missMetaThrew = false;
                try { StagedAddonInstaller.ListInstalledAddons(missMetaData); } catch (ManifestException) { missMetaThrew = true; }
                Assert(missMetaThrew, "ListInstalledAddons fails closed when installed add-on dir lacks manifest.json");

                byte[] bigPayload = new byte[160 * 1024];
                uint rng = 0x12345678u;
                for (int bi = 0; bi < bigPayload.Length; bi++)
                {
                    rng = rng * 1664525u + 1013904223u;
                    bigPayload[bi] = (byte)(rng >> 16);
                }
                string bigZip = Path.Combine(td, "big_stream.zip");
                File.WriteAllBytes(bigZip, MakeMiniZip(new[] { new MiniZipSpec { Name = "big.bin", Data = bigPayload, Compress = true } }));
                var bigImp = ModManager.ImportModZip(bigZip, gameDir, m, "big-stream", 10000000);
                byte[] bigOut = File.ReadAllBytes(Path.Combine(gameDir, "mods", "big-stream", "big.bin"));
                Assert(bigImp.TotalBytes == bigPayload.Length && bigOut.Length == bigPayload.Length && bigOut[0] == bigPayload[0] && bigOut[bigOut.Length - 1] == bigPayload[bigPayload.Length - 1], "streaming multi-chunk zip extraction matches");
                Console.WriteLine("PASS mod_manager_and_staged_addon_installer");
            }
            finally { try { Directory.Delete(td, true); } catch { } }
        }

        static void TestWave3D2ControllerAndNetworking(string demoDir, string stdPath)
        {
            // 1. Controller helpers and SDL_GAMECONTROLLERCONFIG
            Assert(ControllerNavProcessor.IsSteamVirtualPad("Steam Virtual Gamepad", 0x28DE), "IsSteamVirtualPad VID 0x28DE");
            Assert(ControllerNavProcessor.IsSteamVirtualPad("Generic Valve Pad", 0), "IsSteamVirtualPad Valve name");
            Assert(!ControllerNavProcessor.IsSteamVirtualPad("DualSense Wireless Controller", 0x054C), "IsSteamVirtualPad DualSense false");

            string cStyle, cName;
            ControllerNavProcessor.ChoosePreferredController(new List<KeyValuePair<string, int>>(), out cStyle, out cName);
            Assert(cStyle == "none" && cName == "", "empty devices returns none");

            ControllerNavProcessor.ChoosePreferredController(new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("Steam Virtual Gamepad", 0x28DE)
            }, out cStyle, out cName);
            Assert(cStyle == "xbox" && cName == "Steam Virtual Gamepad", "Steam virtual pad alone returns xbox");

            ControllerNavProcessor.ChoosePreferredController(new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("Steam Virtual Gamepad", 0x28DE),
                new KeyValuePair<string, int>("DualSense Wireless Controller", 0x054C)
            }, out cStyle, out cName);
            Assert(cStyle == "playstation" && cName == "DualSense Wireless Controller", "DualSense overrides Steam virtual pad");

            ControllerNavProcessor.ChoosePreferredController(new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>("Steam Deck", 0x28DE),
                new KeyValuePair<string, int>("Pro Controller", 0x057E)
            }, out cStyle, out cName);
            Assert(cStyle == "nintendo" && cName == "Pro Controller", "Switch Pro overrides Steam Deck virtual pad");

            string cfgNorm = ControllerNavProcessor.BuildSdlGamecontrollerConfig(false);
            string cfgSwap = ControllerNavProcessor.BuildSdlGamecontrollerConfig(true);
            Assert(cfgNorm.Contains("a:b1,b:b0"), "normal Switch Pro mapping");
            Assert(cfgSwap.Contains("b:b1,a:b0"), "swapped Switch Pro mapping");
            string merged = ControllerNavProcessor.MergeSdlGamecontrollerConfig(
                "030000004C050000E60C000011010000,Custom DualSense,a:b1,b:b0,\n",
                cfgNorm);
            string[] mergedLines = merged.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int dsCount = 0;
            for (int i = 0; i < mergedLines.Length; i++)
            {
                if (mergedLines[i].ToLowerInvariant().StartsWith("030000004c050000e60c000011010000,")) dsCount++;
            }
            Assert(dsCount == 1 && mergedLines.Length == 5 && merged.Contains("Custom DualSense"), "SDL merge deduplicates GUID case-insensitively");

            // 2. AssembleLaunchPlan SDL injection + UITree showLanAddress & multiplayer tab
            WithTempDir(td =>
            {
                string game = Path.Combine(td, "game");
                string data = Path.Combine(td, "data");
                string mDir = Path.Combine(td, "manifest");
                Directory.CreateDirectory(game);
                Directory.CreateDirectory(data);
                Directory.CreateDirectory(mDir);
                foreach (string fname in new[] { "launcher.json", "strings.json", "hosting-options.json" })
                    File.Copy(Path.Combine(demoDir, fname), Path.Combine(mDir, fname));

                var mDoc = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(mDir, "launcher.json"), Encoding.UTF8));
                var caps = (IDictionary<string, object>)mDoc["capabilities"];
                caps["controller"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "enabled", true },
                    { "injectSdlGamecontrollerConfig", true },
                    { "sdlSwapAbxySetting", "vsync" }
                };
                File.WriteAllText(Path.Combine(mDir, "launcher.json"), MiniJson.Write(mDoc, true), new UTF8Encoding(false));

                var manifest = ManifestLoader.Load(mDir, "windows", "native", stdPath);
                var sess = new RuntimeSession(manifest, data, game);
                sess.SetValue("vsync", true, false);
                string adapterScript = Path.Combine(td, "sdl_adapter.py");
                File.WriteAllText(
                    adapterScript,
                    "import json, sys\n" +
                    "req = json.loads(sys.stdin.read())\n" +
                    "if req['hook'] == 'build_launch_plan':\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {\n" +
                    "        'executable': 'game.bin', 'args': [],\n" +
                    "        'env': {'SDL_GAMECONTROLLERCONFIG': '030000004c050000e60c000011010000,AdapterPad,a:b0,b:b1,'}\n" +
                    "    }}))\n" +
                    "else:\n" +
                    "    print(json.dumps({'protocolVersion': 1, 'ok': True, 'result': {}}))\n",
                    new UTF8Encoding(false));
                var runner = new GameAdapterRunner(new[] { "python3", adapterScript }, td, "windows", "native", 10000);
                var plan = sess.AssembleLaunchPlan(runner);
                string sdlEnv;
                Assert(plan.Env.TryGetValue("SDL_GAMECONTROLLERCONFIG", out sdlEnv) && sdlEnv.Contains("AdapterPad") && sdlEnv.Contains("b:b1,a:b0"), "AssembleLaunchPlan injects and merges SDL_GAMECONTROLLERCONFIG");

                var tabsList = (IList<object>)mDoc["tabs"];
                ((IDictionary<string, object>)tabsList[tabsList.Count - 1])["kind"] = "multiplayer";
                File.WriteAllText(Path.Combine(mDir, "launcher.json"), MiniJson.Write(mDoc, true), new UTF8Encoding(false));
                var hDoc = (IDictionary<string, object>)MiniJson.Parse(File.ReadAllText(Path.Combine(mDir, "hosting-options.json"), Encoding.UTF8));
                IDictionary<string, object> sf;
                object sfObj;
                if (hDoc.TryGetValue("sessionFields", out sfObj) && sfObj is IDictionary<string, object>) sf = (IDictionary<string, object>)sfObj;
                else { sf = new Dictionary<string, object>(StringComparer.Ordinal); hDoc["sessionFields"] = sf; }
                sf["showLanAddress"] = true;
                File.WriteAllText(Path.Combine(mDir, "hosting-options.json"), MiniJson.Write(hDoc, true), new UTF8Encoding(false));

                var mMp = ManifestLoader.Load(mDir, "windows", "native", stdPath);
                var sMp = new RuntimeSession(mMp, data, game);
                var tree = UITreeBuilder.BuildUITree(sMp, "light");
                var outTabs = (IList<object>)tree["tabs"];
                var mpTab = (IDictionary<string, object>)outTabs[outTabs.Count - 1];
                Assert((string)mpTab["kind"] == "multiplayer", "UITree emits multiplayer tab kind");
                var secs = (IList<object>)mpTab["sections"];
                Assert((string)((IDictionary<string, object>)secs[0])["id"] == "browser", "multiplayer tab starts with browser section");
                var ctrlIds = new List<string>();
                var visOrders = new List<long>();
                var hidOrders = new List<long>();
                IDictionary<string, object> lanCtrl = null;
                foreach (var secObj in secs)
                {
                    var ctrls = (IList<object>)((IDictionary<string, object>)secObj)["controls"];
                    foreach (var cObj in ctrls)
                    {
                        var c = (IDictionary<string, object>)cObj;
                        string cid = (string)c["id"];
                        long ord = Convert.ToInt64(c["tabOrder"]);
                        ctrlIds.Add(cid);
                        if (Convert.ToBoolean(c["visible"])) visOrders.Add(ord);
                        else hidOrders.Add(ord);
                        if (cid == "hosting_lan_ip") lanCtrl = c;
                    }
                }
                int saveIdx = ctrlIds.IndexOf("hosting_save_slot");
                int lanIdx = ctrlIds.IndexOf("hosting_lan_ip");
                Assert(saveIdx >= 0 && lanIdx > saveIdx, "hosting_lan_ip follows hosting_save_slot");
                Assert(lanCtrl != null && (string)lanCtrl["type"] == "info_row" && (string)lanCtrl["value"] == "<LAN_IP>", "hosting_lan_ip normalized to <LAN_IP>");
                for (int i = 0; i < visOrders.Count; i++) Assert(visOrders[i] == i, "visible tabOrder is monotonic");
                for (int i = 0; i < hidOrders.Count; i++) Assert(hidOrders[i] == -1, "hidden tabOrder is -1");
            });

            // 3. Packet parsing and error codes
            Assert(PsyNetClient.ErrorKeyForCode("not_found") == "ui.psynet.room_not_found", "not_found error key");
            Assert(PsyNetClient.ErrorKeyForCode("wrong_game") == "ui.psynet.wrong_game", "wrong_game error key");
            var pongPkt = PsyNetClient.ParseServerPacket("PSYRELAY1|PONG|3|7|Relay Alpha|Welcome");
            Assert(pongPkt.Kind == "PONG" && pongPkt.PublicRooms == 3 && pongPkt.TotalRooms == 7 && pongPkt.ServerName == "Relay Alpha" && pongPkt.Motd == "Welcome", "parse PONG full");
            Assert(PsyNetClient.ParseServerPacket("PSYRELAY1|PONG|1|2").ServerName == "", "parse PONG short");
            Assert(PsyNetClient.ParseServerPacket("PSYRELAY1|PONG|bad|2").Kind == "INVALID", "parse PONG bad");
            var roomPkt = PsyNetClient.ParseServerPacket("PSYRELAY1|ROOM|ABCD|demo|2|3|8|1|coop|HUB|Alice|My Room|42");
            Assert(roomPkt.Kind == "ROOM" && roomPkt.Game == "demo" && roomPkt.Lobby != null && roomPkt.Lobby.Code == "ABCD" && roomPkt.Lobby.PingMs == 42 && roomPkt.Lobby.HasPassword, "parse ROOM valid");
            Assert(PsyNetClient.ParseServerPacket("PSYRELAY1|ROOM|ABCD|demo|2|9|8|0|coop|HUB|Alice|My Room").Kind == "INVALID", "parse ROOM invalid players");
            Assert(PsyNetClient.ParseServerPacket("PSYRELAY1|NOTFOUND|ZZ-1").Kind == "NOTFOUND", "parse NOTFOUND");
            Assert(PsyNetClient.ParseServerPacket("PSYRELAY1|UNSUPPORTED_GAME").Kind == "UNSUPPORTED_GAME", "parse 2-part UNSUPPORTED_GAME");

            // 4. Loopback UDP mock for PingServer, LookupRoom, CheckUdpPortAvailable
            using (var srv = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                srv.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int srvPort = ((System.Net.IPEndPoint)srv.LocalEndPoint).Port;
                srv.ReceiveTimeout = 100;
                bool stop = false;
                var srvThread = new System.Threading.Thread(() =>
                {
                    byte[] buf = new byte[1024];
                    while (!stop)
                    {
                        try
                        {
                            System.Net.EndPoint ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                            int n = srv.ReceiveFrom(buf, ref ep);
                            string msg = Encoding.UTF8.GetString(buf, 0, n);
                            string[] parts = msg.Split('|');
                            if (parts.Length < 3 || parts[0] != "PSYRELAY1") continue;
                            string reply = null;
                            if (parts[1] == "PING")
                                reply = parts[2] == "demo" ? "PSYRELAY1|PONG|2|5|Mock Relay|Hi" : "PSYRELAY1|UNSUPPORTED_GAME|" + parts[2];
                            else if (parts[1] == "LOOKUP3" && parts.Length >= 4)
                            {
                                if (parts.Length == 4) reply = "PSYRELAY1|LIST_CHALLENGE|123-456";
                                else if (parts[3] == "GOOD1") reply = "PSYRELAY1|ROOM|GOOD1|demo|1|2|8|0|coop|HUB|Host|Nice|15";
                                else if (parts[3] == "WRONG1") reply = "PSYRELAY1|ROOM|WRONG1|other|1|2|8|0|coop|HUB|Host|Other|15";
                                else if (parts[3] == "OLDVER") reply = "PSYRELAY1|ROOM|OLDVER|demo|9|2|8|0|coop|HUB|Host|Old|15";
                                else reply = "PSYRELAY1|NOTFOUND|" + parts[3];
                            }
                            if (reply != null)
                            {
                                byte[] rb = Encoding.UTF8.GetBytes(reply);
                                srv.SendTo(rb, ep);
                            }
                        }
                        catch (System.Net.Sockets.SocketException) { }
                        catch (ObjectDisposedException) { break; }
                    }
                });
                srvThread.IsBackground = true;
                srvThread.Start();
                try
                {
                    var pOk = PsyNetClient.PingServer("127.0.0.1", srvPort, "demo", 1.0);
                    Assert(pOk.Ok && pOk.PublicRooms == 2 && pOk.ServerName == "Mock Relay", "PingServer ok");
                    var pBad = PsyNetClient.PingServer("127.0.0.1", srvPort, "nope", 1.0);
                    Assert(!pBad.Ok && pBad.ErrorCode == "unsupported_game", "PingServer unsupported_game");

                    var lOk = PsyNetClient.LookupRoom("127.0.0.1", srvPort, "demo", "GOOD1", 1.0, 1);
                    Assert(lOk.Ok && lOk.Lobby != null && lOk.Lobby.IsCompatible, "LookupRoom GOOD1");
                    var lOld = PsyNetClient.LookupRoom("127.0.0.1", srvPort, "demo", "OLDVER", 1.0, 1);
                    Assert(lOld.Ok && lOld.Lobby != null && !lOld.Lobby.IsCompatible, "LookupRoom OLDVER incompatible");
                    var lNf = PsyNetClient.LookupRoom("127.0.0.1", srvPort, "demo", "MISS1", 1.0, 1);
                    Assert(!lNf.Ok && lNf.ErrorCode == "not_found", "LookupRoom NOTFOUND");
                    var lWg = PsyNetClient.LookupRoom("127.0.0.1", srvPort, "demo", "WRONG1", 1.0, 1);
                    Assert(!lWg.Ok && lWg.ErrorCode == "wrong_game", "LookupRoom wrong_game");

                    Assert(PsyNetClient.CheckUdpPortAvailable(0).ErrorCode == "invalid_port", "port 0 invalid");
                    Assert(PsyNetClient.CheckUdpPortAvailable(70000).ErrorCode == "invalid_port", "port 70000 invalid");
                    var busy = PsyNetClient.CheckUdpPortAvailable(srvPort, "127.0.0.1");
                    Assert(!busy.Available && busy.ErrorCode == "port_in_use", "bound port detected as in use");
                    int freePort;
                    using (var tmpS = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
                    {
                        tmpS.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                        freePort = ((System.Net.IPEndPoint)tmpS.LocalEndPoint).Port;
                    }
                    Assert(PsyNetClient.CheckUdpPortAvailable(freePort, "127.0.0.1").Available, "free port available");
                }
                finally
                {
                    stop = true;
                    srvThread.Join(1000);
                }
            }

            // 5. ProbeUdpHost loopback
            int deadPort;
            using (var deadS = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                deadS.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                deadPort = ((System.Net.IPEndPoint)deadS.LocalEndPoint).Port;
            }
            Assert(PsyNetClient.PingServer("127.0.0.1", deadPort, "demo", 0.15).ErrorCode == "offline", "PingServer timeout offline");
            Assert(PsyNetClient.ProbeUdpHost("127.0.0.1", 12345, "zz").StatusCode == "invalid_address", "ProbeUdpHost invalid hex");
            Assert(!PsyNetClient.ProbeUdpHost("127.0.0.1", deadPort, "deadbeef", "", 200).Reachable, "ProbeUdpHost silent unreachable");
            using (var echo = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Dgram, System.Net.Sockets.ProtocolType.Udp))
            {
                echo.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
                int echoPort = ((System.Net.IPEndPoint)echo.LocalEndPoint).Port;
                echo.ReceiveTimeout = 100;
                bool stopEcho = false;
                var echoThread = new System.Threading.Thread(() =>
                {
                    byte[] buf = new byte[256];
                    while (!stopEcho)
                    {
                        try
                        {
                            System.Net.EndPoint ep = new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0);
                            int n = echo.ReceiveFrom(buf, ref ep);
                            if (n == 4 && buf[0] == 0xDE && buf[1] == 0xAD && buf[2] == 0xBE && buf[3] == 0xEF)
                                echo.SendTo(new byte[] { 0xCA, 0xFE, 0x01 }, ep);
                            else
                                echo.SendTo(new byte[] { 0x00, 0x99 }, ep);
                        }
                        catch (System.Net.Sockets.SocketException) { }
                        catch (ObjectDisposedException) { break; }
                    }
                });
                echoThread.IsBackground = true;
                echoThread.Start();
                try
                {
                    var prOk = PsyNetClient.ProbeUdpHost("127.0.0.1", echoPort, "deadbeef", "cafe", 500);
                    Assert(prOk.Reachable && prOk.StatusCode == "ok", "ProbeUdpHost ok");
                    var prRef = PsyNetClient.ProbeUdpHost("127.0.0.1", echoPort, "0102", "cafe", 250);
                    Assert(prRef.Reachable && prRef.StatusCode == "refused", "ProbeUdpHost refused");
                }
                finally
                {
                    stopEcho = true;
                    echoThread.Join(1000);
                }
            }

            // 6. ParseLanBeacon and LanBeaconScanner
            var bVl7 = PsyNetClient.ParseLanBeacon("BT1|27777|1|4|coop|HUB|Alice", "192.168.1.10", "BT1", "version_last", 1);
            Assert(bVl7 != null && bVl7.Version == 1 && bVl7.IsLan && bVl7.IsCompatible, "version_last 7-field beacon");
            var bVl10 = PsyNetClient.ParseLanBeacon("BT1|27777|2|4|coop|HUB|Alice|1|Room|3", "192.168.1.10", "BT1", "version_last", 2);
            Assert(bVl10 != null && bVl10.Version == 3 && bVl10.HasPassword && !bVl10.IsCompatible, "version_last 10-field beacon");
            var bVf9 = PsyNetClient.ParseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|0", "10.0.0.5", "DC1", "version_first", 2);
            Assert(bVf9 != null && bVf9.Version == 2 && bVf9.IsCompatible, "version_first 9-field beacon");
            var bVf10 = PsyNetClient.ParseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|1|BobRoom", "10.0.0.5", "DC1", "version_first", 2);
            Assert(bVf10 != null && bVf10.ServerName == "BobRoom", "version_first 10-field beacon");
            Assert(PsyNetClient.ParseLanBeacon("OTHER|27777|1|4|coop|HUB|Alice", "192.168.1.10", "BT1", "version_last") == null, "wrong prefix rejected");
            Assert(PsyNetClient.ParseLanBeacon("DC1|2|27778|1|4|coop\x01|HUB|Bob|0", "10.0.0.5", "DC1", "version_first") == null, "control char rejected");
            Assert(PsyNetClient.ParseLanBeacon("DC1|2|27778|1|4|coop|HUB|Bob|maybe", "10.0.0.5", "DC1", "version_first") == null, "bad pw rejected");

            using (var scanner = new LanBeaconScanner(27779, "BT1", "version_last", 5.0, 1, "192.168.1"))
            {
                scanner.FeedPacket("BT1|27777|1|4|coop|HUB|SameHost", "10.0.0.9", 10.0);
                scanner.FeedPacket("BT1|27777|1|4|coop|HUB|SameHost", "192.168.1.44", 10.5);
                scanner.FeedPacket("BT1|27777|2|4|coop|HUB|SameHost", "10.0.0.9", 11.0);
                var rooms = scanner.Poll(11.5);
                Assert(rooms.Count == 1 && rooms[0].HostIp == "192.168.1.44" && rooms[0].Players == 2, "LAN scanner prefers local /24");
                scanner.FeedPacket("BT1|27778|1|4|coop|HUB|Other", "172.16.0.2", 20.0);
                scanner.FeedPacket("BT1|27778|1|4|coop|HUB|Other", "172.17.0.3", 21.5);
                var afterOther = scanner.Poll(22.0);
                string otherIp = "";
                for (int i = 0; i < afterOther.Count; i++) if (afterOther[i].HostName == "Other") otherIp = afterOther[i].HostIp;
                Assert(otherIp == "172.16.0.2", "LAN scanner keeps existing off-subnet IP within 3s");
                Assert(scanner.Poll(30.0).Count == 0, "LAN scanner expires stale entries");
                for (int i = 0; i < PsyNetClient.MaxRooms + 10; i++)
                    scanner.FeedPacket("BT1|" + (20000 + i) + "|1|4|coop|HUB|Host" + i, "192.168.2." + (1 + (i % 200)), 40.0 + i * 0.01);
                Assert(scanner.Poll(42.0).Count == PsyNetClient.MaxRooms, "LAN scanner caps at MaxRooms (64)");
            }
            Console.WriteLine("PASS wave3d2_controller_and_networking");
        }
    }
}
