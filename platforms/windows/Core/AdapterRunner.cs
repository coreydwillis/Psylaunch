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
        public List<string> PreflightWarnings { get; set; }

        public LaunchPlan()
        {
            Executable = "";
            Args = new List<string>();
            Cwd = "";
            Env = new Dictionary<string, string>(StringComparer.Ordinal);
            SecretEnv = new Dictionary<string, string>(StringComparer.Ordinal);
            PreflightWarnings = new List<string>();
        }
    }

    public sealed class GameAdapterRunner
    {
        public const int ProtocolVersion = 1;
        readonly List<string> _command;
        readonly string _manifestDir;
        readonly string _platform;
        readonly string _environment;
        readonly int _timeoutMs;

        public GameAdapterRunner(IList<string> command, string manifestDir, string platform, string environment, int timeoutMs = 15000)
        {
            if (command == null || command.Count == 0)
                throw new ArgumentException("Adapter command must be non-empty", "command");
            _command = new List<string>(command);
            _manifestDir = Path.GetFullPath(manifestDir);
            _platform = platform;
            _environment = environment;
            _timeoutMs = timeoutMs;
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

        public static string ResolveLaunchExecutable(string executable, string cwd)
        {
            if (string.IsNullOrEmpty(executable)) return "";
            if (Path.IsPathRooted(executable)) return executable;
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
            using (var proc = new Process { StartInfo = CreateStartInfo(hook) })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for '" + hook + "': " + RedactText(ex.Message, secrets)); }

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
                    try { proc.Kill(); } catch { }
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
            using (var proc = new Process { StartInfo = CreateStartInfo("prepare_install") })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for 'prepare_install': " + RedactText(ex.Message, secrets)); }
                if (cancelHandle != null) cancelHandle.Attach(proc);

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
                    try { proc.Kill(); } catch { }
                    proc.WaitForExit();
                    stdoutThread.Join(500);
                    stderrThread.Join(500);
                    if (cancelHandle != null) cancelHandle.Attach(null);
                    if (cancelHandle != null && cancelHandle.IsCanceled)
                        return new AdapterResult { Ok = false, ErrorCode = "canceled", ErrorMessage = "Preparation canceled", Recoverable = true, Stderr = RedactText(stderrRaw, secrets) };
                    throw new AdapterException("Game adapter hook 'prepare_install' timed out after " + limit + "ms");
                }
                proc.WaitForExit();
                stdoutThread.Join(2000);
                stderrThread.Join(2000);
                if (cancelHandle != null) cancelHandle.Attach(null);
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
