// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Psylaunch;
using Psylaunch.Shell;

namespace Psylaunch.ShellTests
{
    static class ShellTestRunner
    {
        static void Assert(bool cond, string msg)
        {
            if (!cond) throw new InvalidOperationException("ASSERT FAILED: " + msg);
        }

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
            return Directory.GetCurrentDirectory();
        }

        static bool PumpUntil(Func<bool> cond, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                if (cond()) return true;
                Thread.Sleep(15);
            }
            Application.DoEvents();
            return cond();
        }

        static int RunStubAdapter(string mode, string extraArg, string gateFile)
        {
            Console.In.ReadToEnd();
            var progress = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "protocolVersion", 1 },
                { "event", "progress" },
                { "fraction", 0.25 },
                { "message", "" },
                { "step", "Working" }
            };
            Console.Out.WriteLine(MiniJson.Write(progress, false));
            Console.Out.Flush();

            var sw = Stopwatch.StartNew();
            while (!File.Exists(gateFile) && sw.ElapsedMilliseconds < 5000)
            {
                Thread.Sleep(20);
            }

            if (string.Equals(mode, "valid", StringComparison.Ordinal))
            {
                var done = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "protocolVersion", 1 },
                    { "event", "done" },
                    { "ok", true },
                    {
                        "result",
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "gameDir", extraArg },
                            { "message", "Install finished cleanly." },
                            { "refreshSettings", true }
                        }
                    }
                };
                Console.Out.WriteLine(MiniJson.Write(done, false));
                Console.Out.Flush();
            }
            else if (string.Equals(mode, "invalid_dir", StringComparison.Ordinal))
            {
                var done = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "protocolVersion", 1 },
                    { "event", "done" },
                    { "ok", true },
                    {
                        "result",
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "gameDir", extraArg },
                            { "message", "Done" }
                        }
                    }
                };
                Console.Out.WriteLine(MiniJson.Write(done, false));
                Console.Out.Flush();
            }
            else
            {
                Console.Error.WriteLine("stderr leak " + extraArg);
                Console.Error.Flush();
                var done = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "protocolVersion", 1 },
                    { "event", "done" },
                    { "ok", false },
                    {
                        "error",
                        new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "code", "install_failed" },
                            { "message", "Disk error with " + extraArg }
                        }
                    }
                };
                Console.Out.WriteLine(MiniJson.Write(done, false));
                Console.Out.Flush();
            }
            return 0;
        }

        static void RunPrepDialogTests(string root)
        {
            string selfExe = Process.GetCurrentProcess().MainModule.FileName;
            string demoDir = Path.Combine(root, "demo-game");
            string stdPath = Path.Combine(root, "core", "std_controls.json");
            var manifest = ManifestLoader.Load(demoDir, "windows", "native", stdPath);
            var ui = manifest.UiStrings;

            string td = Path.Combine(Path.GetTempPath(), "psylaunch-shelltests-" + Guid.NewGuid().ToString("N"));
            try
            {
                string dataDir = Path.Combine(td, "data");
                string initGameDir = Path.Combine(td, "init_game");
                string validGameDir = Path.Combine(td, "valid_game");
                string invalidGameDir = Path.Combine(td, "invalid_game");
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(initGameDir);
                Directory.CreateDirectory(validGameDir);
                Directory.CreateDirectory(invalidGameDir);
                File.WriteAllBytes(Path.Combine(validGameDir, "skyline_data.pak"), new byte[] { 1 });

                var session = new RuntimeSession(manifest, dataDir, initGameDir);

                // Case 1: supportsCancel=false, supportsHide=false, valid gameDir + completion message
                string gate1 = Path.Combine(td, "gate1");
                var coord1 = new PreparationCoordinator(dataDir, initGameDir, null, null, false);
                var runner1 = new GameAdapterRunner(new[] { selfExe, "--stub-adapter", "valid", validGameDir, gate1 }, td, "windows", "native", 10000);
                var dlg1 = new PrepProgressDialog(
                    coord1,
                    runner1,
                    dataDir,
                    session.AllSettingsSnapshot(false),
                    session.CollectSecretValues(),
                    ui,
                    s => { },
                    manifest,
                    false,
                    false,
                    comp =>
                    {
                        if (!string.IsNullOrEmpty(comp.ValidatedGameDir))
                            session.SetGameDir(comp.ValidatedGameDir);
                    });
                try
                {
                    dlg1.Show();
                    Assert(PumpUntil(() => dlg1.StepText == "Working", 5000), "Case 1 did not reach Working step");
                    Assert(!dlg1.IsFinished, "Case 1 should still be running");
                    Assert(!dlg1.CancelButtonEnabled, "Case 1 cancel button should be disabled while running");
                    Assert(!dlg1.HideButtonVisible, "Case 1 hide button should be hidden");
                    Assert(dlg1.MessageText == ui["ui.prep.cannot_cancel"], "Case 1 should show cannot_cancel message");

                    dlg1.Close();
                    PumpUntil(() => false, 100);
                    Assert(!dlg1.IsDisposed && dlg1.Visible && !dlg1.IsFinished, "Case 1 UserClosing must be blocked while running");
                    dlg1.TriggerCancelOrClose();
                    Assert(!dlg1.IsFinished, "Case 1 TriggerCancelOrClose must be a no-op while running");

                    File.WriteAllText(gate1, "go", Encoding.UTF8);
                    Assert(PumpUntil(() => dlg1.IsFinished, 5000), "Case 1 did not finish");
                    Assert(string.Equals(Path.GetFullPath(session.GameDir), Path.GetFullPath(validGameDir), StringComparison.OrdinalIgnoreCase), "Case 1 should auto-select valid gameDir");
                    Assert(dlg1.StepText == ui["ui.prep.complete"], "Case 1 should show complete title");
                    Assert(dlg1.MessageText == "Install finished cleanly.", "Case 1 should show adapter completion message");
                    Assert(dlg1.CancelButtonEnabled, "Case 1 Close button should be enabled after completion");
                    Assert(dlg1.CancelButtonText == ui["ui.prep.close"], "Case 1 button text should switch to Close");
                    dlg1.TriggerCancelOrClose();
                    Assert(PumpUntil(() => dlg1.IsDisposed, 2000), "Case 1 dialog should dispose on Close");
                }
                finally
                {
                    if (!dlg1.IsDisposed) dlg1.Dispose();
                }
                Console.WriteLine("PASS shell_prep_valid_nocancel");

                // Case 2: invalid gameDir leaves RuntimeSession.GameDir unchanged and shows ui.prep.invalid_game_dir
                string prevGameDir = Path.GetFullPath(session.GameDir);
                string gate2 = Path.Combine(td, "gate2");
                File.WriteAllText(gate2, "go", Encoding.UTF8);
                var coord2 = new PreparationCoordinator(dataDir, session.GameDir, null, null, false);
                var runner2 = new GameAdapterRunner(new[] { selfExe, "--stub-adapter", "invalid_dir", invalidGameDir, gate2 }, td, "windows", "native", 10000);
                var dlg2 = new PrepProgressDialog(
                    coord2,
                    runner2,
                    dataDir,
                    session.AllSettingsSnapshot(false),
                    session.CollectSecretValues(),
                    ui,
                    s => { },
                    manifest,
                    false,
                    false,
                    comp =>
                    {
                        if (!string.IsNullOrEmpty(comp.ValidatedGameDir))
                            session.SetGameDir(comp.ValidatedGameDir);
                    });
                try
                {
                    dlg2.Show();
                    Assert(PumpUntil(() => dlg2.IsFinished, 5000), "Case 2 did not finish");
                    Assert(string.Equals(Path.GetFullPath(session.GameDir), prevGameDir, StringComparison.OrdinalIgnoreCase), "Case 2 must leave GameDir unchanged");
                    Assert(dlg2.LastCompletion != null && dlg2.LastCompletion.InvalidGameDir, "Case 2 should flag InvalidGameDir");
                    Assert(dlg2.MessageText == ui["ui.prep.invalid_game_dir"], "Case 2 should display invalid_game_dir");
                    Assert(dlg2.CancelButtonEnabled, "Case 2 Close button should be enabled");
                    dlg2.TriggerCancelOrClose();
                    Assert(PumpUntil(() => dlg2.IsDisposed, 2000), "Case 2 dialog should dispose on Close");
                }
                finally
                {
                    if (!dlg2.IsDisposed) dlg2.Dispose();
                }
                Console.WriteLine("PASS shell_prep_invalid_game_dir");

                // Case 3: failure with secret and supportsCancel=false exposes redacted Export Failure Log and enables Close
                string secret = "TOP_SECRET_PREP_TOKEN_99";
                string gate3 = Path.Combine(td, "gate3");
                File.WriteAllText(gate3, "go", Encoding.UTF8);
                var coord3 = new PreparationCoordinator(dataDir, session.GameDir, null, null, false);
                var runner3 = new GameAdapterRunner(new[] { selfExe, "--stub-adapter", "fail", secret, gate3 }, td, "windows", "native", 10000);
                var dlg3 = new PrepProgressDialog(
                    coord3,
                    runner3,
                    dataDir,
                    session.AllSettingsSnapshot(false),
                    new List<string> { secret },
                    ui,
                    s => { },
                    manifest,
                    false,
                    false,
                    null);
                try
                {
                    dlg3.Show();
                    Assert(PumpUntil(() => dlg3.IsFinished, 5000), "Case 3 did not finish");
                    Assert(dlg3.StepText == ui["ui.prep.failed"], "Case 3 should show failed step");
                    Assert(dlg3.ExportButtonVisible, "Case 3 Export Failure Log should be visible");
                    Assert(!dlg3.HideButtonVisible, "Case 3 Hide button should stay hidden");
                    Assert(dlg3.CancelButtonEnabled, "Case 3 Close button should be enabled");
                    dlg3.TriggerExportFailureLog();
                    string logPath = Path.Combine(dataDir, "prepare-failure.log");
                    Assert(File.Exists(logPath), "Case 3 should write prepare-failure.log");
                    string logText = File.ReadAllText(logPath, Encoding.UTF8);
                    Assert(!logText.Contains(secret), "Case 3 failure log must redact secret");
                    dlg3.TriggerCancelOrClose();
                    Assert(PumpUntil(() => dlg3.IsDisposed, 2000), "Case 3 dialog should dispose on Close");
                }
                finally
                {
                    if (!dlg3.IsDisposed) dlg3.Dispose();
                }
                Console.WriteLine("PASS shell_prep_failure_export_redacted");
            }
            finally
            {
                try { Directory.Delete(td, true); } catch { }
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
            if (args != null && args.Length >= 4 && args[0] == "--stub-adapter")
            {
                return RunStubAdapter(args[1], args[2], args[3]);
            }
            try
            {
                RunPrepDialogTests(FindRepoRoot());
                Console.WriteLine("ALL WINDOWS SHELL TESTS PASSED");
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
