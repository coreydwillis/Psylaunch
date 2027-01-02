// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.IO;

namespace Psylaunch
{
    public sealed class PrepareCancelHandle
    {
        readonly object _lock = new object();
        bool _canceled;
        System.Diagnostics.Process _proc;

        public bool IsCanceled
        {
            get { lock (_lock) { return _canceled; } }
        }

        public void Attach(System.Diagnostics.Process proc)
        {
            bool killNow;
            lock (_lock)
            {
                _proc = proc;
                killNow = _canceled;
            }
            if (killNow && proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
            }
        }

        public void Cancel()
        {
            System.Diagnostics.Process p;
            lock (_lock)
            {
                _canceled = true;
                p = _proc;
            }
            if (p != null)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
            }
        }
    }

    public sealed class PreparationResult
    {
        public bool Ok { get; set; }
        public bool Canceled { get; set; }
        public string ErrorMessage { get; set; }
        public IDictionary<string, object> Result { get; set; }
        public string LogText { get; set; }

        public PreparationResult()
        {
            ErrorMessage = "";
            Result = new Dictionary<string, object>(StringComparer.Ordinal);
            LogText = "";
        }
    }

    public sealed class PreparationCompletion
    {
        public string Message { get; set; }
        public string ValidatedGameDir { get; set; }
        public bool InvalidGameDir { get; set; }
        public bool RefreshSettings { get; set; }

        public PreparationCompletion()
        {
            Message = "";
            ValidatedGameDir = "";
        }
    }

    public sealed class PreparationCoordinator
    {
        public string DataDir { get; private set; }
        public string GameDir { get; private set; }
        public string HomeDir { get; private set; }
        public List<string> CustomPatterns { get; private set; }
        public bool AllowCancel { get; private set; }

        readonly PrepareCancelHandle _cancel = new PrepareCancelHandle();
        readonly object _lock = new object();
        readonly List<string> _logLines = new List<string>();

        public PreparationCoordinator(string dataDir, string gameDir, string homeDir = null, IList<string> customPatterns = null, bool allowCancel = true)
        {
            DataDir = dataDir ?? "";
            GameDir = gameDir ?? "";
            HomeDir = !string.IsNullOrEmpty(homeDir) ? homeDir : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            CustomPatterns = customPatterns != null ? new List<string>(customPatterns) : new List<string>();
            AllowCancel = allowCancel;
        }

        public void Cancel()
        {
            if (!AllowCancel) return;
            _cancel.Cancel();
        }

        public static PreparationCompletion ResolveCompletion(PreparationResult res, ResolvedManifest manifest)
        {
            var comp = new PreparationCompletion();
            if (res == null || res.Result == null) return comp;
            object msgObj, refObj, dirObj;
            if (res.Result.TryGetValue("message", out msgObj) && msgObj is string)
                comp.Message = ((string)msgObj).Trim();
            if (res.Result.TryGetValue("refreshSettings", out refObj) && refObj is bool)
                comp.RefreshSettings = (bool)refObj;
            string rawDir = null;
            if (res.Result.TryGetValue("gameDir", out dirObj) && dirObj is string && ((string)dirObj).Length > 0)
                rawDir = (string)dirObj;
            else if (res.Result.TryGetValue("installedGameDir", out dirObj) && dirObj is string && ((string)dirObj).Length > 0)
                rawDir = (string)dirObj;
            if (!string.IsNullOrEmpty(rawDir))
            {
                bool badChar = false;
                for (int i = 0; i < rawDir.Length; i++)
                {
                    if (rawDir[i] < 0x20 || rawDir[i] == 0x7F) { badChar = true; break; }
                }
                if (badChar)
                {
                    comp.InvalidGameDir = true;
                }
                else
                {
                    string cand = rawDir.Trim();
                    if (cand.Length == 0)
                    {
                        comp.InvalidGameDir = true;
                    }
                    else if (!Directory.Exists(cand))
                    {
                        comp.InvalidGameDir = true;
                    }
                    else
                    {
                        string resolved = GameInstaller.ResolveChosenGameDir(cand, manifest);
                        if (!string.IsNullOrEmpty(resolved))
                            comp.ValidatedGameDir = resolved;
                        else
                            comp.InvalidGameDir = true;
                    }
                }
            }
            return comp;
        }

        public static void CleanupPartialOutputs(string dataDir)
        {
            if (string.IsNullOrEmpty(dataDir)) return;
            string staging = Path.Combine(dataDir, "prepare-staging");
            if (Directory.Exists(staging))
            {
                try { Directory.Delete(staging, true); } catch { }
            }
            if (!Directory.Exists(dataDir)) return;
            try
            {
                foreach (string f in Directory.GetFiles(dataDir))
                {
                    if (f.EndsWith(".new", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(f); } catch { }
                    }
                }
            }
            catch { }
        }

        void AppendLog(string line)
        {
            lock (_lock) { _logLines.Add(line); }
        }

        public string CurrentLog(IList<string> extraSecrets = null)
        {
            string raw;
            lock (_lock)
            {
                raw = _logLines.Count == 0 ? "" : string.Join("\n", _logLines.ToArray()) + "\n";
            }
            var mergedSecrets = ProblemReportGenerator.CollectEnvSecrets();
            if (extraSecrets != null) mergedSecrets.AddRange(extraSecrets);
            return ProblemReportGenerator.Redact(raw, HomeDir, GameDir, DataDir, mergedSecrets, CustomPatterns);
        }

        public void ExportFailureLog(string destPath, IList<string> extraSecrets = null)
        {
            ProblemReportGenerator.Write(destPath, CurrentLog(extraSecrets));
        }

        public PreparationResult Run(
            GameAdapterRunner runner,
            IDictionary<string, object> settings = null,
            IDictionary<string, object> payload = null,
            IList<string> secrets = null,
            int? timeoutMs = null,
            Action<double, string, string> onProgress = null)
        {
            lock (_lock) { _logLines.Clear(); }
            try
            {
                var res = runner.StreamPrepareInstall(
                    GameDir,
                    DataDir,
                    settings,
                    payload,
                    secrets,
                    timeoutMs ?? 600000,
                    (frac, msg, step) =>
                    {
                        int pct = Math.Max(0, Math.Min(100, (int)Math.Round(frac * 100.0)));
                        AppendLog(string.IsNullOrEmpty(step) ? "[" + pct + "%] " + msg : "[" + pct + "%] " + step + ": " + msg);
                        if (onProgress != null) onProgress(frac, msg, step);
                    },
                    _cancel);
                if (!string.IsNullOrEmpty(res.Stderr)) AppendLog(res.Stderr.Trim());
                if (!res.Ok)
                {
                    bool isCanceled = res.ErrorCode == "canceled" || _cancel.IsCanceled;
                    CleanupPartialOutputs(DataDir);
                    string msg = !string.IsNullOrEmpty(res.ErrorMessage) ? res.ErrorMessage : (isCanceled ? "Preparation canceled" : "Preparation failed");
                    AppendLog((isCanceled ? "CANCELED: " : "FAILED: ") + msg);
                    return new PreparationResult { Ok = false, Canceled = isCanceled, ErrorMessage = msg, LogText = CurrentLog(secrets) };
                }
                return new PreparationResult { Ok = true, Canceled = false, Result = res.Result ?? new Dictionary<string, object>(StringComparer.Ordinal), LogText = CurrentLog(secrets) };
            }
            catch (Exception ex)
            {
                CleanupPartialOutputs(DataDir);
                AppendLog("ERROR: " + ex.Message);
                return new PreparationResult { Ok = false, Canceled = _cancel.IsCanceled, ErrorMessage = ex.Message, LogText = CurrentLog(secrets) };
            }
        }
    }
}
