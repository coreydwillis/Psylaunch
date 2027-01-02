// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
#if NET5_0_OR_GREATER || NETCOREAPP
using System.Net.Http;
using System.Threading;
#endif

namespace Psylaunch
{
    public sealed class ReleaseAsset
    {
        public string Name { get; set; }
        public string Url { get; set; }
        public string Sha256 { get; set; }
        public long Size { get; set; }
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

    public sealed class FetchHttpResult
    {
        public int StatusCode { get; set; }
        public byte[] Body { get; set; }
        public string FinalUrl { get; set; }
        public string ETag { get; set; }
        public long? RateLimitRemaining { get; set; }
        public long? RateLimitReset { get; set; }
        public long? RetryAfter { get; set; }

        public FetchHttpResult()
        {
            Body = new byte[0];
            FinalUrl = "";
            ETag = "";
        }
    }

    public sealed class UpdateCheckResult
    {
        public string Status { get; set; }
        public ReleaseUpdate Update { get; set; }
        public string ETag { get; set; }
        public string RateLimitResetUtc { get; set; }

        public UpdateCheckResult()
        {
            Status = "ok";
            ETag = "";
            RateLimitResetUtc = "";
        }
    }

    public static class SelfUpdater
    {
        public const long DefaultApiMaxBytes = 4L * 1024 * 1024;
        public const long DefaultMaxAssetBytes = 256L * 1024 * 1024;
        public const int DefaultStreamTimeoutMs = 60000;
        const int StreamChunkBytes = 65536;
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

        static readonly HashSet<string> WindowsReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        public static bool IsSafeAssetName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 255) return false;
            if (name == "." || name == "..") return false;
            if (!string.Equals(name, name.Trim(), StringComparison.Ordinal)) return false;
            if (name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal)) return false;
            for (int i = 0; i < name.Length; i++)
            {
                char ch = name[i];
                if (ch < 32 || ch == 127 || ch == '/' || ch == '\\' || ch == ':') return false;
            }
            int dot = name.IndexOf('.');
            string stem = dot >= 0 ? name.Substring(0, dot) : name;
            if (WindowsReservedNames.Contains(stem)) return false;
            return true;
        }

        public static string ValidateSafeAssetName(string name)
        {
            if (!IsSafeAssetName(name))
                throw new InvalidOperationException("Unsafe release asset filename rejected: " + (name ?? ""));
            return name;
        }

        public static string SafeAssetDownloadPath(string updatesDir, string assetName)
        {
            string safeName = ValidateSafeAssetName(assetName);
            if (string.IsNullOrEmpty(updatesDir))
                throw new InvalidOperationException("Updates directory is required.");
            Directory.CreateDirectory(updatesDir);
            string fullRoot = Path.GetFullPath(updatesDir);
            string contained = GameInstaller.ResolveContainedNoReparse(fullRoot, safeName);
            if (string.IsNullOrEmpty(contained))
                throw new InvalidOperationException("Release asset path escapes updates directory or uses a reparse point: " + safeName);
            return contained;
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
                        if (!IsSafeAssetName(n) || !IsTrustedGitHubUrl(dl)) continue;
                        string sha = null;
                        if (ad.TryGetValue("digest", out dObj) && dObj is string && ((string)dObj).StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        {
                            string cand = ((string)dObj).Substring(7).Trim().ToLowerInvariant();
                            if (Hex64Regex.IsMatch(cand)) sha = cand;
                        }
                        long size = 0;
                        object szObj;
                        if (ad.TryGetValue("size", out szObj) && MiniJson.IsNumber(szObj))
                        {
                            long parsedSz = Convert.ToInt64(szObj, CultureInfo.InvariantCulture);
                            if (parsedSz > 0) size = parsedSz;
                        }
                        assets.Add(new ReleaseAsset { Name = n, Url = dl, Sha256 = sha, Size = size });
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

        static long? ParseLongHeader(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            long val;
            return long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ? (long?)val : null;
        }

        static string GetHeaderValue(WebHeaderCollection headers, string key)
        {
            if (headers == null) return "";
            string val = headers[key];
            return val != null ? val.Trim() : "";
        }

#if NET5_0_OR_GREATER || NETCOREAPP
        static string GetHttpHeaderValue(System.Net.Http.Headers.HttpResponseHeaders headers, string key)
        {
            IEnumerable<string> vals;
            if (headers != null && headers.TryGetValues(key, out vals))
            {
                foreach (string v in vals)
                    if (!string.IsNullOrEmpty(v)) return v.Trim();
            }
            return "";
        }
#endif

        static byte[] ReadBoundedStream(Stream stream, long maxBytes)
        {
            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[StreamChunkBytes];
                int n;
                long total = 0;
                while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > maxBytes)
                        throw new InvalidOperationException("Update response exceeded maximum allowed size (" + maxBytes + " bytes).");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        static void StripAuthIfNotApi(string url, IDictionary<string, string> headers)
        {
            if (!IsGitHubApiUrl(url))
                headers.Remove("Authorization");
        }

        public static FetchHttpResult FetchTrustedHttp(
            string url,
            IDictionary<string, string> headers = null,
            int timeoutMs = 20000,
            long maxBytes = DefaultApiMaxBytes,
            Func<string, IDictionary<string, string>, FetchHttpResult> httpFetcher = null)
        {
            if (!IsTrustedGitHubUrl(url))
                throw new InvalidOperationException("Blocked untrusted update URL: " + url);
            var currentHeaders = headers != null
                ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "User-Agent", "Psylaunch-Updater/1.0" } };
            StripAuthIfNotApi(url, currentHeaders);
            if (httpFetcher != null)
            {
                var mocked = httpFetcher(url, currentHeaders);
                if (mocked == null || !IsTrustedGitHubUrl(mocked.FinalUrl))
                    throw new InvalidOperationException("Blocked untrusted redirect destination: " + (mocked == null ? "" : mocked.FinalUrl));
                if (mocked.Body != null && mocked.Body.LongLength > maxBytes)
                    throw new InvalidOperationException("Update response exceeded maximum allowed size (" + maxBytes + " bytes).");
                return mocked;
            }

            string current = url;
            for (int hop = 0; hop < 6; hop++)
            {
                if (!IsTrustedGitHubUrl(current))
                    throw new InvalidOperationException("Blocked untrusted redirect URL: " + current);
                StripAuthIfNotApi(current, currentHeaders);
#if NET5_0_OR_GREATER || NETCOREAPP
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, timeoutMs)) })
                using (var req = new HttpRequestMessage(HttpMethod.Get, current))
                {
                    foreach (var kv in currentHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    using (var resp = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        int code = (int)resp.StatusCode;
                        if (code >= 300 && code < 400 && resp.Headers.Location != null)
                        {
                            var next = new Uri(new Uri(current), resp.Headers.Location).AbsoluteUri;
                            if (!IsTrustedGitHubUrl(next))
                                throw new InvalidOperationException("Blocked untrusted redirect URL: " + next);
                            StripAuthIfNotApi(next, currentHeaders);
                            current = next;
                            continue;
                        }
                        string etag = GetHttpHeaderValue(resp.Headers, "ETag");
                        long? remaining = ParseLongHeader(GetHttpHeaderValue(resp.Headers, "X-RateLimit-Remaining"));
                        long? reset = ParseLongHeader(GetHttpHeaderValue(resp.Headers, "X-RateLimit-Reset"));
                        long? retryAfter = ParseLongHeader(GetHttpHeaderValue(resp.Headers, "Retry-After"));
                        if (code == 304 || code == 403 || code == 429)
                        {
                            return new FetchHttpResult
                            {
                                StatusCode = code,
                                Body = new byte[0],
                                FinalUrl = current,
                                ETag = etag,
                                RateLimitRemaining = remaining,
                                RateLimitReset = reset,
                                RetryAfter = retryAfter,
                            };
                        }
                        resp.EnsureSuccessStatusCode();
                        if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > maxBytes)
                            throw new InvalidOperationException("Update response exceeded maximum allowed size (" + maxBytes + " bytes).");
                        using (var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        {
                            return new FetchHttpResult
                            {
                                StatusCode = code,
                                Body = ReadBoundedStream(stream, maxBytes),
                                FinalUrl = current,
                                ETag = etag,
                                RateLimitRemaining = remaining,
                                RateLimitReset = reset,
                                RetryAfter = retryAfter,
                            };
                        }
                    }
                }
#else
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                var req = (HttpWebRequest)WebRequest.Create(current);
                req.AllowAutoRedirect = false;
                req.Timeout = Math.Max(1000, timeoutMs);
                req.ReadWriteTimeout = Math.Max(1000, timeoutMs);
                foreach (var kv in currentHeaders)
                {
                    if (string.Equals(kv.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = kv.Value;
                    else if (string.Equals(kv.Key, "Accept", StringComparison.OrdinalIgnoreCase)) req.Accept = kv.Value;
                    else req.Headers[kv.Key] = kv.Value;
                }
                HttpWebResponse resp = null;
                try
                {
                    resp = (HttpWebResponse)req.GetResponse();
                }
                catch (WebException wex)
                {
                    var errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        using (errResp)
                        {
                            int errCode = (int)errResp.StatusCode;
                            if (errCode == 304 || errCode == 403 || errCode == 429)
                            {
                                return new FetchHttpResult
                                {
                                    StatusCode = errCode,
                                    Body = new byte[0],
                                    FinalUrl = current,
                                    ETag = GetHeaderValue(errResp.Headers, "ETag"),
                                    RateLimitRemaining = ParseLongHeader(GetHeaderValue(errResp.Headers, "X-RateLimit-Remaining")),
                                    RateLimitReset = ParseLongHeader(GetHeaderValue(errResp.Headers, "X-RateLimit-Reset")),
                                    RetryAfter = ParseLongHeader(GetHeaderValue(errResp.Headers, "Retry-After")),
                                };
                            }
                        }
                    }
                    throw;
                }
                using (resp)
                {
                    int code = (int)resp.StatusCode;
                    if (code >= 300 && code < 400)
                    {
                        string loc = resp.Headers["Location"];
                        if (string.IsNullOrEmpty(loc)) throw new InvalidOperationException("Redirect missing Location header");
                        string next = new Uri(new Uri(current), loc).AbsoluteUri;
                        if (!IsTrustedGitHubUrl(next))
                            throw new InvalidOperationException("Blocked untrusted redirect URL: " + next);
                        StripAuthIfNotApi(next, currentHeaders);
                        current = next;
                        continue;
                    }
                    if (resp.ContentLength > maxBytes)
                        throw new InvalidOperationException("Update response exceeded maximum allowed size (" + maxBytes + " bytes).");
                    using (var stream = resp.GetResponseStream())
                    {
                        return new FetchHttpResult
                        {
                            StatusCode = code,
                            Body = ReadBoundedStream(stream, maxBytes),
                            FinalUrl = current,
                            ETag = GetHeaderValue(resp.Headers, "ETag"),
                            RateLimitRemaining = ParseLongHeader(GetHeaderValue(resp.Headers, "X-RateLimit-Remaining")),
                            RateLimitReset = ParseLongHeader(GetHeaderValue(resp.Headers, "X-RateLimit-Reset")),
                            RetryAfter = ParseLongHeader(GetHeaderValue(resp.Headers, "Retry-After")),
                        };
                    }
                }
#endif
            }
            throw new InvalidOperationException("Too many redirects while checking for updates");
        }

        static FetchResponse DefaultFetch(string url, IDictionary<string, string> headers, long maxBytes = DefaultApiMaxBytes)
        {
            var res = FetchTrustedHttp(url, headers, 20000, maxBytes, null);
            if (res.StatusCode >= 400)
                throw new InvalidOperationException("Update HTTP request failed with status " + res.StatusCode);
            return new FetchResponse { Body = res.Body, FinalUrl = res.FinalUrl };
        }

        public static byte[] FetchTrustedBytes(
            string url,
            IDictionary<string, string> headers = null,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null,
            long maxBytes = DefaultApiMaxBytes)
        {
            if (!IsTrustedGitHubUrl(url))
                throw new InvalidOperationException("Blocked untrusted update URL: " + url);
            var h = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "User-Agent", "Psylaunch-Updater/1.0" } };
            var resp = fetcher != null ? fetcher(url, h) : DefaultFetch(url, h, maxBytes);
            if (resp == null || !IsTrustedGitHubUrl(resp.FinalUrl))
                throw new InvalidOperationException("Blocked untrusted redirect destination: " + (resp == null ? "" : resp.FinalUrl));
            byte[] body = resp.Body ?? new byte[0];
            if (body.LongLength > maxBytes)
                throw new InvalidOperationException("Update response exceeded maximum allowed size (" + maxBytes + " bytes).");
            return body;
        }

        static string ComputeRateLimitResetUtc(FetchHttpResult res, DateTime nowUtc)
        {
            long waitSec = 300;
            if (res.RetryAfter.HasValue && res.RetryAfter.Value > 0)
            {
                waitSec = Math.Max(60L, Math.Min(3600L, res.RetryAfter.Value));
            }
            else if (res.RateLimitReset.HasValue && res.RateLimitReset.Value > 0)
            {
                DateTime epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                DateTime resetDt = epoch.AddSeconds(res.RateLimitReset.Value);
                double delta = (resetDt - nowUtc).TotalSeconds;
                waitSec = Math.Max(60L, Math.Min(3600L, (long)delta));
            }
            return nowUtc.AddSeconds(waitSec).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        }

        static IList<object> LoadReleasesCache(string cachePath, string repository)
        {
            if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath)) return null;
            try
            {
                var obj = MiniJson.Parse(File.ReadAllText(cachePath, Encoding.UTF8)) as IDictionary<string, object>;
                if (obj == null) return null;
                object repoObj, relObj;
                if (!obj.TryGetValue("repository", out repoObj) || !string.Equals(repoObj as string, repository, StringComparison.Ordinal))
                    return null;
                return obj.TryGetValue("releases", out relObj) ? relObj as IList<object> : null;
            }
            catch
            {
                return null;
            }
        }

        static void SaveReleasesCache(string cachePath, string repository, IList<object> releases)
        {
            if (string.IsNullOrEmpty(cachePath) || releases == null) return;
            try
            {
                var doc = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "repository", repository },
                    { "releases", releases },
                };
                AtomicFiles.WriteText(cachePath, MiniJson.Write(doc, true) + "\n");
            }
            catch { }
        }

        public static UpdateCheckResult CheckForUpdatesDetailed(
            string repository,
            string currentTag,
            string assetPrefix = "",
            bool includePrereleases = false,
            string etag = "",
            string rateLimitResetUtc = "",
            string cachePath = null,
            DateTime? nowUtc = null,
            Func<string, IDictionary<string, string>, FetchHttpResult> httpFetcher = null,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null,
            IDictionary<string, string> env = null,
            Func<string> ghTokenRunner = null)
        {
            DateTime now = nowUtc ?? DateTime.UtcNow;
            if (!string.IsNullOrEmpty(rateLimitResetUtc))
            {
                DateTime resetDt;
                if (DateTime.TryParse(rateLimitResetUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out resetDt) && resetDt > now)
                {
                    return new UpdateCheckResult { Status = "rate_limited", Update = null, ETag = etag ?? "", RateLimitResetUtc = rateLimitResetUtc };
                }
            }

            string url = "https://api.github.com/repos/" + repository + "/releases?per_page=15";
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "User-Agent", "Psylaunch-Updater/1.0" },
                { "Accept", "application/vnd.github+json" },
            };
            string token = ResolveGitHubToken(env, ghTokenRunner);
            if (!string.IsNullOrEmpty(token) && IsGitHubApiUrl(url))
                headers["Authorization"] = "Bearer " + token;

            var cached = LoadReleasesCache(cachePath, repository);
            if (!string.IsNullOrEmpty(etag) && cached != null)
                headers["If-None-Match"] = etag;

            if (httpFetcher == null && fetcher != null)
            {
                byte[] raw = FetchTrustedBytes(url, headers, fetcher);
                var list = MiniJson.Parse(Encoding.UTF8.GetString(raw)) as IList<object>;
                if (list == null)
                    return new UpdateCheckResult { Status = "ok", Update = null, ETag = etag ?? "" };
                SaveReleasesCache(cachePath, repository, list);
                return new UpdateCheckResult
                {
                    Status = "ok",
                    Update = SelectLatestRelease(list, currentTag, assetPrefix, includePrereleases, repository),
                    ETag = etag ?? "",
                };
            }

            var res = FetchTrustedHttp(url, headers, 20000, DefaultApiMaxBytes, httpFetcher);
            if (res.StatusCode == 304 && cached != null)
            {
                return new UpdateCheckResult
                {
                    Status = "not_modified",
                    Update = SelectLatestRelease(cached, currentTag, assetPrefix, includePrereleases, repository),
                    ETag = !string.IsNullOrEmpty(res.ETag) ? res.ETag : (etag ?? ""),
                };
            }
            if (res.StatusCode == 429 || (res.StatusCode == 403 && ((res.RateLimitRemaining.HasValue && res.RateLimitRemaining.Value == 0) || res.RetryAfter.HasValue)))
            {
                return new UpdateCheckResult
                {
                    Status = "rate_limited",
                    Update = null,
                    ETag = etag ?? "",
                    RateLimitResetUtc = ComputeRateLimitResetUtc(res, now),
                };
            }
            if (res.StatusCode >= 400)
                throw new InvalidOperationException("Update HTTP request failed with status " + res.StatusCode);

            var parsedList = MiniJson.Parse(Encoding.UTF8.GetString(res.Body ?? new byte[0])) as IList<object>;
            if (parsedList == null)
                return new UpdateCheckResult { Status = "ok", Update = null, ETag = !string.IsNullOrEmpty(res.ETag) ? res.ETag : (etag ?? "") };
            SaveReleasesCache(cachePath, repository, parsedList);
            return new UpdateCheckResult
            {
                Status = "ok",
                Update = SelectLatestRelease(parsedList, currentTag, assetPrefix, includePrereleases, repository),
                ETag = !string.IsNullOrEmpty(res.ETag) ? res.ETag : (etag ?? ""),
            };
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
            return CheckForUpdatesDetailed(
                repository,
                currentTag,
                assetPrefix,
                includePrereleases,
                "",
                "",
                null,
                null,
                null,
                fetcher,
                env,
                ghTokenRunner).Update;
        }

        static string FormatSha256Hex(byte[] hash)
        {
            var sb = new StringBuilder(64);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        public static Tuple<string, long> StreamTrustedFile(
            string url,
            string destPath,
            IDictionary<string, string> headers = null,
            long expectedSize = 0,
            long maxBytes = DefaultMaxAssetBytes,
            int readTimeoutMs = DefaultStreamTimeoutMs,
            Func<bool> isCanceled = null,
            Action<long, long> onProgress = null,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null)
        {
            if (!IsTrustedGitHubUrl(url))
                throw new InvalidOperationException("Blocked untrusted update URL: " + url);
            if (expectedSize > 0 && expectedSize > maxBytes)
                throw new InvalidOperationException("Asset size " + expectedSize + " exceeds maximum allowed size (" + maxBytes + " bytes).");
            if (isCanceled != null && isCanceled())
                throw new OperationCanceledException("Update canceled");

            var currentHeaders = headers != null
                ? new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "User-Agent", "Psylaunch-Updater/1.0" } };
            StripAuthIfNotApi(url, currentHeaders);

            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            long written = 0;
            try
            {
                if (fetcher != null)
                {
                    var mocked = fetcher(url, currentHeaders);
                    if (mocked == null || !IsTrustedGitHubUrl(mocked.FinalUrl))
                        throw new InvalidOperationException("Blocked untrusted redirect destination: " + (mocked == null ? "" : mocked.FinalUrl));
                    byte[] data = mocked.Body ?? new byte[0];
                    long total = expectedSize > 0 ? expectedSize : data.LongLength;
                    using (var sha = SHA256.Create())
                    using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int offset = 0;
                        while (offset < data.Length)
                        {
                            if (isCanceled != null && isCanceled())
                                throw new OperationCanceledException("Update canceled");
                            int count = Math.Min(StreamChunkBytes, data.Length - offset);
                            written += count;
                            if (written > maxBytes)
                                throw new InvalidOperationException("Update download exceeded maximum allowed size (" + maxBytes + " bytes).");
                            if (expectedSize > 0 && written > expectedSize)
                                throw new InvalidOperationException("Update download exceeded expected asset size (" + expectedSize + " bytes).");
                            fs.Write(data, offset, count);
                            sha.TransformBlock(data, offset, count, null, 0);
                            offset += count;
                            if (onProgress != null) onProgress(written, total);
                        }
                        sha.TransformFinalBlock(new byte[0], 0, 0);
                        if (expectedSize > 0 && written != expectedSize)
                            throw new InvalidOperationException("Asset size mismatch: expected " + expectedSize + ", got " + written);
                        return Tuple.Create(FormatSha256Hex(sha.Hash), written);
                    }
                }

                string current = url;
                for (int hop = 0; hop < 6; hop++)
                {
                    if (!IsTrustedGitHubUrl(current))
                        throw new InvalidOperationException("Blocked untrusted redirect URL: " + current);
                    StripAuthIfNotApi(current, currentHeaders);
#if NET5_0_OR_GREATER || NETCOREAPP
                    using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                    using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(30) })
                    using (var req = new HttpRequestMessage(HttpMethod.Get, current))
                    {
                        foreach (var kv in currentHeaders) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                        using (var hdrCts = new CancellationTokenSource(Math.Max(1000, readTimeoutMs)))
                        using (var resp = client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, hdrCts.Token).GetAwaiter().GetResult())
                        {
                            int code = (int)resp.StatusCode;
                            if (code >= 300 && code < 400 && resp.Headers.Location != null)
                            {
                                var next = new Uri(new Uri(current), resp.Headers.Location).AbsoluteUri;
                                if (!IsTrustedGitHubUrl(next))
                                    throw new InvalidOperationException("Blocked untrusted redirect URL: " + next);
                                StripAuthIfNotApi(next, currentHeaders);
                                current = next;
                                continue;
                            }
                            resp.EnsureSuccessStatusCode();
                            long? cl = resp.Content.Headers.ContentLength;
                            if (cl.HasValue && cl.Value > maxBytes)
                                throw new InvalidOperationException("Update download exceeded maximum allowed size (" + maxBytes + " bytes).");
                            long total = expectedSize > 0 ? expectedSize : (cl.HasValue && cl.Value > 0 ? cl.Value : 0);
                            using (var sha = SHA256.Create())
                            using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                            using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                            {
                                byte[] buf = new byte[StreamChunkBytes];
                                while (true)
                                {
                                    if (isCanceled != null && isCanceled())
                                        throw new OperationCanceledException("Update canceled");
                                    int n;
                                    using (var readCts = new CancellationTokenSource(Math.Max(1000, readTimeoutMs)))
                                    {
                                        n = src.ReadAsync(buf, 0, buf.Length, readCts.Token).GetAwaiter().GetResult();
                                    }
                                    if (n <= 0) break;
                                    written += n;
                                    if (written > maxBytes)
                                        throw new InvalidOperationException("Update download exceeded maximum allowed size (" + maxBytes + " bytes).");
                                    if (expectedSize > 0 && written > expectedSize)
                                        throw new InvalidOperationException("Update download exceeded expected asset size (" + expectedSize + " bytes).");
                                    fs.Write(buf, 0, n);
                                    sha.TransformBlock(buf, 0, n, null, 0);
                                    if (onProgress != null) onProgress(written, total);
                                }
                                sha.TransformFinalBlock(new byte[0], 0, 0);
                                if (expectedSize > 0 && written != expectedSize)
                                    throw new InvalidOperationException("Asset size mismatch: expected " + expectedSize + ", got " + written);
                                return Tuple.Create(FormatSha256Hex(sha.Hash), written);
                            }
                        }
                    }
#else
                    ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                    var req = (HttpWebRequest)WebRequest.Create(current);
                    req.AllowAutoRedirect = false;
                    req.Timeout = Math.Max(1000, readTimeoutMs);
                    req.ReadWriteTimeout = Math.Max(1000, readTimeoutMs);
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
                            StripAuthIfNotApi(next, currentHeaders);
                            current = next;
                            continue;
                        }
                        if (resp.ContentLength > maxBytes)
                            throw new InvalidOperationException("Update download exceeded maximum allowed size (" + maxBytes + " bytes).");
                        long total = expectedSize > 0 ? expectedSize : (resp.ContentLength > 0 ? resp.ContentLength : 0);
                        using (var sha = SHA256.Create())
                        using (var src = resp.GetResponseStream())
                        using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[StreamChunkBytes];
                            int n;
                            while ((n = src.Read(buf, 0, buf.Length)) > 0)
                            {
                                if (isCanceled != null && isCanceled())
                                    throw new OperationCanceledException("Update canceled");
                                written += n;
                                if (written > maxBytes)
                                    throw new InvalidOperationException("Update download exceeded maximum allowed size (" + maxBytes + " bytes).");
                                if (expectedSize > 0 && written > expectedSize)
                                    throw new InvalidOperationException("Update download exceeded expected asset size (" + expectedSize + " bytes).");
                                fs.Write(buf, 0, n);
                                sha.TransformBlock(buf, 0, n, null, 0);
                                if (onProgress != null) onProgress(written, total);
                            }
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            if (expectedSize > 0 && written != expectedSize)
                                throw new InvalidOperationException("Asset size mismatch: expected " + expectedSize + ", got " + written);
                            return Tuple.Create(FormatSha256Hex(sha.Hash), written);
                        }
                    }
#endif
                }
                throw new InvalidOperationException("Too many redirects while downloading update.");
            }
            catch
            {
                if (File.Exists(destPath)) { try { File.Delete(destPath); } catch { } }
                throw;
            }
        }

        public static string VerifyAndDownloadAsset(
            ReleaseUpdate update,
            ReleaseAsset asset,
            string destPath,
            string expectedSha256 = null,
            Func<string, IDictionary<string, string>, FetchResponse> fetcher = null,
            long maxBytes = DefaultMaxAssetBytes,
            int readTimeoutMs = DefaultStreamTimeoutMs,
            Func<bool> isCanceled = null,
            Action<long, long> onProgress = null)
        {
            ValidateSafeAssetName(asset.Name);
            string expected = (expectedSha256 ?? asset.Sha256 ?? "").Trim().ToLowerInvariant();
            if (expected.Length == 0)
            {
                ReleaseAsset sums = null;
                foreach (var a in update.Assets)
                    if (string.Equals(a.Name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase)) { sums = a; break; }
                if (sums == null) throw new InvalidOperationException("Missing SHA256SUMS checksum manifest for release asset");
                byte[] sumsBytes = FetchTrustedBytes(sums.Url, null, fetcher, DefaultApiMaxBytes);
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
                var result = StreamTrustedFile(asset.Url, partPath, null, asset.Size, maxBytes, readTimeoutMs, isCanceled, onProgress, fetcher);
                string actual = result.Item1;
                if (!string.Equals(actual, expected, StringComparison.Ordinal))
                    throw new InvalidOperationException("SHA-256 mismatch for " + asset.Name);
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

        public static string DetectWindowsPackageKind(string assetName, string configuredKind = "auto")
        {
            string cfg = (configuredKind ?? "auto").Trim().ToLowerInvariant();
            if (cfg == "inno" || cfg == "psylaunch_setup" || cfg == "portable_zip" || cfg == "portable_exe")
                return cfg;
            string low = (assetName ?? "").Trim().ToLowerInvariant();
            if (low.EndsWith(".zip", StringComparison.Ordinal))
                return "portable_zip";
            if (low.Contains("portable"))
                return "portable_exe";
            if (low.Contains("inno"))
                return "inno";
            if (low.Contains("setup") || low.Contains("installer"))
                return "psylaunch_setup";
            return "portable_exe";
        }

        public static string[] BuildWindowsInstallerArgs(string packageKind, string installDir, int waitForPid = 0, bool relaunch = false)
        {
            string cleanDir = (installDir ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace("\"", "");
            string kind = (packageKind ?? "inno").Trim().ToLowerInvariant();
            if (kind == "psylaunch_setup")
            {
                var list = new List<string>
                {
                    "/install",
                    "/silent",
                    "/keepshortcuts",
                    "/dir=\"" + cleanDir + "\"",
                };
                if (waitForPid > 0)
                    list.Add("/waitpid=" + waitForPid.ToString(CultureInfo.InvariantCulture));
                if (relaunch)
                    list.Add("/open");
                return list.ToArray();
            }
            return new[]
            {
                "/VERYSILENT",
                "/SUPPRESSMSGBOXES",
                "/NORESTART",
                "/DIR=\"" + cleanDir + "\"",
            };
        }

        static ushort ReadU16LE(byte[] buf, int offset)
        {
            return (ushort)(buf[offset] | (buf[offset + 1] << 8));
        }

        static uint ReadU32LE(byte[] buf, int offset)
        {
            return (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
        }

        public static void SafeExtractZipArchive(string zipPath, string destDir, long maxExtractedBytes = 512L * 1024 * 1024)
        {
            if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
                throw new FileNotFoundException("Update zip archive not found.", zipPath);
            if (string.IsNullOrEmpty(destDir))
                throw new ArgumentException("Destination directory is required.", "destDir");
            Directory.CreateDirectory(destDir);
            string fullRoot = Path.GetFullPath(destDir);

            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long len = fs.Length;
                if (len < 22)
                    throw new InvalidOperationException("Invalid zip archive (too small).");
                int tailSize = (int)Math.Min(len, 65557L);
                byte[] tail = new byte[tailSize];
                fs.Seek(len - tailSize, SeekOrigin.Begin);
                int tailRead = 0;
                while (tailRead < tailSize)
                {
                    int n = fs.Read(tail, tailRead, tailSize - tailRead);
                    if (n <= 0) break;
                    tailRead += n;
                }
                int eocdPos = -1;
                for (int i = tailRead - 22; i >= 0; i--)
                {
                    if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06)
                    {
                        eocdPos = i;
                        break;
                    }
                }
                if (eocdPos < 0)
                    throw new InvalidOperationException("Invalid zip archive (missing end of central directory).");
                ushort totalEntries = ReadU16LE(tail, eocdPos + 10);
                uint cdSize = ReadU32LE(tail, eocdPos + 12);
                uint cdOffset = ReadU32LE(tail, eocdPos + 16);
                if (cdOffset == 0xffffffffu || cdSize == 0xffffffffu || totalEntries == 0xffff)
                    throw new InvalidOperationException("ZIP64 archives are not supported by built-in extractor.");
                if ((long)cdOffset + (long)cdSize > len)
                    throw new InvalidOperationException("Invalid zip central directory bounds.");

                byte[] cd = new byte[cdSize];
                fs.Seek(cdOffset, SeekOrigin.Begin);
                int cdRead = 0;
                while (cdRead < cd.Length)
                {
                    int n = fs.Read(cd, cdRead, cd.Length - cdRead);
                    if (n <= 0) throw new InvalidOperationException("Truncated zip central directory.");
                    cdRead += n;
                }

                long extractedTotal = 0;
                int pos = 0;
                var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int idx = 0; idx < totalEntries; idx++)
                {
                    if (pos + 46 > cd.Length || ReadU32LE(cd, pos) != 0x02014b50u)
                        throw new InvalidOperationException("Corrupt zip central directory entry.");
                    ushort flags = ReadU16LE(cd, pos + 8);
                    ushort method = ReadU16LE(cd, pos + 10);
                    uint compSize = ReadU32LE(cd, pos + 20);
                    uint uncompSize = ReadU32LE(cd, pos + 24);
                    ushort nameLen = ReadU16LE(cd, pos + 28);
                    ushort extraLen = ReadU16LE(cd, pos + 30);
                    ushort commentLen = ReadU16LE(cd, pos + 32);
                    uint externalAttr = ReadU32LE(cd, pos + 38);
                    uint localOffset = ReadU32LE(cd, pos + 42);
                    if (compSize == 0xffffffffu || uncompSize == 0xffffffffu || localOffset == 0xffffffffu)
                        throw new InvalidOperationException("ZIP64 archives are not supported by built-in extractor.");
                    int entryEnd = pos + 46 + nameLen + extraLen + commentLen;
                    if (entryEnd > cd.Length)
                        throw new InvalidOperationException("Truncated zip central directory metadata.");

                    int extraStart = pos + 46 + nameLen;
                    int extraEnd = extraStart + extraLen;
                    int epos = extraStart;
                    while (epos + 4 <= extraEnd)
                    {
                        ushort hdrId = ReadU16LE(cd, epos);
                        ushort dataSz = ReadU16LE(cd, epos + 2);
                        if (epos + 4 + dataSz > extraEnd) break;
                        if (hdrId == 0x0001)
                            throw new InvalidOperationException("ZIP64 archives are not supported by built-in extractor.");
                        epos += 4 + dataSz;
                    }

                    bool utf8 = (flags & 0x0800) != 0;
                    string entryName = (utf8 ? Encoding.UTF8 : Encoding.ASCII).GetString(cd, pos + 46, nameLen).Replace('\\', '/');
                    pos = entryEnd;

                    if ((flags & 0x0001) != 0)
                        throw new InvalidOperationException("Encrypted zip entries are not supported: " + entryName);
                    uint unixType = (externalAttr >> 16) & 0xF000u;
                    if (unixType == 0xA000u)
                        throw new InvalidOperationException("Symlink zip entries are not allowed: " + entryName);

                    if (string.IsNullOrEmpty(entryName)) continue;
                    bool isDir = entryName.EndsWith("/", StringComparison.Ordinal);
                    string trimmedName = isDir ? entryName.TrimEnd('/') : entryName;
                    if (string.IsNullOrEmpty(trimmedName)) continue;

                    if (StagedAddonInstaller.IsUnsafeRelativePath(trimmedName))
                        throw new InvalidOperationException("Unsafe archive path rejected: " + entryName);

                    string validated = GameInstaller.ValidateArchiveEntryPath(fullRoot, trimmedName);
                    string contained = GameInstaller.ResolveContainedNoReparse(fullRoot, trimmedName);
                    if (string.IsNullOrEmpty(contained))
                        throw new InvalidOperationException("Unsafe archive path or reparse point rejected: " + entryName);

                    if (isDir)
                    {
                        Directory.CreateDirectory(validated);
                        continue;
                    }

                    if (!seenPaths.Add(trimmedName))
                        throw new InvalidOperationException("Duplicate zip entry path rejected: " + entryName);

                    if (method != 0 && method != 8)
                        throw new InvalidOperationException("Unsupported zip compression method (" + method + ") for " + entryName);
                    if (extractedTotal + uncompSize > maxExtractedBytes)
                        throw new InvalidOperationException("Zip archive exceeds maximum extracted size (" + maxExtractedBytes + " bytes).");

                    string parentDir = Path.GetDirectoryName(validated);
                    if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

                    fs.Seek(localOffset, SeekOrigin.Begin);
                    byte[] lh = new byte[30];
                    int lhRead = 0;
                    while (lhRead < 30)
                    {
                        int n = fs.Read(lh, lhRead, 30 - lhRead);
                        if (n <= 0) throw new InvalidOperationException("Truncated zip local header.");
                        lhRead += n;
                    }
                    if (ReadU32LE(lh, 0) != 0x04034b50u)
                        throw new InvalidOperationException("Corrupt zip local header for " + entryName);
                    ushort lhFlags = ReadU16LE(lh, 6);
                    if ((lhFlags & 0x0001) != 0)
                        throw new InvalidOperationException("Encrypted zip entries are not supported: " + entryName);
                    ushort lhNameLen = ReadU16LE(lh, 26);
                    ushort lhExtraLen = ReadU16LE(lh, 28);
                    long dataPos = (long)localOffset + 30L + lhNameLen + lhExtraLen;
                    if (dataPos + compSize > len)
                        throw new InvalidOperationException("Zip entry exceeds archive bounds: " + entryName);
                    fs.Seek(dataPos, SeekOrigin.Begin);

                    byte[] compData = new byte[compSize];
                    int compRead = 0;
                    while (compRead < compData.Length)
                    {
                        int n = fs.Read(compData, compRead, compData.Length - compRead);
                        if (n <= 0) throw new InvalidOperationException("Truncated zip entry payload: " + entryName);
                        compRead += n;
                    }

                    long entryWritten = 0;
                    using (var outFs = new FileStream(validated, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        if (method == 0)
                        {
                            outFs.Write(compData, 0, compData.Length);
                            entryWritten = compData.Length;
                            extractedTotal += entryWritten;
                            if (extractedTotal > maxExtractedBytes)
                                throw new InvalidOperationException("Zip archive exceeds maximum extracted size (" + maxExtractedBytes + " bytes).");
                        }
                        else
                        {
                            using (var compMs = new MemoryStream(compData))
                            using (var ds = new DeflateStream(compMs, CompressionMode.Decompress))
                            {
                                byte[] buf = new byte[StreamChunkBytes];
                                int n;
                                while ((n = ds.Read(buf, 0, buf.Length)) > 0)
                                {
                                    entryWritten += n;
                                    extractedTotal += n;
                                    if (extractedTotal > maxExtractedBytes)
                                        throw new InvalidOperationException("Zip archive exceeds maximum extracted size (" + maxExtractedBytes + " bytes).");
                                    outFs.Write(buf, 0, n);
                                }
                            }
                        }
                    }
                    if (uncompSize > 0 && entryWritten != uncompSize)
                        throw new InvalidOperationException("Zip entry uncompressed size mismatch: " + entryName);
                }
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

        static bool TryRollbackDirectory(string fullInstall, string backupDir)
        {
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir))
                return false;
            string failedDir = fullInstall + ".failed";
            try
            {
                if (Directory.Exists(failedDir)) Directory.Delete(failedDir, true);
                if (Directory.Exists(fullInstall)) Directory.Move(fullInstall, failedDir);
                Directory.Move(backupDir, fullInstall);
                try { if (Directory.Exists(failedDir)) Directory.Delete(failedDir, true); } catch { }
                return true;
            }
            catch
            {
                try
                {
                    if (!Directory.Exists(fullInstall) && Directory.Exists(failedDir))
                        Directory.Move(failedDir, fullInstall);
                }
                catch { }
                return false;
            }
        }

        static void ApplyPackagePayload(
            string packageKind,
            string verifiedPackagePath,
            string fullInstall,
            string targetExe,
            Func<string, string[], int> runInstaller)
        {
            string kind = SelfUpdater.DetectWindowsPackageKind(verifiedPackagePath, packageKind);
            if (kind == "portable_zip")
            {
                string parentDir = Path.GetDirectoryName(fullInstall);
                if (string.IsNullOrEmpty(parentDir))
                    throw new InvalidOperationException("Cannot determine parent directory for install path: " + fullInstall);
                Directory.CreateDirectory(parentDir);
                string stagingDir = fullInstall + ".staging-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                string failedDir = fullInstall + ".swapold-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                try
                {
                    SelfUpdater.SafeExtractZipArchive(verifiedPackagePath, stagingDir);
                    string[] topDirs = Directory.GetDirectories(stagingDir);
                    string[] topFiles = Directory.GetFiles(stagingDir);
                    string sourceDir = (topDirs.Length == 1 && topFiles.Length == 0) ? topDirs[0] : stagingDir;
                    bool movedOld = false;
                    if (Directory.Exists(fullInstall))
                    {
                        Directory.Move(fullInstall, failedDir);
                        movedOld = true;
                    }
                    try
                    {
                        Directory.Move(sourceDir, fullInstall);
                    }
                    catch
                    {
                        if (movedOld && !Directory.Exists(fullInstall) && Directory.Exists(failedDir))
                        {
                            try { Directory.Move(failedDir, fullInstall); } catch { }
                        }
                        throw;
                    }
                    try { if (Directory.Exists(failedDir)) Directory.Delete(failedDir, true); } catch { }
                }
                finally
                {
                    try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, true); } catch { }
                }
                return;
            }

            if (kind == "portable_exe")
            {
                Directory.CreateDirectory(fullInstall);
                string destExe = "";
                if (!string.IsNullOrEmpty(targetExe))
                {
                    string candidate = Path.GetFullPath(targetExe);
                    string rootPrefix = fullInstall.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                        destExe = candidate;
                }
                if (string.IsNullOrEmpty(destExe))
                {
                    string[] existingExes = Directory.GetFiles(fullInstall, "*.exe");
                    if (existingExes.Length == 1)
                        destExe = existingExes[0];
                    else
                        destExe = Path.Combine(fullInstall, Path.GetFileName(verifiedPackagePath));
                }
                string destParent = Path.GetDirectoryName(destExe);
                if (!string.IsNullOrEmpty(destParent)) Directory.CreateDirectory(destParent);
                string tempNew = destExe + ".new-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                try
                {
                    File.Copy(verifiedPackagePath, tempNew, true);
                    if (File.Exists(destExe)) File.Delete(destExe);
                    File.Move(tempNew, destExe);
                }
                finally
                {
                    try { if (File.Exists(tempNew)) File.Delete(tempNew); } catch { }
                }
                return;
            }

            string[] args = SelfUpdater.BuildWindowsInstallerArgs(kind, fullInstall, 0, false);
            int rc;
            if (runInstaller != null)
            {
                rc = runInstaller(verifiedPackagePath, args);
            }
            else
            {
                var psi = new ProcessStartInfo(verifiedPackagePath, string.Join(" ", args))
                {
                    WorkingDirectory = Path.GetDirectoryName(verifiedPackagePath),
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
        }

        public string ApplyVerifiedInstallerUpdate(
            string verifiedInstallerExe,
            string installDir,
            string newVersion,
            Func<string, string[], int> runInstaller = null,
            string packageKind = "auto",
            string targetExe = null)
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

            try
            {
                ApplyPackagePayload(packageKind, verifiedInstallerExe, fullInstall, targetExe, runInstaller);
                return fullInstall;
            }
            catch (Exception ex)
            {
                bool rollbackOk = TryRollbackDirectory(fullInstall, backupDir);
                var failedState = Load();
                failedState["status"] = rollbackOk ? "rolled_back" : "rollback_failed";
                failedState["lastError"] = ex.Message;
                Save(failedState);
                throw;
            }
        }

        public void ScheduleOutOfProcessInstallerUpdate(
            string verifiedInstallerExe,
            string installDir,
            string relaunchExe,
            IList<string> relaunchArgs,
            string newVersion,
            int waitForPid,
            Func<ProcessStartInfo, bool> launchHelper = null,
            string packageKind = "auto")
        {
            if (string.IsNullOrEmpty(verifiedInstallerExe))
                throw new ArgumentException("Installer path is required.", "verifiedInstallerExe");
            if (string.IsNullOrEmpty(installDir))
                throw new ArgumentException("Install directory is required.", "installDir");

            string fullInstall = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullInstaller = Path.GetFullPath(verifiedInstallerExe);
            string resolvedKind = SelfUpdater.DetectWindowsPackageKind(fullInstaller, packageKind);
            string backupDir = fullInstall + ".bak";
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
            if (Directory.Exists(fullInstall))
                CopyDirectoryRecursive(fullInstall, backupDir);

            RecordPendingBootVerify(newVersion, fullInstall, backupDir);

            string updatesDir = Path.Combine(DataDir, "updates");
            string planPath = Path.Combine(updatesDir, "pending-apply.json");
            string helperExe = "";
            string copiedHelper = "";
            try
            {
                Directory.CreateDirectory(updatesDir);
                string sourceExe = relaunchExe ?? "";
                if (string.IsNullOrEmpty(sourceExe) || !File.Exists(sourceExe))
                {
                    try
                    {
                        string currentExe = Process.GetCurrentProcess().MainModule.FileName;
                        if (!string.IsNullOrEmpty(currentExe) && File.Exists(currentExe))
                            sourceExe = currentExe;
                    }
                    catch { }
                }
                if (!string.IsNullOrEmpty(sourceExe) && File.Exists(sourceExe))
                {
                    copiedHelper = Path.Combine(updatesDir, "psylaunch-updater-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".exe");
                    File.Copy(sourceExe, copiedHelper, true);
                    string srcConfig = sourceExe + ".config";
                    if (File.Exists(srcConfig))
                        File.Copy(srcConfig, copiedHelper + ".config", true);
                    helperExe = copiedHelper;
                }
                else
                {
                    helperExe = relaunchExe ?? "";
                }

                string joinedArgs = relaunchArgs != null && relaunchArgs.Count > 0 ? GameAdapterRunner.JoinQuotedArgs(relaunchArgs) : "";
                var plan = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "pid", (long)waitForPid },
                    { "installerExe", fullInstaller },
                    { "packageKind", resolvedKind },
                    { "installDir", fullInstall },
                    { "backupDir", backupDir },
                    { "statePath", StatePath },
                    { "relaunchExe", relaunchExe ?? "" },
                    { "relaunchArguments", joinedArgs },
                    { "version", newVersion ?? "" },
                };
                AtomicFiles.WriteText(planPath, MiniJson.Write(plan, true));
            }
            catch (Exception ex)
            {
                try { if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true); } catch { }
                try { if (File.Exists(planPath)) File.Delete(planPath); } catch { }
                try { if (!string.IsNullOrEmpty(copiedHelper) && File.Exists(copiedHelper)) File.Delete(copiedHelper); } catch { }
                try { if (!string.IsNullOrEmpty(copiedHelper) && File.Exists(copiedHelper + ".config")) File.Delete(copiedHelper + ".config"); } catch { }
                var failedState = Load();
                failedState["status"] = "failed";
                failedState["lastError"] = ex.Message;
                Save(failedState);
                throw;
            }

            var psi = new ProcessStartInfo(helperExe, "--apply-update-plan " + GameAdapterRunner.JoinQuotedArgs(new[] { planPath }))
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
                try { if (!string.IsNullOrEmpty(copiedHelper) && File.Exists(copiedHelper)) File.Delete(copiedHelper); } catch { }
                try { if (!string.IsNullOrEmpty(copiedHelper) && File.Exists(copiedHelper + ".config")) File.Delete(copiedHelper + ".config"); } catch { }
                var failedState = Load();
                failedState["status"] = "failed";
                failedState["lastError"] = launchError != null ? launchError.Message : "Failed to launch updater helper process.";
                Save(failedState);
                throw new InvalidOperationException(failedState["lastError"].ToString(), launchError);
            }
        }

        static string GetPlanString(IDictionary<string, object> plan, string key)
        {
            object obj;
            return plan.TryGetValue(key, out obj) && obj is string ? (string)obj : "";
        }

        public static bool ExecuteUpdatePlan(
            string planPath,
            Func<string, string[], int> runInstaller = null,
            Action<ProcessStartInfo> relaunchRunner = null,
            Action<int> waitForPidRunner = null)
        {
            if (string.IsNullOrEmpty(planPath) || !File.Exists(planPath))
                return false;
            IDictionary<string, object> plan;
            try
            {
                plan = MiniJson.Parse(File.ReadAllText(planPath, Encoding.UTF8)) as IDictionary<string, object>;
            }
            catch
            {
                return false;
            }
            if (plan == null)
                return false;

            object pidObj;
            int waitPid = plan.TryGetValue("pid", out pidObj) && MiniJson.IsNumber(pidObj) ? Convert.ToInt32(pidObj, CultureInfo.InvariantCulture) : 0;
            string installerExe = GetPlanString(plan, "installerExe");
            string packageKind = GetPlanString(plan, "packageKind");
            string installDir = GetPlanString(plan, "installDir");
            string backupDir = GetPlanString(plan, "backupDir");
            string statePath = GetPlanString(plan, "statePath");
            string relaunchExe = GetPlanString(plan, "relaunchExe");
            string relaunchArgs = GetPlanString(plan, "relaunchArguments");
            string version = GetPlanString(plan, "version");

            if (string.IsNullOrEmpty(installerExe) || string.IsNullOrEmpty(installDir))
            {
                try { File.Delete(planPath); } catch { }
                return false;
            }

            string fullInstall = Path.GetFullPath(installDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool ok = false;
            string errText = "";
            try
            {
                if (waitPid > 0)
                {
                    if (waitForPidRunner != null)
                    {
                        waitForPidRunner(waitPid);
                    }
                    else
                    {
                        try
                        {
                            using (var targetProc = Process.GetProcessById(waitPid))
                            {
                                if (!targetProc.WaitForExit(30000))
                                    throw new TimeoutException("Timed out waiting for launcher process to exit.");
                            }
                        }
                        catch (ArgumentException)
                        {
                            // Target process already exited.
                        }
                    }
                }
                ApplyPackagePayload(packageKind, installerExe, fullInstall, relaunchExe, runInstaller);
                ok = true;
            }
            catch (Exception ex)
            {
                errText = ex.Message;
            }
            finally
            {
                try { if (File.Exists(installerExe)) File.Delete(installerExe); } catch { }
                try { if (File.Exists(planPath)) File.Delete(planPath); } catch { }
            }

            if (!ok)
            {
                bool rollbackOk = TryRollbackDirectory(fullInstall, backupDir);
                if (!string.IsNullOrEmpty(statePath))
                {
                    try
                    {
                        var failedState = new Dictionary<string, object>(StringComparer.Ordinal)
                        {
                            { "status", rollbackOk ? "rolled_back" : "rollback_failed" },
                            { "version", version },
                            { "installPath", fullInstall },
                            { "backupPath", backupDir },
                            { "lastError", string.IsNullOrEmpty(errText) ? "Update apply failed." : errText },
                        };
                        AtomicFiles.WriteText(statePath, MiniJson.Write(failedState, true));
                    }
                    catch { }
                }
            }

            if (!string.IsNullOrEmpty(relaunchExe) && (relaunchRunner != null || File.Exists(relaunchExe)))
            {
                var psi = new ProcessStartInfo(relaunchExe, relaunchArgs ?? "")
                {
                    WorkingDirectory = Directory.Exists(fullInstall) ? fullInstall : Path.GetTempPath(),
                    UseShellExecute = false,
                };
                try
                {
                    if (relaunchRunner != null)
                        relaunchRunner(psi);
                    else
                        using (var p = Process.Start(psi)) { }
                }
                catch { }
            }
            return ok;
        }

        public void CleanupStaleHelpers()
        {
            string updatesDir = Path.Combine(DataDir, "updates");
            if (!Directory.Exists(updatesDir))
                return;
            string currentExe = "";
            try { currentExe = Path.GetFullPath(Process.GetCurrentProcess().MainModule.FileName); } catch { }
            try
            {
                foreach (string path in Directory.GetFiles(updatesDir, "psylaunch-updater-*.exe*"))
                {
                    try
                    {
                        string fullPath = Path.GetFullPath(path);
                        if (!string.IsNullOrEmpty(currentExe) &&
                            (string.Equals(fullPath, currentExe, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(fullPath, currentExe + ".config", StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }
                        File.Delete(fullPath);
                    }
                    catch { }
                }
            }
            catch { }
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
