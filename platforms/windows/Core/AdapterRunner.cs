// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace Psylaunch
{
    public sealed class AdapterException : Exception
    {
        public AdapterException(string message) : base(message) { }
    }

    public sealed class AdapterResult
    {
        public bool Ok { get; set; }
        public IDictionary<string, object> Result { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        public bool Recoverable { get; set; }
        public string Stderr { get; set; }
    }

    public sealed class LaunchPlan
    {
        public string Executable { get; set; }
        public List<string> Args { get; set; }
        public string Cwd { get; set; }
        public Dictionary<string, string> Env { get; set; }
        public Dictionary<string, string> SecretEnv { get; set; }
        public List<string> UnsetEnv { get; set; }
        public IDictionary<string, object> Gamescope { get; set; }
        public List<string> PreflightWarnings { get; set; }

        public LaunchPlan()
        {
            Executable = "";
            Args = new List<string>();
            Cwd = "";
            Env = new Dictionary<string, string>(StringComparer.Ordinal);
            SecretEnv = new Dictionary<string, string>(StringComparer.Ordinal);
            UnsetEnv = new List<string>();
            PreflightWarnings = new List<string>();
        }
    }

    internal sealed class ProcessJobHandle : IDisposable
    {
        const int JobObjectExtendedLimitInformation = 9;
        const uint JobObjectLimitKillOnJobClose = 0x2000;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateJobObjectW(IntPtr lpJobAttributes, string lpName);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr hJob, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo, uint cbJobObjectInfoLength);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool TerminateJobObject(IntPtr hJob, uint uExitCode);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr hObject);

        readonly object _lock = new object();
        IntPtr _handle;
        bool _disposed;

        public ProcessJobHandle()
        {
            if (Path.DirectorySeparatorChar != '\\') return;
            try
            {
                IntPtr h = CreateJobObjectW(IntPtr.Zero, null);
                if (h == IntPtr.Zero) return;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
                uint size = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                if (!SetInformationJobObject(h, JobObjectExtendedLimitInformation, ref info, size))
                {
                    CloseHandle(h);
                    return;
                }
                _handle = h;
            }
            catch
            {
                _handle = IntPtr.Zero;
            }
        }

        public bool Assign(Process proc)
        {
            if (proc == null || Path.DirectorySeparatorChar != '\\') return false;
            lock (_lock)
            {
                if (_disposed || _handle == IntPtr.Zero) return false;
                try { return AssignProcessToJobObject(_handle, proc.Handle); }
                catch { return false; }
            }
        }

        public void Terminate()
        {
            lock (_lock)
            {
                if (_disposed || _handle == IntPtr.Zero) return;
                try { TerminateJobObject(_handle, 1); } catch { }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_handle != IntPtr.Zero)
                {
                    try { CloseHandle(_handle); } catch { }
                    _handle = IntPtr.Zero;
                }
            }
        }
    }

    internal static class ProcessTreeKiller
    {
        const uint Th32csSnapProcess = 0x00000002;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr hObject);

        public static List<int> FindDescendants(int rootPid)
        {
            var result = new List<int>();
            if (rootPid <= 0) return result;
            var children = new Dictionary<int, List<int>>();
            if (Path.DirectorySeparatorChar == '\\')
            {
                IntPtr snap = IntPtr.Zero;
                try
                {
                    snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
                    if (snap != IntPtr.Zero && snap != new IntPtr(-1))
                    {
                        var pe = new PROCESSENTRY32W();
                        pe.dwSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(PROCESSENTRY32W));
                        if (Process32FirstW(snap, ref pe))
                        {
                            do
                            {
                                int pid = unchecked((int)pe.th32ProcessID);
                                int ppid = unchecked((int)pe.th32ParentProcessID);
                                if (pid <= 0) continue;
                                List<int> kids;
                                if (!children.TryGetValue(ppid, out kids)) { kids = new List<int>(); children[ppid] = kids; }
                                kids.Add(pid);
                            } while (Process32NextW(snap, ref pe));
                        }
                    }
                }
                catch { }
                finally
                {
                    if (snap != IntPtr.Zero && snap != new IntPtr(-1))
                    {
                        try { CloseHandle(snap); } catch { }
                    }
                }
            }
            else if (Directory.Exists("/proc"))
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories("/proc"))
                    {
                        string name = Path.GetFileName(dir);
                        int pid;
                        if (!int.TryParse(name, out pid) || pid <= 0) continue;
                        string statPath = Path.Combine(dir, "stat");
                        if (!File.Exists(statPath)) continue;
                        string stat;
                        try { stat = File.ReadAllText(statPath); } catch { continue; }
                        int rparen = stat.LastIndexOf(')');
                        if (rparen < 0 || rparen + 2 >= stat.Length) continue;
                        string[] parts = stat.Substring(rparen + 2).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                        int ppid;
                        if (parts.Length < 2 || !int.TryParse(parts[1], out ppid)) continue;
                        List<int> kids;
                        if (!children.TryGetValue(ppid, out kids)) { kids = new List<int>(); children[ppid] = kids; }
                        kids.Add(pid);
                    }
                }
                catch { }
            }
            var visited = new HashSet<int> { rootPid };
            var queue = new Queue<int>();
            List<int> rootKids;
            if (children.TryGetValue(rootPid, out rootKids))
                foreach (int k in rootKids) queue.Enqueue(k);
            while (queue.Count > 0)
            {
                int cur = queue.Dequeue();
                if (!visited.Add(cur)) continue;
                result.Add(cur);
                List<int> nextKids;
                if (children.TryGetValue(cur, out nextKids))
                    foreach (int k in nextKids) queue.Enqueue(k);
            }
            return result;
        }

        public static void TerminateTree(Process proc, ProcessJobHandle job = null)
        {
            if (job != null)
            {
                job.Terminate();
            }
            if (proc == null) return;
            int rootPid = 0;
            try { rootPid = proc.Id; } catch { }
            if (rootPid > 0)
            {
                var descendants = FindDescendants(rootPid);
                for (int i = descendants.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        using (var child = Process.GetProcessById(descendants[i]))
                        {
                            if (!child.HasExited) child.Kill();
                        }
                    }
                    catch { }
                }
            }
            try { if (!proc.HasExited) proc.Kill(); } catch { }
        }
    }

    public sealed class GameAdapterRunner
    {
        public const int ProtocolVersion = 1;
        static readonly HashSet<string> UnsupportedHookCodes = new HashSet<string>(StringComparer.Ordinal)
        {
            "unknown_hook", "unsupported_hook", "not_implemented"
        };
        readonly List<string> _command;
        readonly string _manifestDir;
        readonly string _platform;
        readonly string _environment;
        readonly int _timeoutMs;
        readonly HashSet<string> _supportedHooks;
        readonly HashSet<string> _unsupportedHooks = new HashSet<string>(StringComparer.Ordinal);
        readonly object _hooksLock = new object();

        public GameAdapterRunner(IList<string> command, string manifestDir, string platform, string environment, int timeoutMs = 15000, IList<string> supportedHooks = null)
        {
            if (command == null || command.Count == 0)
                throw new ArgumentException("Adapter command must be non-empty", "command");
            _command = new List<string>(command);
            _manifestDir = Path.GetFullPath(manifestDir);
            _platform = platform;
            _environment = environment;
            _timeoutMs = timeoutMs;
            _supportedHooks = supportedHooks != null ? new HashSet<string>(supportedHooks, StringComparer.Ordinal) : null;
        }

        public static string RedactText(string text, IList<string> secrets)
        {
            string outText = text ?? "";
            if (secrets == null) return outText;
            foreach (var secret in secrets)
            {
                if (!string.IsNullOrEmpty(secret))
                    outText = outText.Replace(secret, "[REDACTED]");
            }
            return outText;
        }

        public static string QuoteArg(string arg)
        {
            if (string.IsNullOrEmpty(arg)) return "\"\"";
            bool needsQuotes = false;
            foreach (char c in arg)
            {
                if (c == ' ' || c == '\t' || c == '"') { needsQuotes = true; break; }
            }
            if (!needsQuotes) return arg;
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { backslashes++; }
                else if (c == '"') { sb.Append('\\', backslashes * 2 + 1).Append('"'); backslashes = 0; }
                else { if (backslashes > 0) { sb.Append('\\', backslashes); backslashes = 0; } sb.Append(c); }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        public static string JoinQuotedArgs(IList<string> args)
        {
            if (args == null || args.Count == 0) return "";
            var quoted = new List<string>(args.Count);
            foreach (var a in args) quoted.Add(QuoteArg(a));
            return string.Join(" ", quoted.ToArray());
        }

        public static string ResolveMacOSBundleExecutable(string bundlePath)
        {
            if (string.IsNullOrEmpty(bundlePath)) return null;
            if (!bundlePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!Directory.Exists(bundlePath)) return null;
            string macosDir = Path.Combine(bundlePath, "Contents", "MacOS");
            if (!Directory.Exists(macosDir)) return null;
            string plistPath = Path.Combine(bundlePath, "Contents", "Info.plist");
            if (File.Exists(plistPath))
            {
                string plistText;
                try
                {
                    plistText = File.ReadAllText(plistPath, Encoding.UTF8);
                }
                catch { return null; }
                if (plistText.IndexOf("<dict", StringComparison.OrdinalIgnoreCase) < 0 ||
                    plistText.IndexOf("</dict>", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    return null;
                }
                var m = System.Text.RegularExpressions.Regex.Match(
                    plistText,
                    @"<key>\s*CFBundleExecutable\s*</key>\s*<string>\s*([^<]*?)\s*</string>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    string exeName = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                    if (exeName.Length > 0)
                    {
                        if (!IsSafeBundleExeName(exeName)) return null;
                        string cand = Path.Combine(macosDir, exeName);
                        return File.Exists(cand) ? cand : null;
                    }
                }
                else if (System.Text.RegularExpressions.Regex.IsMatch(
                    plistText,
                    @"<key>\s*CFBundleExecutable\s*</key>",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    return null;
                }
            }
            string stem = Path.GetFileNameWithoutExtension(bundlePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (IsSafeBundleExeName(stem))
            {
                string stemCand = Path.Combine(macosDir, stem);
                if (File.Exists(stemCand)) return stemCand;
            }
            try
            {
                string[] files = Directory.GetFiles(macosDir);
                if (files.Length == 1) return files[0];
            }
            catch { }
            return null;
        }

        static bool IsSafeBundleExeName(string name)
        {
            if (string.IsNullOrEmpty(name) || name == "." || name == "..") return false;
            if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            foreach (char c in name) if (c < 0x20 || c == 0x7F) return false;
            return true;
        }

        public static string ResolveLaunchExecutable(string executable, string cwd)
        {
            if (string.IsNullOrEmpty(executable)) return "";
            if (Path.IsPathRooted(executable))
            {
                string bundleExe = ResolveMacOSBundleExecutable(executable);
                return bundleExe ?? executable;
            }
            bool hasExt = Path.HasExtension(executable);
            var exts = new List<string> { "" };
            if (!hasExt)
            {
                if (Path.DirectorySeparatorChar == '\\')
                {
                    string pathext = Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM";
                    foreach (string rawExt in pathext.Split(';'))
                    {
                        string ext = rawExt.Trim();
                        if (ext.Length > 0) exts.Add(ext);
                    }
                }
                else
                {
                    exts.Add(".exe");
                }
            }
            if (!string.IsNullOrEmpty(cwd))
            {
                foreach (string ext in exts)
                {
                    string local = Path.Combine(cwd, executable + ext);
                    string localBundle = ResolveMacOSBundleExecutable(local);
                    if (localBundle != null) return localBundle;
                    if (File.Exists(local)) return local;
                }
                if (executable.IndexOf('\\') >= 0 || executable.IndexOf('/') >= 0)
                    return Path.GetFullPath(Path.Combine(cwd, executable));
            }
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string rawDir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrEmpty(rawDir)) continue;
                string dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir)) continue;
                foreach (string ext in exts)
                {
                    string cand = Path.Combine(dir, executable + ext);
                    if (File.Exists(cand)) return cand;
                }
            }
            return executable;
        }

        string ResolveExecutable(string exe)
        {
            bool isWin = Path.DirectorySeparatorChar == '\\';
            if (isWin)
            {
                if (string.Equals(exe, "python3", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(exe, "python", StringComparison.OrdinalIgnoreCase))
                {
                    string chocoFallback = null;
                    string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                    foreach (var rawDir in pathEnv.Split(Path.PathSeparator))
                    {
                        string dir = rawDir.Trim().Trim('"');
                        if (string.IsNullOrEmpty(dir)) continue;
                        if (dir.IndexOf("\\WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                        string[] names = { "python.exe", "python3.exe" };
                        foreach (var name in names)
                        {
                            string cand = Path.Combine(dir, name);
                            if (!File.Exists(cand) || IsWindowsAppsStub(cand)) continue;
                            if (cand.IndexOf("\\chocolatey\\bin\\", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                if (chocoFallback == null) chocoFallback = cand;
                                continue;
                            }
                            return cand;
                        }
                    }
                    return chocoFallback ?? exe;
                }
                if (Path.IsPathRooted(exe) || exe.IndexOf('/') >= 0 || exe.IndexOf('\\') >= 0)
                {
                    return Path.IsPathRooted(exe) ? exe : Path.GetFullPath(Path.Combine(_manifestDir, exe));
                }
                string foundWin = FindOnPath(exe, new[] { ".exe" });
                return foundWin ?? exe;
            }
            if (exe != "python3" && exe != "python") return exe;
            string found = FindOnPath(exe, new[] { "" });
            if (found != null) return found;
            if (exe == "python3")
            {
                string py = FindOnPath("python", new[] { "" });
                if (py != null) return py;
            }
            return exe;
        }

        static bool IsWindowsAppsStub(string path)
        {
            return path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FindOnPath(string name, string[] exts)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                string clean = dir.Trim().Trim('"');
                if (string.IsNullOrEmpty(clean)) continue;
                foreach (var ext in exts)
                {
                    string cand = Path.Combine(clean, name + ext);
                    if (File.Exists(cand) && !IsWindowsAppsStub(cand)) return cand;
                }
            }
            return null;
        }

        static readonly object ConsoleEncodingLock = new object();
        static readonly PropertyInfo StandardInputEncodingProp =
            typeof(ProcessStartInfo).GetProperty("StandardInputEncoding");

        static void EnsureBomFreeConsoleInputEncoding()
        {
            lock (ConsoleEncodingLock)
            {
                try
                {
                    Encoding cur = Console.InputEncoding;
                    if (cur != null && cur.GetPreamble().Length > 0)
                        Console.InputEncoding = new UTF8Encoding(false);
                }
                catch
                {
                    // No console attached (WinForms /target:winexe uses Encoding.Default, which has no preamble).
                }
            }
        }

        static void WriteStdinUtf8NoBom(Process proc, string body)
        {
            byte[] reqBytes = new UTF8Encoding(false).GetBytes(body);
            Stream stdin = proc.StandardInput.BaseStream;
            try
            {
                stdin.Write(reqBytes, 0, reqBytes.Length);
                stdin.Flush();
            }
            catch (IOException) { }
            finally
            {
                try { stdin.Close(); } catch (IOException) { }
            }
        }

        string BuildRequestJson(string hook, string gameDir, string dataDir, IDictionary<string, object> settings, IDictionary<string, object> payload)
        {
            var req = new Dictionary<string, object>(StringComparer.Ordinal);
            req["protocolVersion"] = (long)ProtocolVersion;
            req["hook"] = hook;
            req["platform"] = _platform;
            req["environment"] = _environment;
            req["gameDir"] = gameDir;
            req["dataDir"] = dataDir ?? "";
            req["settings"] = settings ?? new Dictionary<string, object>(StringComparer.Ordinal);
            req["payload"] = payload ?? new Dictionary<string, object>(StringComparer.Ordinal);
            return MiniJson.Write(req, false);
        }

        ProcessStartInfo CreateStartInfo(string hook)
        {
            string file = ResolveExecutable(_command[0]);
            var args = new List<string>();
            for (int i = 1; i < _command.Count; i++) args.Add(QuoteArg(_command[i]));
            args.Add("--json");
            args.Add(QuoteArg(hook));
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = string.Join(" ", args.ToArray()),
                WorkingDirectory = _manifestDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (StandardInputEncodingProp != null)
                StandardInputEncodingProp.SetValue(psi, new UTF8Encoding(false), null);
            psi.EnvironmentVariables["PYTHONUTF8"] = "1";
            psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            return psi;
        }

        public AdapterResult InvokeOptional(
            string hook,
            string gameDir,
            string dataDir,
            IDictionary<string, object> settings,
            IDictionary<string, object> payload,
            IList<string> secrets,
            int? timeoutMs)
        {
            if (_supportedHooks != null && !_supportedHooks.Contains(hook))
                return null;
            lock (_hooksLock)
            {
                if (_unsupportedHooks.Contains(hook))
                    return null;
            }
            try
            {
                var res = Invoke(hook, gameDir, dataDir, settings, payload, secrets, timeoutMs);
                if (!res.Ok && res.ErrorCode != null && UnsupportedHookCodes.Contains(res.ErrorCode))
                {
                    lock (_hooksLock) { _unsupportedHooks.Add(hook); }
                    return null;
                }
                return res;
            }
            catch (AdapterException)
            {
                return null;
            }
        }

        public AdapterResult Invoke(
            string hook,
            string gameDir,
            string dataDir,
            IDictionary<string, object> settings,
            IDictionary<string, object> payload,
            IList<string> secrets,
            int? timeoutMs)
        {
            int limit = timeoutMs.HasValue ? timeoutMs.Value : _timeoutMs;
            string body = BuildRequestJson(hook, gameDir, dataDir, settings, payload);
            EnsureBomFreeConsoleInputEncoding();
            using (var job = new ProcessJobHandle())
            using (var proc = new Process { StartInfo = CreateStartInfo(hook) })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for '" + hook + "': " + RedactText(ex.Message, secrets)); }
                job.Assign(proc);

                string stdout = "";
                string stderrRaw = "";
                var stdoutThread = new Thread(() =>
                {
                    try { stdout = proc.StandardOutput.ReadToEnd(); } catch { }
                }) { IsBackground = true };
                var stderrThread = new Thread(() =>
                {
                    try { stderrRaw = proc.StandardError.ReadToEnd(); } catch { }
                }) { IsBackground = true };
                stdoutThread.Start();
                stderrThread.Start();

                WriteStdinUtf8NoBom(proc, body);

                if (!proc.WaitForExit(limit))
                {
                    ProcessTreeKiller.TerminateTree(proc, job);
                    proc.WaitForExit();
                    stdoutThread.Join(500);
                    stderrThread.Join(500);
                    throw new AdapterException("Game adapter hook '" + hook + "' timed out after " + limit + "ms");
                }
                proc.WaitForExit();
                stdoutThread.Join(2000);
                stderrThread.Join(2000);
                string stderr = RedactText(stderrRaw, secrets);

                if (proc.ExitCode != 0)
                    throw new AdapterException("Game adapter hook '" + hook + "' exited with code " + proc.ExitCode + ": " + stderr.Trim());

                IDictionary<string, object> envelope;
                try
                {
                    envelope = MiniJson.Parse(stdout) as IDictionary<string, object>;
                }
                catch (Exception ex)
                {
                    throw new AdapterException("Game adapter hook '" + hook + "' returned invalid JSON: " + ex.Message);
                }
                if (envelope == null)
                    throw new AdapterException("Game adapter hook '" + hook + "' returned non-object JSON");
                return ParseEnvelope(envelope, secrets, stderr);
            }
        }

        public AdapterResult StreamPrepareInstall(
            string gameDir,
            string dataDir,
            IDictionary<string, object> settings,
            IDictionary<string, object> payload,
            IList<string> secrets,
            int? timeoutMs,
            Action<double, string, string> onProgress,
            PrepareCancelHandle cancelHandle = null)
        {
            if (cancelHandle != null && cancelHandle.IsCanceled)
                return new AdapterResult { Ok = false, ErrorCode = "canceled", ErrorMessage = "Preparation canceled", Recoverable = true, Stderr = "" };

            int limit = timeoutMs.HasValue ? timeoutMs.Value : _timeoutMs;
            string body = BuildRequestJson("prepare_install", gameDir, dataDir, settings, payload);
            EnsureBomFreeConsoleInputEncoding();
            using (var job = new ProcessJobHandle())
            using (var proc = new Process { StartInfo = CreateStartInfo("prepare_install") })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for 'prepare_install': " + RedactText(ex.Message, secrets)); }
                job.Assign(proc);
                if (cancelHandle != null) cancelHandle.AttachInternal(proc, job);

                IDictionary<string, object> doneEvent = null;
                string stderrRaw = "";
                Exception parseError = null;
                var stderrThread = new Thread(() =>
                {
                    try { stderrRaw = proc.StandardError.ReadToEnd(); } catch { }
                }) { IsBackground = true };
                var stdoutThread = new Thread(() =>
                {
                    try
                    {
                        string line;
                        while ((line = proc.StandardOutput.ReadLine()) != null)
                        {
                            if (cancelHandle != null && cancelHandle.IsCanceled) break;
                            line = line.Trim();
                            if (line.Length == 0) continue;
                            var ev = MiniJson.Parse(line) as IDictionary<string, object>;
                            if (ev == null) throw new AdapterException("prepare_install emitted non-object NDJSON");
                            object evTypeObj;
                            string evType = ev.TryGetValue("event", out evTypeObj) ? evTypeObj as string : null;
                            if (evType == "progress" && onProgress != null)
                            {
                                object fracObj, msgObj, stepObj;
                                double frac = ev.TryGetValue("fraction", out fracObj) && MiniJson.IsNumber(fracObj)
                                    ? Convert.ToDouble(fracObj, System.Globalization.CultureInfo.InvariantCulture) : 0.0;
                                string msg = RedactText(ev.TryGetValue("message", out msgObj) ? msgObj as string : "", secrets);
                                string step = RedactText(ev.TryGetValue("step", out stepObj) ? stepObj as string : "", secrets);
                                onProgress(frac, msg, step);
                            }
                            else if (evType == "done")
                            {
                                doneEvent = ev;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        if (cancelHandle == null || !cancelHandle.IsCanceled) parseError = ex;
                    }
                }) { IsBackground = true };
                stderrThread.Start();
                stdoutThread.Start();

                WriteStdinUtf8NoBom(proc, body);

                if (!proc.WaitForExit(limit))
                {
                    ProcessTreeKiller.TerminateTree(proc, job);
                    proc.WaitForExit();
                    stdoutThread.Join(500);
                    stderrThread.Join(500);
                    if (cancelHandle != null) cancelHandle.AttachInternal(null, null);
                    if (cancelHandle != null && cancelHandle.IsCanceled)
                        return new AdapterResult { Ok = false, ErrorCode = "canceled", ErrorMessage = "Preparation canceled", Recoverable = true, Stderr = RedactText(stderrRaw, secrets) };
                    throw new AdapterException("Game adapter hook 'prepare_install' timed out after " + limit + "ms");
                }
                proc.WaitForExit();
                stdoutThread.Join(2000);
                stderrThread.Join(2000);
                if (cancelHandle != null) cancelHandle.AttachInternal(null, null);
                string stderr = RedactText(stderrRaw, secrets);
                if (cancelHandle != null && cancelHandle.IsCanceled)
                    return new AdapterResult { Ok = false, ErrorCode = "canceled", ErrorMessage = "Preparation canceled", Recoverable = true, Stderr = stderr };
                if (parseError != null)
                    throw new AdapterException("prepare_install emitted invalid NDJSON: " + RedactText(parseError.Message, secrets));

                if (proc.ExitCode != 0)
                    throw new AdapterException("prepare_install exited with code " + proc.ExitCode + ": " + stderr.Trim());
                if (doneEvent == null)
                    throw new AdapterException("prepare_install ended without a terminal 'done' event");
                return ParseEnvelope(doneEvent, secrets, stderr);
            }
        }

        static AdapterResult ParseEnvelope(IDictionary<string, object> envelope, IList<string> secrets, string stderr)
        {
            object pvObj;
            if (!envelope.TryGetValue("protocolVersion", out pvObj) || !MiniJson.IsNumber(pvObj) ||
                Convert.ToInt64(pvObj, System.Globalization.CultureInfo.InvariantCulture) != ProtocolVersion)
            {
                throw new AdapterException("Unsupported adapter protocolVersion");
            }
            object okObj;
            if (!envelope.TryGetValue("ok", out okObj) || !(okObj is bool))
            {
                throw new AdapterException("Adapter response 'ok' field must be a boolean");
            }
            bool ok = (bool)okObj;
            if (ok)
            {
                object resObj;
                var rawRes = envelope.TryGetValue("result", out resObj) ? resObj as IDictionary<string, object> : null;
                var res = new Dictionary<string, object>(StringComparer.Ordinal);
                if (rawRes != null)
                {
                    foreach (var kv in rawRes) res[kv.Key] = kv.Value;
                }
                object warnObj;
                if (res.TryGetValue("preflightWarnings", out warnObj) && warnObj is IList<object>)
                {
                    var rawWarns = (IList<object>)warnObj;
                    var cleanWarns = new List<object>(rawWarns.Count);
                    foreach (var w in rawWarns)
                        cleanWarns.Add(RedactText(Convert.ToString(w, System.Globalization.CultureInfo.InvariantCulture), secrets));
                    res["preflightWarnings"] = cleanWarns;
                }
                return new AdapterResult
                {
                    Ok = true,
                    Result = res,
                    Recoverable = true,
                    Stderr = stderr,
                };
            }
            object errObj;
            var err = envelope.TryGetValue("error", out errObj) ? errObj as IDictionary<string, object> : null;
            object codeObj = null, msgObj = null, recObj = null;
            if (err != null)
            {
                err.TryGetValue("code", out codeObj);
                err.TryGetValue("fallbackMessage", out msgObj);
                err.TryGetValue("recoverable", out recObj);
            }
            return new AdapterResult
            {
                Ok = false,
                ErrorCode = (codeObj as string) ?? "adapter_error",
                ErrorMessage = RedactText((msgObj as string) ?? "Adapter error", secrets),
                Recoverable = !(recObj is bool) || (bool)recObj,
                Stderr = stderr,
            };
        }
    }
}
