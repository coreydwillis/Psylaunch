// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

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
        public List<string> PreflightWarnings { get; set; }

        public LaunchPlan()
        {
            Executable = "";
            Args = new List<string>();
            Cwd = "";
            Env = new Dictionary<string, string>(StringComparer.Ordinal);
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

        static string ResolveExecutable(string exe)
        {
            if (exe != "python3" && exe != "python") return exe;
            string found = FindOnPath(exe);
            if (found != null && !IsWindowsAppsStub(found)) return found;
            if (exe == "python3")
            {
                string py = FindOnPath("python");
                if (py != null && !IsWindowsAppsStub(py)) return py;
            }
            return exe;
        }

        static bool IsWindowsAppsStub(string path)
        {
            return path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static string FindOnPath(string name)
        {
            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            bool isWin = Path.DirectorySeparatorChar == '\\';
            string[] exts = isWin ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };
            foreach (var dir in pathEnv.Split(Path.PathSeparator))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                foreach (var ext in exts)
                {
                    string cand = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(cand)) return cand;
                }
            }
            return null;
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
            return new ProcessStartInfo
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
            using (var proc = new Process { StartInfo = CreateStartInfo(hook) })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for '" + hook + "': " + RedactText(ex.Message, secrets)); }

                Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
                Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
                byte[] reqBytes = new UTF8Encoding(false).GetBytes(body);
                proc.StandardInput.BaseStream.Write(reqBytes, 0, reqBytes.Length);
                proc.StandardInput.BaseStream.Flush();
                proc.StandardInput.Close();

                if (!proc.WaitForExit(limit))
                {
                    try { proc.Kill(); } catch { }
                    proc.WaitForExit();
                    throw new AdapterException("Game adapter hook '" + hook + "' timed out after " + limit + "ms");
                }
                proc.WaitForExit();
                string stdout = stdoutTask.GetAwaiter().GetResult();
                string stderr = RedactText(stderrTask.GetAwaiter().GetResult(), secrets);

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
            Action<double, string, string> onProgress)
        {
            int limit = timeoutMs.HasValue ? timeoutMs.Value : _timeoutMs;
            string body = BuildRequestJson("prepare_install", gameDir, dataDir, settings, payload);
            using (var proc = new Process { StartInfo = CreateStartInfo("prepare_install") })
            {
                try { proc.Start(); }
                catch (Exception ex) { throw new AdapterException("Failed to start game adapter for 'prepare_install': " + RedactText(ex.Message, secrets)); }

                IDictionary<string, object> doneEvent = null;
                var stderrTask = proc.StandardError.ReadToEndAsync();
                var stdoutTask = Task.Run(() =>
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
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
                            string step = ev.TryGetValue("step", out stepObj) ? stepObj as string : "";
                            onProgress(frac, msg, step);
                        }
                        else if (evType == "done")
                        {
                            doneEvent = ev;
                        }
                    }
                });

                byte[] reqBytes = new UTF8Encoding(false).GetBytes(body);
                proc.StandardInput.BaseStream.Write(reqBytes, 0, reqBytes.Length);
                proc.StandardInput.BaseStream.Flush();
                proc.StandardInput.Close();

                if (!proc.WaitForExit(limit))
                {
                    try { proc.Kill(); } catch { }
                    proc.WaitForExit();
                    throw new AdapterException("Game adapter hook 'prepare_install' timed out after " + limit + "ms");
                }
                proc.WaitForExit();
                stdoutTask.GetAwaiter().GetResult();
                string stderr = RedactText(stderrTask.GetAwaiter().GetResult(), secrets);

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
            bool ok = envelope.TryGetValue("ok", out okObj) && (okObj is bool) && (bool)okObj;
            if (ok)
            {
                object resObj;
                var res = envelope.TryGetValue("result", out resObj) ? resObj as IDictionary<string, object> : null;
                return new AdapterResult
                {
                    Ok = true,
                    Result = res ?? new Dictionary<string, object>(StringComparer.Ordinal),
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
