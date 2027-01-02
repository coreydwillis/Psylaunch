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
        ProcessJobHandle _job;

        public bool IsCanceled
        {
            get { lock (_lock) { return _canceled; } }
        }

        public void Attach(System.Diagnostics.Process proc)
        {
            AttachInternal(proc, null);
        }

        internal void AttachInternal(System.Diagnostics.Process proc, ProcessJobHandle job)
        {
            bool killNow;
            lock (_lock)
            {
                _proc = proc;
                _job = job;
                killNow = _canceled;
            }
            if (killNow && (proc != null || job != null))
            {
                ProcessTreeKiller.TerminateTree(proc, job);
            }
        }

        public void Cancel()
        {
            System.Diagnostics.Process p;
            ProcessJobHandle j;
            lock (_lock)
            {
                _canceled = true;
                p = _proc;
                j = _job;
            }
            if (p != null || j != null)
            {
                ProcessTreeKiller.TerminateTree(p, j);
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

        static bool ResolvePreLaunchState(ResolvedManifest manifest, string dataDir, string gameDir, out string stampPath, out string fingerprint)
        {
            stampPath = null;
            fingerprint = "";
            if (manifest == null || manifest.Capabilities == null) return false;
            object recompObj;
            var recomp = manifest.Capabilities.TryGetValue("recomp", out recompObj) ? recompObj as IDictionary<string, object> : null;
            if (recomp == null) return false;
            object enObj, pblObj;
            if (!recomp.TryGetValue("enabled", out enObj) || !(enObj is bool) || !(bool)enObj) return false;
            if (!recomp.TryGetValue("prepareBeforeLaunch", out pblObj) || !(pblObj is bool) || !(bool)pblObj) return false;

            var entries = new List<object>();
            object watchObj;
            var watch = recomp.TryGetValue("watchFiles", out watchObj) ? watchObj as IList<object> : null;
            if (watch != null)
            {
                string[] bases = new[] { gameDir, manifest.ManifestDir };
                foreach (var raw in watch)
                {
                    string rel = (raw as string ?? "").Trim();
                    if (rel.Length == 0) continue;
                    string found = null;
                    foreach (string b in bases)
                    {
                        if (string.IsNullOrEmpty(b)) continue;
                        try
                        {
                            string cand = ManifestLoader.ResolveSafePath(b, rel, "recomp.watchFiles");
                            if (File.Exists(cand)) { found = cand; break; }
                        }
                        catch { }
                    }
                    if (found != null)
                    {
                        try
                        {
                            var fi = new FileInfo(found);
                            long mtime = (long)(fi.LastWriteTimeUtc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                            entries.Add(new List<object> { rel, true, fi.Length, mtime });
                        }
                        catch
                        {
                            entries.Add(new List<object> { rel, false, 0L, 0L });
                        }
                    }
                    else
                    {
                        entries.Add(new List<object> { rel, false, 0L, 0L });
                    }
                }
            }
            var fpObj = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", manifest.ProductVersion ?? "" },
                { "watch", entries },
            };
            fingerprint = MiniJson.Write(fpObj, false);
            object stampObj;
            if (recomp.TryGetValue("stampFile", out stampObj) && stampObj is string)
            {
                string stampRel = ((string)stampObj).Trim();
                if (stampRel.Length > 0 && !string.IsNullOrEmpty(dataDir))
                {
                    try { stampPath = ManifestLoader.ResolveSafePath(dataDir, stampRel, "recomp.stampFile"); }
                    catch { stampPath = null; }
                }
            }
            return true;
        }

        public static bool NeedsPreLaunchPrepare(ResolvedManifest manifest, string dataDir, string gameDir)
        {
            string stampPath, fp;
            if (!ResolvePreLaunchState(manifest, dataDir, gameDir, out stampPath, out fp)) return false;
            if (string.IsNullOrEmpty(stampPath)) return true;
            try
            {
                if (!File.Exists(stampPath)) return true;
                return File.ReadAllText(stampPath, System.Text.Encoding.UTF8).Trim() != fp;
            }
            catch
            {
                return true;
            }
        }

        public static void RecordPreLaunchStamp(ResolvedManifest manifest, string dataDir, string gameDir)
        {
            string stampPath, fp;
            if (!ResolvePreLaunchState(manifest, dataDir, gameDir, out stampPath, out fp)) return;
            if (string.IsNullOrEmpty(stampPath)) return;
            try
            {
                AtomicFiles.WriteText(stampPath, fp + "\n");
            }
            catch { }
        }
    }
}
