// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Psylaunch.Shell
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
            return Directory.GetCurrentDirectory();
        }

        static Dictionary<string, object> InviteToPayload(PsyNetInvite inv)
        {
            if (inv == null) return null;
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "scheme", inv.Scheme ?? "" },
                { "server", inv.Server ?? "" },
                { "code", inv.Code ?? "" },
                { "fingerprint", inv.Fingerprint ?? "" },
            };
        }

        static bool WriteHeadlessSessionIfNeeded(RuntimeSession session, string launchMode, IDictionary<string, object> invite, bool isDemo = false)
        {
            if (isDemo) return false;
            var doc = session.BuildLaunchSessionPayload(launchMode, invite);
            if (doc == null) return false;
            PsyNetFiles.WriteSession(session.DataDir, doc);
            return true;
        }

        static int RunHeadlessPlay(
            RuntimeSession session,
            GameAdapterRunner runner,
            bool dryRun,
            string planOut,
            Action onLaunched = null,
            string launchMode = "default",
            IDictionary<string, object> invite = null,
            bool isDemo = false,
            LauncherLogger logger = null)
        {
            FileStream playLock = null;
            bool wroteSession = false;
            bool suspendedMods = false;
            try
            {
                if (!dryRun)
                {
                    playLock = RunningGameTracker.TryAcquirePlayInstanceLock(session.DataDir);
                    if (playLock == null || RunningGameTracker.IsGameRunningExternally(session.DataDir, session.GameDir, session.Manifest, runner, isDemo))
                    {
                        if (logger != null) logger.Info("launcher.play.already_running");
                        Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.launch.already_running"));
                        return 0;
                    }
                    try
                    {
                        var rec = StagedAddonInstaller.RecoverInterruptedAddon(session.DataDir, session.GameDir);
                        if (rec != null)
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.addons.staged_recovered", new KeyValuePair<string, string>("id", rec.Id), new KeyValuePair<string, string>("count", rec.RecoveredCount.ToString(CultureInfo.InvariantCulture))));
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                    try
                    {
                        var rest = ModManager.RestoreSuspendedMods(session, false);
                        if (rest.RestoredCount > 0)
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.mods.mp_restored", new KeyValuePair<string, string>("count", rest.RestoredCount.ToString(CultureInfo.InvariantCulture))));
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                    if (runner != null && PreparationCoordinator.NeedsPreLaunchPrepare(session.Manifest, session.DataDir, session.GameDir))
                    {
                        Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.launch.rebuilding"));
                        var coord = new PreparationCoordinator(session.DataDir, session.GameDir);
                        var prepPayload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "reason", "pre_launch" },
                            { "launchMode", launchMode },
                        };
                        var prep = coord.Run(runner, session.AllSettingsSnapshot(false), prepPayload, session.CollectSecretValues());
                        if (!prep.Ok)
                        {
                            Console.Error.WriteLine(!string.IsNullOrEmpty(prep.ErrorMessage) ? prep.ErrorMessage : ManifestLoader.UiText(session.Manifest.UiStrings, "ui.prep.failed"));
                            return 1;
                        }
                        PreparationCoordinator.RecordPreLaunchStamp(session.Manifest, session.DataDir, session.GameDir);
                        object refObj;
                        if (prep.Result != null && prep.Result.TryGetValue("refreshSettings", out refObj) && refObj is bool && (bool)refObj)
                            session.ReloadAllStores();
                    }
                    if (ModManager.IsMultiplayerLaunchMode(launchMode))
                    {
                        var susp = ModManager.SuspendModsForMp(session);
                        if (susp.SuspendedCount > 0)
                        {
                            suspendedMods = true;
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.mods.mp_suspended"));
                        }
                    }
                }

                var plan = session.AssembleLaunchPlan(runner, launchMode, invite);
                var argsObj = new List<object>();
                foreach (var a in plan.Args) argsObj.Add(a);
                var envObj = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in plan.Env) envObj[kv.Key] = kv.Value;
                var warnObj = new List<object>();
                foreach (var w in plan.PreflightWarnings) warnObj.Add(w);
                var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "executable", plan.Executable },
                    { "args", argsObj },
                    { "cwd", plan.Cwd },
                    { "env", envObj },
                    { "preflightWarnings", warnObj },
                };
                if (plan.UnsetEnv != null && plan.UnsetEnv.Count > 0)
                {
                    var unsetList = new List<object>();
                    foreach (var u in plan.UnsetEnv) unsetList.Add(u);
                    payload["unsetEnv"] = unsetList;
                }
                if (plan.Gamescope != null)
                    payload["gamescope"] = plan.Gamescope;
                if (!string.IsNullOrEmpty(planOut))
                    AtomicFiles.WriteText(planOut, MiniJson.Write(payload, true));
                if (dryRun) return 0;

                foreach (var warning in plan.PreflightWarnings)
                    Console.Error.WriteLine("Warning: " + warning);

                string exe = GameAdapterRunner.ResolveLaunchExecutable(plan.Executable, plan.Cwd);
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                {
                    Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.launch.exe_not_found", new KeyValuePair<string, string>("executable", plan.Executable)));
                    return 1;
                }
                var psi = new ProcessStartInfo(exe)
                {
                    WorkingDirectory = plan.Cwd,
                    UseShellExecute = false,
                    Arguments = GameAdapterRunner.JoinQuotedArgs(plan.Args),
                };
                if (plan.UnsetEnv != null)
                {
                    foreach (var key in plan.UnsetEnv)
                        if (psi.EnvironmentVariables.ContainsKey(key)) psi.EnvironmentVariables.Remove(key);
                }
                foreach (var kv in plan.Env) psi.EnvironmentVariables[kv.Key] = kv.Value;
                if (!plan.Env.ContainsKey("PSYLAUNCH_DATA_DIR"))
                    psi.EnvironmentVariables["PSYLAUNCH_DATA_DIR"] = session.DataDir;
                if (!plan.Env.ContainsKey("PSYNET_SESSION_PATH"))
                    psi.EnvironmentVariables["PSYNET_SESSION_PATH"] = Path.Combine(session.DataDir, PsyNetFiles.SessionFilename);
                if (!plan.Env.ContainsKey("PSYNET_STATUS_PATH"))
                    psi.EnvironmentVariables["PSYNET_STATUS_PATH"] = Path.Combine(session.DataDir, PsyNetFiles.StatusFilename);
                foreach (var kv in plan.SecretEnv) psi.EnvironmentVariables[kv.Key] = kv.Value;
                wroteSession = WriteHeadlessSessionIfNeeded(session, launchMode, invite, isDemo);
                var sw = Stopwatch.StartNew();
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return 1;
                    RunningGameTracker.RecordGameStarted(session.DataDir, proc.Id, exe);
                    if (onLaunched != null) onLaunched();
                    if (runner != null)
                    {
                        var lPayload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "pid", (long)proc.Id },
                            { "launchMode", launchMode },
                            { "executable", exe },
                        };
                        runner.InvokeOptional("on_game_launched", session.GameDir, session.DataDir, session.AllSettingsSnapshot(false), lPayload, session.CollectSecretValues(), null);
                    }
                    proc.WaitForExit();
                    RunningGameTracker.ClearGameRecord(session.DataDir, proc.Id);
                    int exitCode = proc.ExitCode;
                    long durationMs = sw.ElapsedMilliseconds;
                    bool suppress = false;
                    string failureMsg = "";
                    if (runner != null)
                    {
                        var ePayload = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "pid", (long)proc.Id },
                            { "exitCode", (long)exitCode },
                            { "launchMode", launchMode },
                            { "durationMs", durationMs },
                        };
                        var exitRes = runner.InvokeOptional("on_game_exited", session.GameDir, session.DataDir, session.AllSettingsSnapshot(false), ePayload, session.CollectSecretValues(), null);
                        if (exitRes != null && exitRes.Ok && exitRes.Result != null)
                        {
                            object supObj, fmObj;
                            if (exitRes.Result.TryGetValue("suppressExitWarning", out supObj) && supObj is bool)
                                suppress = (bool)supObj;
                            if (exitRes.Result.TryGetValue("failureMessage", out fmObj) && fmObj is string)
                                failureMsg = ((string)fmObj).Trim();
                        }
                    }
                    if (!suppress)
                    {
                        if (failureMsg.Length > 0)
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.launch.exited_failed", new KeyValuePair<string, string>("reason", failureMsg)));
                        else if (exitCode != 0)
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.launch.exited_nonzero", new KeyValuePair<string, string>("code", exitCode.ToString(CultureInfo.InvariantCulture))));
                    }
                    return exitCode;
                }
            }
            finally
            {
                if (suspendedMods)
                {
                    try
                    {
                        var rest = ModManager.RestoreSuspendedMods(session, false);
                        if (rest.RestoredCount > 0)
                            Console.Error.WriteLine(ManifestLoader.UiText(session.Manifest.UiStrings, "ui.mods.mp_restored", new KeyValuePair<string, string>("count", rest.RestoredCount.ToString(CultureInfo.InvariantCulture))));
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
                }
                if (wroteSession) { try { PsyNetFiles.DeleteSession(session.DataDir); } catch { } }
                if (playLock != null) playLock.Dispose();
            }
        }

        [STAThread]
        static int Main(string[] args)
        {
#if !NET8_0_OR_GREATER
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072;
#endif
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--apply-update-plan")
                {
                    string planPath = (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        ? args[i + 1]
                        : Environment.GetEnvironmentVariable("PSYLAUNCH_UPDATE_PLAN");
                    return UpdateTransactionManager.ExecuteUpdatePlan(planPath) ? 0 : 1;
                }
            }
            string manifestArg = null;
            bool isDemo = false;
            string dataDirArg = null;
            string gameDirArg = null;
            string stdArg = null;
            string envArg = "native";
            string themeArg = null;
            string localeArg = null;
            float? scaleOverride = null;
            bool play = false;
            bool dryRun = false;
            bool hostMode = false;
            string launchModeArg = null;
            string planOut = null;
            string dumpPath = null;
            string snapDir = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--manifest" && i + 1 < args.Length) manifestArg = args[++i];
                else if (a == "--demo" && i + 1 < args.Length) { manifestArg = args[++i]; isDemo = true; }
                else if (a == "--data-dir" && i + 1 < args.Length) dataDirArg = args[++i];
                else if (a == "--game-dir" && i + 1 < args.Length) gameDirArg = args[++i];
                else if (a == "--std-catalog" && i + 1 < args.Length) stdArg = args[++i];
                else if (a == "--environment" && i + 1 < args.Length) envArg = args[++i];
                else if (a == "--theme" && i + 1 < args.Length) themeArg = args[++i];
                else if (a == "--locale" && i + 1 < args.Length) localeArg = args[++i];
                else if (a.StartsWith("/theme=", StringComparison.OrdinalIgnoreCase)) themeArg = a.Substring(7);
                else if (a == "--light") themeArg = "light";
                else if (a == "--dark") themeArg = "dark";
                else if (a == "--scale" && i + 1 < args.Length)
                {
                    float s;
                    if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out s)) scaleOverride = s;
                }
                else if (a.StartsWith("/scale=", StringComparison.OrdinalIgnoreCase))
                {
                    float s;
                    if (float.TryParse(a.Substring(7), NumberStyles.Float, CultureInfo.InvariantCulture, out s)) scaleOverride = s;
                }
                else if (a == "--play") play = true;
                else if (a == "--dry-run") dryRun = true;
                else if (a == "--host") hostMode = true;
                else if (a == "--launch-mode" && i + 1 < args.Length) launchModeArg = args[++i];
                else if (a == "--launch-plan-out" && i + 1 < args.Length) planOut = args[++i];
                else if (a == "--dump-ui-tree" && i + 1 < args.Length) dumpPath = args[++i];
                else if (a == "--snapshot" && i + 1 < args.Length) snapDir = args[++i];
                else if (a == "--join" && i + 1 < args.Length) i++;
            }

            string root = FindRepoRoot();
            if (string.IsNullOrEmpty(manifestArg))
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string[] candidates = new[] { baseDir, Path.Combine(baseDir, "resources") };
                string found = null;
                foreach (var c in candidates)
                {
                    if (File.Exists(Path.Combine(c, "launcher.json"))) { found = c; break; }
                }
                if (found == null)
                {
                    string msg = "Packaged launcher.json not found. Pass --manifest <dir> or --demo <dir>.";
                    Console.Error.WriteLine("Error: " + msg);
                    if (!play && string.IsNullOrEmpty(dumpPath) && string.IsNullOrEmpty(snapDir))
                        MessageBox.Show(msg, "Psylaunch", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                manifestArg = found;
            }
            string stdPath = !string.IsNullOrEmpty(stdArg) ? Path.GetFullPath(stdArg) : null;
            if (string.IsNullOrEmpty(stdPath))
            {
                string[] stdCandidates = new[]
                {
                    Path.Combine(manifestArg, "std_controls.json"),
                    Path.Combine(manifestArg, "core", "std_controls.json"),
                    Path.Combine(root, "core", "std_controls.json"),
                };
                foreach (var sc in stdCandidates)
                {
                    if (File.Exists(sc)) { stdPath = sc; break; }
                }
                if (string.IsNullOrEmpty(stdPath)) stdPath = Path.Combine(root, "core", "std_controls.json");
            }

            if (scaleOverride.HasValue) Theme.ApplyScale(scaleOverride.Value);

            string tempToClean = null;
            try
            {
                string reqLocale = localeArg;
                if (string.IsNullOrEmpty(reqLocale) && !string.IsNullOrEmpty(dataDirArg))
                    reqLocale = new LauncherState(Path.GetFullPath(dataDirArg)).Language;
                var manifest = ManifestLoader.Load(manifestArg, "windows", envArg, stdPath, reqLocale);
                string dataDir;
                if (!string.IsNullOrEmpty(dataDirArg)) dataDir = Path.GetFullPath(dataDirArg);
                else if (isDemo)
                {
                    tempToClean = Path.Combine(Path.GetTempPath(), "psylaunch-demo-" + Guid.NewGuid().ToString("N"));
                    dataDir = tempToClean;
                }
                else
                {
                    object pidObj;
                    string pid = manifest.Product != null && manifest.Product.TryGetValue("id", out pidObj) && pidObj is string ? (string)pidObj : "psylaunch";
                    dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Psylaunch", pid);
                    if (string.IsNullOrEmpty(reqLocale))
                    {
                        string savedLang = new LauncherState(dataDir).Language;
                        if (!string.IsNullOrEmpty(savedLang))
                        {
                            reqLocale = savedLang;
                            manifest = ManifestLoader.Load(manifestArg, "windows", envArg, stdPath, reqLocale);
                        }
                    }
                }
                Directory.CreateDirectory(dataDir);

                GameAdapterRunner runner = null;
                if (manifest.Adapter != null)
                {
                    object cmdObj;
                    if (manifest.Adapter.TryGetValue("command", out cmdObj) && cmdObj is IList<object>)
                    {
                        var cmd = new List<string>();
                        foreach (var c in (IList<object>)cmdObj) cmd.Add(c.ToString());
                        object tObj, hooksObj;
                        int timeoutMs = manifest.Adapter.TryGetValue("timeoutMs", out tObj) && MiniJson.IsNumber(tObj)
                            ? Convert.ToInt32(tObj, CultureInfo.InvariantCulture) : 15000;
                        List<string> supportedHooks = null;
                        if (manifest.Adapter.TryGetValue("hooks", out hooksObj) && hooksObj is IList<object>)
                        {
                            supportedHooks = new List<string>();
                            foreach (var h in (IList<object>)hooksObj)
                                if (h is string && ((string)h).Length > 0) supportedHooks.Add((string)h);
                        }
                        if (cmd.Count > 0)
                            runner = new GameAdapterRunner(cmd, manifest.ManifestDir, manifest.Platform, manifest.Environment, timeoutMs, supportedHooks);
                    }
                }

                object uObj;
                string scheme = (manifest.Product != null && manifest.Product.TryGetValue("uriScheme", out uObj)) ? (uObj as string ?? string.Empty).Trim() : string.Empty;
                string[] allowedSchemes = string.IsNullOrEmpty(scheme) ? null : new[] { scheme };
                PsyNetInvite cliInvite = JoinIpc.ExtractInviteArg(args, allowedSchemes);
                string launchMode;
                if (!string.IsNullOrEmpty(launchModeArg)) launchMode = launchModeArg;
                else if (hostMode) launchMode = "multiplayer_host";
                else if (cliInvite != null) launchMode = "multiplayer_join";
                else launchMode = "default";

                bool nonInteractive = play || !string.IsNullOrEmpty(dumpPath) || !string.IsNullOrEmpty(snapDir);
                string gameDir;
                if (!string.IsNullOrEmpty(gameDirArg)) gameDir = Path.GetFullPath(gameDirArg);
                else if (isDemo)
                {
                    gameDir = Path.Combine(dataDir, "synthetic_game");
                    Directory.CreateDirectory(gameDir);
                    object instObj;
                    var instCap = manifest.Capabilities != null && manifest.Capabilities.TryGetValue("installer", out instObj) ? instObj as IDictionary<string, object> : null;
                    object mObj;
                    var markers = instCap != null && instCap.TryGetValue("fileMarkers", out mObj) ? mObj as IList<object> : null;
                    if (markers != null)
                    {
                        foreach (var m in markers)
                        {
                            string mp = Path.Combine(gameDir, m.ToString());
                            string mpDir = Path.GetDirectoryName(mp);
                            if (!string.IsNullOrEmpty(mpDir)) Directory.CreateDirectory(mpDir);
                            if (!File.Exists(mp)) File.WriteAllBytes(mp, new byte[0]);
                        }
                    }
                }
                else
                {
                    var st = new LauncherState(dataDir);
                    if (!string.IsNullOrEmpty(st.GameDir))
                    {
                        gameDir = st.GameDir;
                    }
                    else if (nonInteractive)
                    {
                        var verified = GameInstaller.DiscoverGameInstalls(manifest, null, runner, dataDir);
                        if (verified.Count == 1)
                        {
                            gameDir = verified[0].Path;
                            st.SetGameDir(gameDir);
                        }
                        else
                        {
                            gameDir = Path.Combine(dataDir, "game");
                        }
                    }
                    else
                    {
                        gameDir = Path.Combine(dataDir, "game");
                    }
                }

                string effectiveTheme = !string.IsNullOrEmpty(themeArg) ? themeArg : new LauncherState(dataDir).Appearance;
                Theme.SetThemeOverride(effectiveTheme);

                var session = new RuntimeSession(manifest, dataDir, gameDir, runner);
                var logger = new LauncherLogger(dataDir, gameDir, extraSecrets: session.CollectSecretValues());
                logger.Info("launcher.startup platform=windows version=" + manifest.ProductVersion + " demo=" + isDemo);
                AppDomain.CurrentDomain.UnhandledException += (s, ev) =>
                {
                    logger.SetContext(session.GameDir, session.CollectSecretValues());
                    var ex = ev.ExceptionObject as Exception;
                    logger.LogCrash("UnhandledException", ex != null ? ex.ToString() : (ev.ExceptionObject != null ? ev.ExceptionObject.ToString() : "unknown"));
                };
                Application.ThreadException += (s, ev) =>
                {
                    if (ev.Exception != null)
                    {
                        logger.SetContext(session.GameDir, session.CollectSecretValues());
                        logger.LogCrash("ThreadException", ev.Exception.ToString());
                    }
                };
                var txManager = new UpdateTransactionManager(dataDir);
                if (!isDemo)
                {
                    txManager.CleanupStaleHelpers();
                    string txStatus = txManager.OnStartupCheck();
                    if (txStatus == "rolled_back")
                        Console.Error.WriteLine(ManifestLoader.UiText(manifest.UiStrings, "ui.update.rolled_back"));
                    else if (txStatus == "rollback_failed")
                    {
                        object repoObj;
                        string repo = manifest.Product != null && manifest.Product.TryGetValue("repository", out repoObj) && repoObj is string
                            ? (string)repoObj : "coreydwillis/Psylaunch";
                        string msg = ManifestLoader.UiText(
                            manifest.UiStrings,
                            "ui.update.rollback_failed",
                            new KeyValuePair<string, string>("repo", repo),
                            new KeyValuePair<string, string>("state_path", txManager.StatePath));
                        Console.Error.WriteLine(msg);
                        if (!play && string.IsNullOrEmpty(dumpPath) && string.IsNullOrEmpty(snapDir))
                            MessageBox.Show(msg, manifest.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return 1;
                    }
                }

                if (play)
                {
                    return RunHeadlessPlay(
                        session,
                        runner,
                        dryRun,
                        planOut,
                        () => { if (!isDemo) txManager.MarkStartupHealthy(); },
                        launchMode,
                        InviteToPayload(cliInvite),
                        isDemo,
                        logger);
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                if (!isDemo && string.IsNullOrEmpty(dumpPath) && string.IsNullOrEmpty(snapDir))
                    session.EnableSystemDynamicChoices();

                bool useSingleInstance = !isDemo && string.IsNullOrEmpty(dumpPath) && string.IsNullOrEmpty(snapDir);
                object appIdObj;
                string appId = (manifest.Product != null && manifest.Product.TryGetValue("appId", out appIdObj) && appIdObj is string)
                    ? (string)appIdObj
                    : "io.github.coreydwillis.Psylaunch";
                string pipeName = "psylaunch-ipc-" + appId;

                System.Threading.Mutex instanceMutex = null;
                bool createdNew = true;
                if (useSingleInstance)
                {
                    instanceMutex = new System.Threading.Mutex(true, "Local\\Psylaunch-" + appId, out createdNew);
                    if (!createdNew)
                    {
                        string forwarded = string.Empty;
                        if (cliInvite != null)
                        {
                            if (!string.IsNullOrEmpty(cliInvite.Scheme))
                            {
                                forwarded = cliInvite.Scheme + "://" + cliInvite.Server + "/" + cliInvite.Code
                                    + (!string.IsNullOrEmpty(cliInvite.Fingerprint) ? "#" + cliInvite.Fingerprint : string.Empty);
                            }
                            else
                            {
                                forwarded = cliInvite.Code + "@" + cliInvite.Server
                                    + (!string.IsNullOrEmpty(cliInvite.Fingerprint) ? "#" + cliInvite.Fingerprint : string.Empty);
                            }
                        }
                        for (int attempt = 0; attempt < 15; attempt++)
                        {
                            try
                            {
                                using (var client = new System.IO.Pipes.NamedPipeClientStream(".", pipeName, System.IO.Pipes.PipeDirection.Out))
                                {
                                    client.Connect(200);
                                    using (var writer = new StreamWriter(client, new UTF8Encoding(false)))
                                    {
                                        writer.WriteLine(forwarded);
                                        writer.Flush();
                                    }
                                    break;
                                }
                            }
                            catch (Exception)
                            {
                                System.Threading.Thread.Sleep(100);
                            }
                        }
                        instanceMutex.Dispose();
                        return 0;
                    }
                }

                try
                {
                    using (var form = new LauncherForm(session, runner, effectiveTheme, isDemo))
                    {
                        if (!string.IsNullOrEmpty(dumpPath))
                        {
                            form.CreateControl();
                            var tree = form.BuildVerifiedUITree();
                            AtomicFiles.WriteText(dumpPath, MiniJson.Write(tree, true));
                            return 0;
                        }
                        if (!string.IsNullOrEmpty(snapDir))
                        {
                            form.Show();
                            Application.DoEvents();
                            return form.SaveSnapshots(snapDir);
                        }
                        var pipeCts = useSingleInstance ? new System.Threading.CancellationTokenSource() : null;
                        var pipeLock = new object();
                        var pendingPipeInvites = new List<string>();
                        if (useSingleInstance)
                        {
                            var pipeThread = new System.Threading.Thread(() =>
                            {
                                while (!pipeCts.IsCancellationRequested)
                                {
                                    try
                                    {
                                        using (var server = new System.IO.Pipes.NamedPipeServerStream(pipeName, System.IO.Pipes.PipeDirection.In))
                                        {
                                            server.WaitForConnection();
                                            using (var reader = new StreamReader(server, Encoding.UTF8))
                                            {
                                                string line = (reader.ReadLine() ?? string.Empty).Trim();
                                                if (!form.IsDisposed && form.IsHandleCreated)
                                                {
                                                    form.BeginInvoke((Action)(() =>
                                                    {
                                                        form.Activate();
                                                        if (!string.IsNullOrEmpty(line))
                                                            form.HandleIncomingInviteRaw(line);
                                                    }));
                                                }
                                                else if (!form.IsDisposed && !string.IsNullOrEmpty(line))
                                                {
                                                    lock (pipeLock) { pendingPipeInvites.Add(line); }
                                                }
                                            }
                                        }
                                    }
                                    catch (Exception)
                                    {
                                        if (pipeCts.IsCancellationRequested) break;
                                        System.Threading.Thread.Sleep(200);
                                    }
                                }
                            });
                            pipeThread.IsBackground = true;
                            pipeThread.Start();
                        }
                        if (!isDemo)
                        {
                            form.Shown += (s, e) =>
                            {
                                txManager.MarkStartupHealthy();
                                form.CheckExternalGameOnStartup();
                                form.StartBackgroundDiscoveryIfNeeded();
                                form.CheckUpdatesOnStartupIfNeeded();
                                form.StartDiscordListenerIfNeeded();
                                form.StartPsyNetPollingIfNeeded();
                                if (hostMode || launchMode == "multiplayer_host")
                                    form.ShowPage("hosting");
                                else if (cliInvite != null)
                                    form.HandleIncomingInvite(cliInvite);
                                List<string> queued;
                                lock (pipeLock)
                                {
                                    queued = new List<string>(pendingPipeInvites);
                                    pendingPipeInvites.Clear();
                                }
                                foreach (string raw in queued)
                                    form.HandleIncomingInviteRaw(raw);
                            };
                        }
                        Application.Run(form);
                        if (pipeCts != null) pipeCts.Cancel();
                        return 0;
                    }
                }
                finally
                {
                    if (instanceMutex != null)
                    {
                        try { instanceMutex.ReleaseMutex(); } catch { }
                        instanceMutex.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "psylaunch-windows-error.txt"), ex.ToString(), new UTF8Encoding(false)); } catch { }
                if (!play && string.IsNullOrEmpty(dumpPath) && string.IsNullOrEmpty(snapDir))
                    MessageBox.Show(ex.Message, "Psylaunch");
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempToClean))
                    try { Directory.Delete(tempToClean, true); } catch { }
            }
        }
    }
}
