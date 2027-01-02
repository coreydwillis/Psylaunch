// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
#if NET5_0_OR_GREATER || NETCOREAPP
using System.Net.Http;
#endif

namespace Psylaunch
{
    public sealed class ReleaseAsset
    {
        public string Name { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
    }

    public sealed class ReleaseUpdate
    {
        public string Tag { get; set; }
        public string Title { get; set; }
        public string Notes { get; set; }
        public string HtmlUrl { get; set; }
        public bool Prerelease { get; set; }
        public List<ReleaseAsset> Assets { get; set; }

        public ReleaseUpdate()
        {
            Tag = "";
            Title = "";
            Notes = "";
            HtmlUrl = "";
            Assets = new List<ReleaseAsset>();
        }
    }

    public sealed class FetchResponse
    {
        public byte[] Body { get; set; }
        public string FinalUrl { get; set; }
    }

    public static class SelfUpdater
    {
        static readonly HashSet<string> AllowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "github.com",
            "api.github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "github-releases.githubusercontent.com",
        };

        static readonly Regex SemverRegex = new Regex(@"^[vV]?(\d+)\.(\d+)\.(\d+)(?:-(alpha|beta|rc)\.(\d+))?(?:\+.*)?$", RegexOptions.Compiled);
        static readonly Regex SingleOsRegex = new Regex(@"-(?:windows|win32|win64|macos|darwin|osx|linux|appimage|flatpak|ci|test|nightly|dev)(?:[._-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Sha256LineRegex = new Regex(@"^([0-9a-fA-F]{64})\s+\*?(\S+)$", RegexOptions.Compiled);
        static readonly Regex Hex64Regex = new Regex(@"^[0-9a-f]{64}$", RegexOptions.Compiled);

        public static bool IsTrustedGitHubUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            return AllowedHosts.Contains(uri.Host);
        }

        static long[] ParseSemverTuple(string tag)
        {
            Match m = SemverRegex.Match((tag ?? "").Trim());
            if (!m.Success) return new long[] { 0, 0, 0, 0, 0 };
            long maj = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            long min = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            long pat = long.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            string kind = m.Groups[4].Success ? m.Groups[4].Value.ToLowerInvariant() : "";
            long preNum = m.Groups[5].Success ? long.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) : 0;
            long rank = kind == "" ? 3 : kind == "rc" ? 2 : kind == "beta" ? 1 : 0;
            return new[] { maj, min, pat, rank, preNum };
        }

        public static int CompareSemver(string a, string b)
        {
            long[] ta = ParseSemverTuple(a);
            long[] tb = ParseSemverTuple(b);
            for (int i = 0; i < 5; i++)
            {
                if (ta[i] < tb[i]) return -1;
                if (ta[i] > tb[i]) return 1;
            }
            return 0;
        }

        static bool IsZeroTuple(long[] t)
        {
            return t[0] == 0 && t[1] == 0 && t[2] == 0 && t[3] == 0 && t[4] == 0;
        }

        public static bool IsSingleOsTestTag(string tag)
        {
            return SingleOsRegex.IsMatch((tag ?? "").Trim());
        }

        public static Dictionary<string, string> ParseSha256Sums(string content)
        {
            var outMap = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(content)) return outMap;
            foreach (string raw in content.Replace("\r", "").Split('\n'))
            {
                Match m = Sha256LineRegex.Match(raw.Trim());
                if (m.Success)
                    outMap[Path.GetFileName(m.Groups[2].Value)] = m.Groups[1].Value.ToLowerInvariant();
            }
            return outMap;
        }

        public static ReleaseUpdate SelectLatestRelease(
            IList<object> releases,
            string currentTag,
            string assetPrefix = "",
            bool includePrereleases = false,
            string repository = "coreydwillis/Psylaunch")
        {
            string bestTag = currentTag ?? "0.0.0";
            ReleaseUpdate best = null;
            string lowPrefix = (assetPrefix ?? "").ToLowerInvariant();
            if (releases == null) return null;

            foreach (var rObj in releases)
            {
                var rel = rObj as IDictionary<string, object>;
                if (rel == null) continue;
                object draftObj, preObj, tagObj, assetsObj, htmlObj, nameObj, bodyObj;
                if (rel.TryGetValue("draft", out draftObj) && draftObj is bool && (bool)draftObj) continue;
                bool isPre = rel.TryGetValue("prerelease", out preObj) && preObj is bool && (bool)preObj;
                if (isPre && !includePrereleases) continue;
                string tag = rel.TryGetValue("tag_name", out tagObj) && tagObj is string ? ((string)tagObj).Trim() : "";
                if (tag.Length == 0 || IsSingleOsTestTag(tag)) continue;
                if (IsZeroTuple(ParseSemverTuple(tag)) || CompareSemver(tag, bestTag) <= 0) continue;

                var rawAssets = rel.TryGetValue("assets", out assetsObj) ? assetsObj as IList<object> : null;
                var nonSumNames = new List<string>();
                if (rawAssets != null)
                {
                    foreach (var ao in rawAssets)
                    {
                        var ad = ao as IDictionary<string, object>;
                        object nObj;
                        string n = ad != null && ad.TryGetValue("name", out nObj) && nObj is string ? (string)nObj : "";
                        if (n.Length > 0 && !string.Equals(n, "SHA256SUMS", StringComparison.OrdinalIgnoreCase))
                            nonSumNames.Add(n.ToLowerInvariant());
                    }
                }
                if (lowPrefix.Length > 0 && nonSumNames.Count > 0)
                {
                    bool matchedPrefix = false;
                    foreach (string n in nonSumNames)
                        if (n.StartsWith(lowPrefix, StringComparison.Ordinal)) { matchedPrefix = true; break; }
                    if (!matchedPrefix) continue;
                }

                var assets = new List<ReleaseAsset>();
                if (rawAssets != null)
                {
                    foreach (var ao in rawAssets)
                    {
                        var ad = ao as IDictionary<string, object>;
                        if (ad == null) continue;
                        object nObj, dlObj, dObj;
                        string n = ad.TryGetValue("name", out nObj) && nObj is string ? (string)nObj : "";
                        string dl = ad.TryGetValue("browser_download_url", out dlObj) && dlObj is string ? (string)dlObj : "";
                        if (n.Length == 0 || !IsTrustedGitHubUrl(dl)) continue;
                        string sha = null;
                        if (ad.TryGetValue("digest", out dObj) && dObj is string && ((string)dObj).StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            string cand = ((string)dObj).Substring(7).Trim().ToLowerInvariant();
                            if (Hex64Regex.IsMatch(cand)) sha = cand;
                        }
                        assets.Add(new ReleaseAsset { Name = n, Url = dl, Sha256 = sha });
                    }
                }

                string html = rel.TryGetValue("html_url", out htmlObj) && htmlObj is string ? (string)htmlObj : "";
                string safeHtml = IsTrustedGitHubUrl(html) ? html : "https://github.com/" + repository + "/releases";
                bestTag = tag;
                best = new ReleaseUpdate
                {
                    Tag = tag,
                    Title = rel.TryGetValue("name", out nameObj) && nameObj is string ? (string)nameObj : tag,
                    Notes = (rel.TryGetValue("body", out bodyObj) && bodyObj is string ? (string)bodyObj : "").Trim(),
                    HtmlUrl = safeHtml,
                    Prerelease = isPre,
                    Assets = assets,
                };
            }
            return best;
        }

        static string DetectHostArch()
        {
            string proc = (Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "").ToLowerInvariant();
            if (proc.Contains("arm64") || proc.Contains("aarch64")) return "arm64";
            return "x64";
        }

        public static ReleaseAsset SelectPlatformAsset(ReleaseUpdate update, string platform = "windows", string assetPrefix = "", string arch = null)
        {
            string lowPrefix = (assetPrefix ?? "").ToLowerInvariant();
            string[] exts = platform == "macos" ? new[] { ".dmg" } : platform == "linux" ? new[] { ".tar.xz", ".tar.gz" } : new[] { ".exe", ".zip" };
            string[] otherPlatforms = platform == "macos" ? new[] { "windows", "win32", "win64", "linux" }
                : platform == "linux" ? new[] { "windows", "win32", "win64", "macos", "darwin" }
                : new[] { "macos", "darwin", "linux" };
            string targetArch = (arch ?? DetectHostArch()).ToLowerInvariant();
            if (targetArch == "aarch64" || targetArch == "arm64e") targetArch = "arm64";
            else if (targetArch == "x86_64" || targetArch == "amd64") targetArch = "x64";

            string[] wantTokens = targetArch == "arm64" ? new[] { "arm64", "aarch64" } : new[] { "x64", "x86_64", "amd64" };
            string[] otherTokens = targetArch == "arm64" ? new[] { "x64", "x86_64", "amd64" } : new[] { "arm64", "aarch64" };

            ReleaseAsset neutral = null;
            foreach (var asset in update.Assets)
            {
                string low = asset.Name.ToLowerInvariant();
                if (lowPrefix.Length > 0 && !low.StartsWith(lowPrefix, StringComparison.Ordinal)) continue;
                bool extOk = false;
                foreach (string ext in exts)
                    if (low.EndsWith(ext, StringComparison.Ordinal)) { extOk = true; break; }
                if (!extOk) continue;
                bool badPlat = false;
                foreach (string op in otherPlatforms)
                    if (low.Contains(op)) { badPlat = true; break; }
                if (badPlat) continue;
                bool badArch = false;
                foreach (string ot in otherTokens)
                    if (low.Contains(ot)) { badArch = true; break; }
                if (badArch) continue;
                foreach (string wt in wantTokens)
                    if (low.Contains(wt)) return asset;
                if (neutral == null) neutral = asset;
            }
            return neutral;
        }

        public static bool IsGitHubApiUrl(string url)
        {
            Uri uri;
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out uri))
                return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(uri.UserInfo))
                return false;
            if (!uri.IsDefaultPort && uri.Port != 443)
                return false;
            return string.Equals(uri.Host, "api.github.com", StringComparison.OrdinalIgnoreCase);
        }

        public static string ResolveGitHubToken(IDictionary<string, string> env = null, Func<string> ghTokenRunner = null)
        {
            string[] keys = { "PSYLAUNCH_GITHUB_TOKEN", "GH_TOKEN", "GITHUB_TOKEN" };
            foreach (var key in keys)
            {
                string val = null;
                if (env != null)
                    env.TryGetValue(key, out val);
                else
                    val = Environment.GetEnvironmentVariable(key);
                val = (val ?? "").Trim();
                if (!string.IsNullOrEmpty(val) && val.IndexOf('\n') < 0 && val.IndexOf('\r') < 0)
                    return val;
            }
            if (ghTokenRunner != null)
            {
                try
                {
                    var tok = (ghTokenRunner() ?? "").Trim();
                    return !string.IsNullOrEmpty(tok) && tok.IndexOf('\n') < 0 && tok.IndexOf('\r') < 0 ? tok : null;
                }
                catch
                {
                    return null;
                }
            }
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "gh",
                    Arguments = "auth token",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var proc = new System.Diagnostics.Process { StartInfo = psi })
                {
                    var output = new StringBuilder();
                    proc.OutputDataReceived += (s, ev) => { if (ev.Data != null) output.AppendLine(ev.Data); };
                    proc.ErrorDataReceived += (s, ev) => { };
                    if (!proc.Start()) return null;
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    if (!proc.WaitForExit(2000))
                    {
                        try { proc.Kill(); } catch { }
                        return null;
                    }
                    proc.WaitForExit();
                    if (proc.ExitCode == 0)
                    {
                        var tok = output.ToString().Trim();
                        if (!string.IsNullOrEmpty(tok) && tok.IndexOf('\n') < 0 && tok.IndexOf('\r') < 0)
                            return tok;
                    }
                }
            }
            catch
            {
                return null;
            }
            return null;
        }

        static FetchResponse DefaultFetch(string url, IDictionary<string, string> headers)
        {
            string current = url;
            var currentHeaders = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
            for (int hop = 0; hop < 6; hop++)
            {
                if (!IsTrustedGitHubUrl(current))
                    throw new InvalidOperationException("Blocked untrusted redirect URL: " + current);
                if (!IsGitHubApiUrl(current))
                    currentHeaders.Remove("Authorization");
#if NET5_0_OR_GREATER || NETCOREAPP
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) })
                using (var req = new HttpRequestMessage(HttpMethod.Get, current))
                {
                    foreach (var kv in currentHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    var resp = client.SendAsync(req).GetAwaiter().GetResult();
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400 && resp.Headers.Location != null)
                    {
                        var next = new Uri(new Uri(current), resp.Headers.Location).AbsoluteUri;
                        if (!IsTrustedGitHubUrl(next))
                            throw new InvalidOperationException("Blocked untrusted redirect URL: " + next);
                        if (!IsGitHubApiUrl(next))
                            currentHeaders.Remove("Authorization");
                        current = next;
                        continue;
                    }
                    resp.EnsureSuccessStatusCode();
                    byte[] body = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                    return new FetchResponse { Body = body, FinalUrl = current };
                }
#else
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                var req = (HttpWebRequest)WebRequest.Create(current);
                req.AllowAutoRedirect = false;
                req.Timeout = 20000;
                req.ReadWriteTimeout = 20000;
                foreach (var kv in currentHeaders)
                {
                    if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = kv.Value;
                    else if (string.Equals(kv.Key, "Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = kv.Value;
                    else req.Headers[kv.Key] = kv.Value;
                }
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string loc = resp.Headers["Location"];
                        if (string.IsNullOrEmpty(loc)) throw new InvalidOperationException("Redirect missing Location header");
                        string next = new Uri(new Uri(current), loc).AbsoluteUri;
                        if (!IsTrustedGitHubUrl(next))
                            throw new InvalidOperationException("Blocked untrusted redirect URL: " + next);
                        if (!IsGitHubApiUrl(next))
                            currentHeaders.Remove("Authorization");
                        current = next;
                        continue;
                    }
                    using (var stream = resp.GetResponseStream())
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = stream.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        return new FetchResponse { Body = ms.ToArray(), FinalUrl = current };
                    }
                }
#endif
            }
            throw new InvalidOperationException("Too many redirects while checking for updates");
        }

        public static byte[] FetchTrustedBytes(string url, IDictionary<string, string> headers = null, Func<string, IDictionary<string, string>, FetchResponse> fetcher = null)
        {
            if (!IsTrustedGitHubUrl(url))
                throw new InvalidOperationException("Blocked untrusted update URL: " + url);
            var h = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "User-Agent", "Psylaunch-Updater/1.0" } };
            var resp = fetcher != null ? fetcher(url, h) : DefaultFetch(url, h);
            if (resp == null || !IsTrustedGitHubUrl(resp.FinalUrl))
                throw new InvalidOperationException("Blocked untrusted redirect destination: " + (resp == null ? "" : resp.FinalUrl));
            return resp.Body ?? new byte[0];
        }

        public static ReleaseUpdate CheckForUpdates(
            string repository,
            string currentTag,
            string assetPrefix = "",
            bool includePrereleases = false,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null,
            IDictionary<string, string> env = null,
            Func<string> ghTokenRunner = null)
        {
            string url = "https://api.github.com/repos/" + repository + "/releases?per_page=15";
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "User-Agent", "Psylaunch-Updater/1.0" },
                { "Accept", "application/vnd.github+json" },
            };
            string token = ResolveGitHubToken(env, ghTokenRunner);
            if (!string.IsNullOrEmpty(token) && IsGitHubApiUrl(url))
                headers["Authorization"] = "Bearer " + token;
            byte[] raw = FetchTrustedBytes(url, headers, fetcher);
            var list = MiniJson.Parse(Encoding.UTF8.GetString(raw)) as IList<object>;
            if (list == null) return null;
            return SelectLatestRelease(list, currentTag, assetPrefix, includePrereleases, repository);
        }

        public static string VerifyAndDownloadAsset(
            ReleaseUpdate update,
            ReleaseAsset asset,
            string destPath,
            string expectedSha256 = null,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null)
        {
            string expected = (expectedSha256 ?? asset.Sha256 ?? "").Trim().ToLowerInvariant();
            if (expected.Length == 0)
            {
                ReleaseAsset sums = null;
                foreach (var a in update.Assets)
                    if (string.Equals(a.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase)) { sums = a; break; }
                if (sums == null) throw new InvalidOperationException("Missing SHA256SUMS checksum manifest for release asset");
                byte[] sumsBytes = FetchTrustedBytes(sums.Url, null, fetcher);
                var map = ParseSha256Sums(Encoding.UTF8.GetString(sumsBytes));
                string found;
                if (map.TryGetValue(asset.Name, out found)) expected = found;
            }
            if (!Hex64Regex.IsMatch(expected))
                throw new InvalidOperationException("Missing valid SHA-256 digest for " + asset.Name);

            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string partPath = destPath + ".part";
            try
            {
                byte[] data = FetchTrustedBytes(asset.Url, null, fetcher);
                string actual;
                using (var sha = SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(data);
                    var sb = new StringBuilder(64);
                    for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2", CultureInfo.InvariantCulture));
                    actual = sb.ToString();
                }
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new InvalidOperationException("SHA-256 mismatch for " + asset.Name);
                File.WriteAllBytes(partPath, data);
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(partPath, destPath);
                return actual;
            }
            catch
            {
                if (File.Exists(partPath)) { try { File.Delete(partPath); } catch { } }
                throw;
            }
        }

        public static InstallMode DetectInstallMode(string installPath)
        {
            if (string.IsNullOrEmpty(installPath))
                return new InstallMode { CanSelfInstall = false, Mode = "open_release_page", Reason = "Install directory is unavailable." };
            try
            {
                string trimmed = installPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string checkDir = Directory.Exists(trimmed) ? trimmed : Path.GetDirectoryName(trimmed);
                if (string.IsNullOrEmpty(checkDir) || !Directory.Exists(checkDir))
                    return new InstallMode { CanSelfInstall = false, Mode = "open_release_page", Reason = "Install directory is unavailable." };
                string probe = Path.Combine(checkDir, ".psylaunch-write-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
                return new InstallMode { CanSelfInstall = true, Mode = "windows_installer", Reason = "" };
            }
            catch
            {
                return new InstallMode { CanSelfInstall = false, Mode = "open_release_page", Reason = "Install directory is read-only; open the release page to update." };
            }
        }
    }

    public sealed class InstallMode
    {
        public bool CanSelfInstall { get; set; }
        public string Mode { get; set; }
        public string Reason { get; set; }

        public InstallMode()
        {
            Mode = "open_release_page";
            Reason = "";
        }
    }

    public sealed class UpdateTransactionManager
    {
        public string DataDir { get; private set; }
        public string StatePath { get; private set; }

        public UpdateTransactionManager(string dataDir)
        {
            DataDir = dataDir ?? "";
            StatePath = Path.Combine(DataDir, "updates", "update-state.json");
        }

        Dictionary<string, object> Load()
        {
            if (!File.Exists(StatePath)) return new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                var parsed = MiniJson.Parse(File.ReadAllText(StatePath, Encoding.UTF8)) as IDictionary<string, object>;
                if (parsed == null)
                    return new Dictionary<string, object>(StringComparer.Ordinal) { { "status", "rollback_failed" }, { "lastError", "Update state file is not a JSON object." } };
                return new Dictionary<string, object>(parsed, StringComparer.Ordinal);
            }
            catch (Exception ex)
            {
                return new Dictionary<string, object>(StringComparer.Ordinal) { { "status", "rollback_failed" }, { "lastError", "Failed to read update state: " + ex.Message } };
            }
        }

        void Save(Dictionary<string, object> state)
        {
            AtomicFiles.WriteText(StatePath, MiniJson.Write(state, true));
        }

        static void CopyDirectoryRecursive(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), true);
            }
            foreach (string sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryRecursive(sub, Path.Combine(targetDir, Path.GetFileName(sub)));
            }
        }

        public void RecordPendingBootVerify(string version, string installPath, string backupPath, int maxBootAttempts = 2)
        {
            var state = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "status", "pending_boot_verify" },
                { "version", version ?? "" },
                { "installPath", installPath ?? "" },
                { "backupPath", backupPath ?? "" },
                { "bootAttempts", 0L },
                { "maxBootAttempts", (long)maxBootAttempts },
            };
            Save(state);
        }

        public string ApplyVerifiedInstallerUpdate(
            string verifiedInstallerExe,
            string installDir,
            string newVersion,
            Func<string, string[], int> runInstaller = null)
        {
            if (string.IsNullOrEmpty(verifiedInstallerExe))
                throw new ArgumentException("Installer path is required.", "verifiedInstallerExe");
            if (string.IsNullOrEmpty(installDir))
                throw new ArgumentException("Install directory is required.", "installDir");

            string fullInstall = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string backupDir = fullInstall + ".bak";
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
            if (Directory.Exists(fullInstall))
                CopyDirectoryRecursive(fullInstall, backupDir);

            RecordPendingBootVerify(newVersion, fullInstall, backupDir);

            string[] args = {
                "/VERYSILENT",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                "/DIR=\"" + fullInstall + "\"",
            };
            try
            {
                int rc;
                if (runInstaller != null)
                {
                    rc = runInstaller(verifiedInstallerExe, args);
                }
                else
                {
                    var psi = new ProcessStartInfo(verifiedInstallerExe, string.Join(" ", args))
                    {
                        WorkingDirectory = Path.GetDirectoryName(verifiedInstallerExe),
                        UseShellExecute = true,
                    };
                    using (var proc = Process.Start(psi))
                    {
                        if (proc == null) throw new InvalidOperationException("Failed to start update installer.");
                        proc.WaitForExit();
                        rc = proc.ExitCode;
                    }
                }
                if (rc != 0)
                    throw new InvalidOperationException("Update installer exited with code " + rc);
                return fullInstall;
            }
            catch (Exception ex)
            {
                bool rollbackOk = true;
                if (Directory.Exists(backupDir))
                {
                    try
                    {
                        if (Directory.Exists(fullInstall)) Directory.Delete(fullInstall, true);
                        Directory.Move(backupDir, fullInstall);
                    }
                    catch
                    {
                        rollbackOk = false;
                    }
                }
                var failedState = Load();
                failedState["status"] = rollbackOk ? "rolled_back" : "rollback_failed";
                failedState["lastError"] = ex.Message;
                Save(failedState);
                throw;
            }
        }

        const string OutOfProcessUpdateScript =
            "$ErrorActionPreference = 'Stop'\r\n" +
            "$planPath = $env:PSYLAUNCH_UPDATE_PLAN\r\n" +
            "if (-not $planPath -or -not (Test-Path -LiteralPath $planPath)) { exit 1 }\r\n" +
            "$plan = Get-Content -Raw -LiteralPath $planPath | ConvertFrom-Json\r\n" +
            "$exitCode = 1\r\n" +
            "$errText = ''\r\n" +
            "try {\r\n" +
            "  if ($plan.pid -gt 0) {\r\n" +
            "    $targetProc = Get-Process -Id ([int]$plan.pid) -ErrorAction SilentlyContinue\r\n" +
            "    if ($null -ne $targetProc -and -not $targetProc.WaitForExit(30000)) {\r\n" +
            "      throw 'Timed out waiting for launcher process to exit.'\r\n" +
            "    }\r\n" +
            "  }\r\n" +
            "  $safeDir = ([string]$plan.installDir).Replace('\"', '')\r\n" +
            "  $instArgs = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART \"/DIR=' + $safeDir + '\"'\r\n" +
            "  $proc = Start-Process -FilePath $plan.installerExe -ArgumentList $instArgs -Wait -PassThru\r\n" +
            "  if ($null -ne $proc) { $exitCode = $proc.ExitCode }\r\n" +
            "} catch {\r\n" +
            "  $errText = $_.Exception.Message\r\n" +
            "}\r\n" +
            "Remove-Item -LiteralPath $plan.installerExe -Force -ErrorAction SilentlyContinue\r\n" +
            "Remove-Item -LiteralPath $planPath -Force -ErrorAction SilentlyContinue\r\n" +
            "if ($exitCode -ne 0) {\r\n" +
            "  $status = 'rolled_back'\r\n" +
            "  if ($plan.backupDir -and (Test-Path -LiteralPath $plan.backupDir)) {\r\n" +
            "    try {\r\n" +
            "      if (Test-Path -LiteralPath $plan.installDir) { Remove-Item -LiteralPath $plan.installDir -Recurse -Force }\r\n" +
            "      Move-Item -LiteralPath $plan.backupDir -Destination $plan.installDir -Force\r\n" +
            "    } catch {\r\n" +
            "      $status = 'rollback_failed'\r\n" +
            "      $errText = $_.Exception.Message\r\n" +
            "    }\r\n" +
            "  } else {\r\n" +
            "    $status = 'rollback_failed'\r\n" +
            "  }\r\n" +
            "  $stateObj = @{ status = $status; version = [string]$plan.version; installPath = [string]$plan.installDir; backupPath = [string]$plan.backupDir; lastError = if ($errText) { $errText } else { 'Update installer exited with code ' + $exitCode } }\r\n" +
            "  $stateDir = Split-Path -Parent $plan.statePath\r\n" +
            "  if ($stateDir) { New-Item -ItemType Directory -Force -Path $stateDir | Out-Null }\r\n" +
            "  $stateObj | ConvertTo-Json | Set-Content -LiteralPath $plan.statePath -Encoding UTF8\r\n" +
            "}\r\n" +
            "if ($plan.relaunchExe -and (Test-Path -LiteralPath $plan.relaunchExe)) {\r\n" +
            "  if ($plan.relaunchArguments) {\r\n" +
            "    Start-Process -FilePath $plan.relaunchExe -ArgumentList $plan.relaunchArguments -WorkingDirectory $plan.installDir | Out-Null\r\n" +
            "  } else {\r\n" +
            "    Start-Process -FilePath $plan.relaunchExe -WorkingDirectory $plan.installDir | Out-Null\r\n" +
            "  }\r\n" +
            "}\r\n";

        public void ScheduleOutOfProcessInstallerUpdate(
            string verifiedInstallerExe,
            string installDir,
            string relaunchExe,
            IList<string> relaunchArgs,
            string newVersion,
            int waitForPid,
            Func<ProcessStartInfo, bool> launchHelper = null)
        {
            if (string.IsNullOrEmpty(verifiedInstallerExe))
                throw new ArgumentException("Installer path is required.", "verifiedInstallerExe");
            if (string.IsNullOrEmpty(installDir))
                throw new ArgumentException("Install directory is required.", "installDir");

            string fullInstall = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullInstaller = Path.GetFullPath(verifiedInstallerExe);
            string backupDir = fullInstall + ".bak";
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
            if (Directory.Exists(fullInstall))
                CopyDirectoryRecursive(fullInstall, backupDir);

            RecordPendingBootVerify(newVersion, fullInstall, backupDir);

            string updatesDir = Path.Combine(DataDir, "updates");
            string planPath = Path.Combine(updatesDir, "pending-apply.json");
            string scriptPath = Path.Combine(updatesDir, "apply-update.ps1");
            try
            {
                string joinedArgs = relaunchArgs != null && relaunchArgs.Count > 0 ? GameAdapterRunner.JoinQuotedArgs(relaunchArgs) : "";
                var plan = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "pid", (long)waitForPid },
                    { "installerExe", fullInstaller },
                    { "installDir", fullInstall },
                    { "backupDir", backupDir },
                    { "statePath", StatePath },
                    { "relaunchExe", relaunchExe ?? "" },
                    { "relaunchArguments", joinedArgs },
                    { "version", newVersion ?? "" },
                };
                AtomicFiles.WriteText(planPath, MiniJson.Write(plan, true));
                AtomicFiles.WriteText(scriptPath, OutOfProcessUpdateScript);
            }
            catch (Exception ex)
            {
                try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
                try { if (File.Exists(planPath)) File.Delete(planPath); } catch { }
                try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
                var failedState = Load();
                failedState["status"] = "failed";
                failedState["lastError"] = ex.Message;
                Save(failedState);
                throw;
            }

            string sysPs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            string psExe = File.Exists(sysPs) ? sysPs : "powershell.exe";
            var psi = new ProcessStartInfo(psExe, "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File " + GameAdapterRunner.JoinQuotedArgs(new[] { scriptPath }))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            psi.EnvironmentVariables["PSYLAUNCH_UPDATE_PLAN"] = planPath;

            Exception launchError = null;
            bool started = false;
            try
            {
                if (launchHelper != null)
                {
                    started = launchHelper(psi);
                }
                else
                {
                    using (var proc = Process.Start(psi))
                    {
                        started = proc != null;
                    }
                }
            }
            catch (Exception ex)
            {
                launchError = ex;
            }
            if (!started)
            {
                try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
                try { if (File.Exists(planPath)) File.Delete(planPath); } catch { }
                try { if (File.Exists(scriptPath)) File.Delete(scriptPath); } catch { }
                var failedState = Load();
                failedState["status"] = "failed";
                failedState["lastError"] = launchError != null ? launchError.Message : "Failed to launch updater helper process.";
                Save(failedState);
                throw new InvalidOperationException(failedState["lastError"].ToString(), launchError);
            }
        }

        public string OnStartupCheck()
        {
            var state = Load();
            object stObj;
            if (state.TryGetValue("status", out stObj) && string.Equals(stObj as string, "rollback_failed", StringComparison.Ordinal))
                return "rollback_failed";
            if (!state.TryGetValue("status", out stObj) || !string.Equals(stObj as string, "pending_boot_verify", StringComparison.Ordinal))
                return "none";
            object attObj, maxObj;
            long attempts = (state.TryGetValue("bootAttempts", out attObj) && MiniJson.IsNumber(attObj) ? Convert.ToInt64(attObj, CultureInfo.InvariantCulture) : 0L) + 1L;
            long maxAttempts = state.TryGetValue("maxBootAttempts", out maxObj) && MiniJson.IsNumber(maxObj) ? Convert.ToInt64(maxObj, CultureInfo.InvariantCulture) : 2L;
            state["bootAttempts"] = attempts;
            if (attempts >= maxAttempts)
            {
                object instObj, bakObj;
                string instPath = state.TryGetValue("installPath", out instObj) ? instObj as string : "";
                string bakPath = state.TryGetValue("backupPath", out bakObj) ? bakObj as string : "";
                if (string.IsNullOrEmpty(instPath) || string.IsNullOrEmpty(bakPath) || (!Directory.Exists(bakPath) && !File.Exists(bakPath)))
                {
                    state["status"] = "rollback_failed";
                    state["lastError"] = "Backup path missing during startup rollback.";
                    Save(state);
                    return "rollback_failed";
                }
                string failedPath = instPath + ".failed";
                try
                {
                    if (Directory.Exists(failedPath)) Directory.Delete(failedPath, true);
                    else if (File.Exists(failedPath)) File.Delete(failedPath);
                    if (Directory.Exists(instPath)) Directory.Move(instPath, failedPath);
                    else if (File.Exists(instPath)) File.Move(instPath, failedPath);
                    if (Directory.Exists(bakPath)) Directory.Move(bakPath, instPath);
                    else if (File.Exists(bakPath)) File.Move(bakPath, instPath);
                }
                catch (Exception ex)
                {
                    try
                    {
                        if (!Directory.Exists(instPath) && !File.Exists(instPath))
                        {
                            if (Directory.Exists(failedPath)) Directory.Move(failedPath, instPath);
                            else if (File.Exists(failedPath)) File.Move(failedPath, instPath);
                        }
                    }
                    catch { }
                    state["status"] = "rollback_failed";
                    state["lastError"] = ex.Message;
                    Save(state);
                    return "rollback_failed";
                }
                try
                {
                    if (Directory.Exists(failedPath)) Directory.Delete(failedPath, true);
                    else if (File.Exists(failedPath)) File.Delete(failedPath);
                }
                catch { }
                state["status"] = "rolled_back";
                state.Remove("lastError");
                Save(state);
                return "rolled_back";
            }
            Save(state);
            return "verifying";
        }

        public void MarkStartupHealthy()
        {
            var state = Load();
            object stObj;
            if (!state.TryGetValue("status", out stObj) || !string.Equals(stObj as string, "pending_boot_verify", StringComparison.Ordinal))
                return;
            object bakObj;
            string bakPath = state.TryGetValue("backupPath", out bakObj) ? bakObj as string : "";
            state["status"] = "healthy";
            Save(state);
            if (!string.IsNullOrEmpty(bakPath))
            {
                try
                {
                    if (Directory.Exists(bakPath)) Directory.Delete(bakPath, true);
                    else if (File.Exists(bakPath)) File.Delete(bakPath);
                }
                catch { }
            }
        }
    }
}
