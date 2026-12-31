// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.IO;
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

                string slow = Path.Combine(td, "slow_adapter.py");
                File.WriteAllText(slow, "import time\ntime.sleep(5)\n", Encoding.UTF8);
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
            });
            Console.WriteLine("PASS adapter_and_safe_paths");
        }

        static int Main()
        {
            string root = FindRepoRoot();
            string demoDir = Path.Combine(root, "demo-game");
            string stdPath = Path.Combine(root, "core", "std_controls.json");
            try
            {
                TestMigrations(root, demoDir, stdPath);
                TestIniDriver(root);
                TestSettingsSearch(root, demoDir, stdPath);
                TestVisibilityDefaultsAndLaunchPlan(root, demoDir, stdPath);
                TestAdapterAndSafePaths(demoDir, stdPath);
                Console.WriteLine("ALL C# CORE GOLDEN TESTS PASSED");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}
