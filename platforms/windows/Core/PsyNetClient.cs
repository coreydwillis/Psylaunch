using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Psylaunch
{
    public sealed class PsyNetEndpoint
    {
        public string Host { get; set; }
        public int Port { get; set; }
        public string Source { get; set; }
        public bool IsCustom { get; set; }

        public string Formatted
        {
            get { return PsyNetClient.FormatHostPort(Host, Port); }
        }
    }

    public sealed class PsyNetLobby
    {
        public string Code { get; set; }
        public string HostIp { get; set; }
        public int Port { get; set; }
        public int Players { get; set; }
        public int MaxPlayers { get; set; }
        public string Mode { get; set; }
        public string Level { get; set; }
        public string HostName { get; set; }
        public bool HasPassword { get; set; }
        public string ServerName { get; set; }
        public long Version { get; set; }
        public int? PingMs { get; set; }
        public bool IsCompatible { get; set; }
        public bool IsLan { get; set; }

        public PsyNetLobby()
        {
            IsCompatible = true;
        }
    }

    public sealed class PsyNetListResult
    {
        public bool Ok { get; set; }
        public List<PsyNetLobby> Lobbies { get; set; }
        public int ExpectedCount { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorStringKey { get; set; }
        public string MinVersion { get; set; }
        public bool Retried { get; set; }

        public PsyNetListResult()
        {
            Lobbies = new List<PsyNetLobby>();
        }
    }

    public sealed class PsyNetPingResult
    {
        public bool Ok { get; set; }
        public int LatencyMs { get; set; }
        public int PublicRooms { get; set; }
        public int TotalRooms { get; set; }
        public string ServerName { get; set; }
        public string Motd { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorStringKey { get; set; }

        public PsyNetPingResult()
        {
            ServerName = string.Empty;
            Motd = string.Empty;
        }
    }

    public sealed class PsyNetLookupResult
    {
        public bool Ok { get; set; }
        public PsyNetLobby Lobby { get; set; }
        public string RoomGame { get; set; }
        public int LatencyMs { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorStringKey { get; set; }
        public string MinVersion { get; set; }

        public PsyNetLookupResult()
        {
            RoomGame = string.Empty;
        }
    }

    public sealed class UdpPortCheckResult
    {
        public bool Available { get; set; }
        public int Port { get; set; }
        public string ErrorCode { get; set; }
        public string Detail { get; set; }

        public UdpPortCheckResult()
        {
            Detail = string.Empty;
        }
    }

    public sealed class HostProbeResult
    {
        public bool Reachable { get; set; }
        public string StatusCode { get; set; }
        public int LatencyMs { get; set; }
        public string ResponseHex { get; set; }
        public string Detail { get; set; }

        public HostProbeResult()
        {
            StatusCode = "unreachable";
            ResponseHex = string.Empty;
            Detail = string.Empty;
        }
    }

    public sealed class PsyNetInvite
    {
        public string Code { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public string Fingerprint { get; set; }
        public string Scheme { get; set; }

        public string Server
        {
            get { return PsyNetClient.FormatHostPort(Host, Port); }
        }
    }

    public sealed class PsyNetParsedPacket
    {
        public string Kind { get; set; }
        public string Token { get; set; }
        public PsyNetLobby Lobby { get; set; }
        public int Count { get; set; }
        public int PublicRooms { get; set; }
        public int TotalRooms { get; set; }
        public string ServerName { get; set; }
        public string Motd { get; set; }
        public string RoomCode { get; set; }
        public string Game { get; set; }
        public string MinVersion { get; set; }
        public string RawKind { get; set; }
    }

    public static class PsyNetClient
    {
        public const string ProtocolPrefix = "PSYRELAY1";
        public const int DefaultPort = 27779;
        public const int MaxPacketBytes = 512;
        public const int MaxInviteLength = 512;
        public const int MaxRooms = 64;
        public const string ServerFilename = "psynet.txt";

        private static readonly Regex GameIdRegex = new Regex("^[a-z0-9_-]{1,16}$", RegexOptions.Compiled);
        private static readonly Regex TokenRegex = new Regex("^[0-9]{1,20}-[0-9]{1,20}$", RegexOptions.Compiled);
        private static readonly Regex RoomCodeRegex = new Regex("^[A-Za-z0-9_-]{1,32}$", RegexOptions.Compiled);
        private static readonly Regex SchemeRegex = new Regex("^[a-z][a-z0-9+.-]{0,31}$", RegexOptions.Compiled);
        private static readonly Regex FingerprintRegex = new Regex("^[A-Za-z0-9:_-]{1,128}$", RegexOptions.Compiled);
        private static readonly Regex HostRegex = new Regex("^[A-Za-z0-9.-]{1,253}$", RegexOptions.Compiled);
        private static readonly Regex Ipv6HostRegex = new Regex("^[0-9A-Fa-f:]{2,45}$", RegexOptions.Compiled);
        private static readonly Regex HexBytesRegex = new Regex("^(?:[0-9a-fA-F]{2})+$", RegexOptions.Compiled);
        private static readonly Regex LanPrefixRegex = new Regex("^[A-Z0-9_-]{2,32}$", RegexOptions.Compiled);

        private static bool IsBidiChar(char ch)
        {
            int code = (int)ch;
            if (code == 0x061C || code == 0x200E || code == 0x200F)
            {
                return true;
            }
            if (code >= 0x202A && code <= 0x202E)
            {
                return true;
            }
            if (code >= 0x2066 && code <= 0x2069)
            {
                return true;
            }
            return false;
        }

        public static string SanitizeText(string value, int maxLen = 64)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }
            var sb = new StringBuilder(Math.Min(value.Length, maxLen));
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                int code = (int)ch;
                if (code < 0x20 || code == 0x7F || IsBidiChar(ch))
                {
                    continue;
                }
                sb.Append(ch);
                if (sb.Length >= maxLen)
                {
                    break;
                }
            }
            return sb.ToString().Trim();
        }

        private static string SanitizeUtf8Exact(string value, int maxBytes)
        {
            string cleaned = SanitizeText(value, maxBytes * 2);
            if (Encoding.UTF8.GetByteCount(cleaned) > maxBytes)
            {
                return null;
            }
            return cleaned;
        }

        public static string FormatHostPort(string host, int port)
        {
            if (!string.IsNullOrEmpty(host) && host.IndexOf(':') >= 0 && !host.StartsWith("[", StringComparison.Ordinal))
            {
                return "[" + host + "]:" + port.ToString();
            }
            return host + ":" + port.ToString();
        }

        private static bool IsValidHost(string host)
        {
            if (string.IsNullOrEmpty(host))
            {
                return false;
            }
            for (int i = 0; i < host.Length; i++)
            {
                char ch = host[i];
                if ((int)ch < 0x20 || (int)ch == 0x7F)
                {
                    return false;
                }
                if (ch == '/' || ch == '\\' || ch == '?' || ch == '#' || ch == '@' || ch == ' ' || ch == '\t')
                {
                    return false;
                }
            }
            if (host.IndexOf(':') >= 0)
            {
                return Ipv6HostRegex.IsMatch(host);
            }
            return HostRegex.IsMatch(host);
        }

        private static bool AllDigits(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return false;
            }
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9')
                {
                    return false;
                }
            }
            return true;
        }

        public static bool TryParseHostPort(string raw, out string host, out int port, int defaultPort = DefaultPort)
        {
            host = null;
            port = defaultPort;
            if (string.IsNullOrEmpty(raw) || raw.Length > 300)
            {
                return false;
            }
            string text = raw.Trim();
            if (text.Length == 0)
            {
                return false;
            }
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if ((int)ch < 0x20 || (int)ch == 0x7F || char.IsWhiteSpace(ch))
                {
                    return false;
                }
            }

            if (text.StartsWith("[", StringComparison.Ordinal))
            {
                int endIdx = text.IndexOf(']');
                if (endIdx <= 1)
                {
                    return false;
                }
                host = text.Substring(1, endIdx - 1);
                string rest = text.Substring(endIdx + 1);
                if (rest.Length > 0)
                {
                    if (!rest.StartsWith(":", StringComparison.Ordinal))
                    {
                        return false;
                    }
                    string portStr = rest.Substring(1);
                    if (!AllDigits(portStr) || !int.TryParse(portStr, out port))
                    {
                        return false;
                    }
                }
            }
            else
            {
                int colonCount = 0;
                int firstColon = -1;
                for (int i = 0; i < text.Length; i++)
                {
                    if (text[i] == ':')
                    {
                        if (firstColon < 0)
                        {
                            firstColon = i;
                        }
                        colonCount++;
                    }
                }
                if (colonCount == 1)
                {
                    host = text.Substring(0, firstColon);
                    string portStr = text.Substring(firstColon + 1);
                    if (!AllDigits(portStr) || !int.TryParse(portStr, out port))
                    {
                        return false;
                    }
                }
                else
                {
                    host = text;
                    port = defaultPort;
                }
            }

            if (!IsValidHost(host) || port < 1 || port > 65535)
            {
                host = null;
                return false;
            }
            return true;
        }

        private static string DefaultHttpsFetch(string url)
        {
            if (string.IsNullOrEmpty(url) || !url.StartsWith("https://", StringComparison.Ordinal))
            {
                return null;
            }
            try
            {
#if NET8_0_OR_GREATER
                using (var handler = new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new System.Net.Http.HttpClient(handler))
                {
                    client.Timeout = TimeSpan.FromSeconds(2);
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Psylaunch");
                    using (var resp = client.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                    {
                        int code = (int)resp.StatusCode;
                        if (code < 200 || code >= 300)
                        {
                            return null;
                        }
                        using (var stream = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                        {
                            byte[] buf = new byte[4096];
                            int total = 0;
                            while (total < buf.Length)
                            {
                                int n = stream.Read(buf, total, buf.Length - total);
                                if (n <= 0)
                                {
                                    break;
                                }
                                total += n;
                            }
                            return Encoding.UTF8.GetString(buf, 0, total);
                        }
                    }
                }
#else
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.AllowAutoRedirect = false;
                req.Timeout = 2000;
                req.ReadWriteTimeout = 2000;
                req.UserAgent = "Psylaunch";
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    int code = (int)resp.StatusCode;
                    if (code < 200 || code >= 300)
                    {
                        return null;
                    }
                    using (var stream = resp.GetResponseStream())
                    {
                        if (stream == null)
                        {
                            return null;
                        }
                        byte[] buf = new byte[4096];
                        int total = 0;
                        while (total < buf.Length)
                        {
                            int n = stream.Read(buf, total, buf.Length - total);
                            if (n <= 0)
                            {
                                break;
                            }
                            total += n;
                        }
                        return Encoding.UTF8.GetString(buf, 0, total);
                    }
                }
#endif
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool TryParseServerListText(string text, out string host, out int port)
        {
            host = null;
            port = DefaultPort;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string stripped = lines[i].Trim();
                if (stripped.Length == 0 || stripped.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }
                return TryParseHostPort(stripped, out host, out port);
            }
            return false;
        }

        public static PsyNetEndpoint DiscoverServer(
            IDictionary<string, object> capabilities,
            string dataDir = null,
            IDictionary<string, string> env = null,
            Func<string, string> fetchUrl = null,
            string serverOverride = null)
        {
            if (capabilities == null)
            {
                return null;
            }
            object mpObj;
            if (!capabilities.TryGetValue("multiplayer", out mpObj))
            {
                return null;
            }
            var mp = mpObj as IDictionary<string, object>;
            object enabledObj;
            if (mp == null || !mp.TryGetValue("enabled", out enabledObj) || !(enabledObj is bool) || !(bool)enabledObj)
            {
                return null;
            }

            string defaultRaw = GetString(mp, "defaultServer").Trim();
            string defHost = null;
            int defPort = DefaultPort;
            bool hasDefault = !string.IsNullOrEmpty(defaultRaw) && TryParseHostPort(defaultRaw, out defHost, out defPort);

            string envVar = GetString(mp, "serverEnvVar").Trim();
            if (!string.IsNullOrEmpty(envVar))
            {
                string envVal = null;
                if (env != null)
                {
                    env.TryGetValue(envVar, out envVal);
                }
                else
                {
                    envVal = Environment.GetEnvironmentVariable(envVar);
                }
                if (!string.IsNullOrEmpty(envVal))
                {
                    envVal = envVal.Trim();
                    string eHost;
                    int ePort;
                    if (TryParseHostPort(envVal, out eHost, out ePort))
                    {
                        bool isCustom = !hasDefault || !string.Equals(eHost, defHost, StringComparison.Ordinal) || ePort != defPort;
                        return new PsyNetEndpoint { Host = eHost, Port = ePort, Source = "env", IsCustom = isCustom };
                    }
                }
            }

            string overrideRaw = (serverOverride ?? "").Trim();
            if (!string.IsNullOrEmpty(overrideRaw))
            {
                string oHost;
                int oPort;
                if (TryParseHostPort(overrideRaw, out oHost, out oPort))
                {
                    bool isCustom = !hasDefault || !string.Equals(oHost, defHost, StringComparison.Ordinal) || oPort != defPort;
                    return new PsyNetEndpoint { Host = oHost, Port = oPort, Source = "override", IsCustom = isCustom };
                }
            }

            if (!string.IsNullOrEmpty(dataDir))
            {
                string filePath = Path.Combine(dataDir, ServerFilename);
                try
                {
                    if (File.Exists(filePath))
                    {
                        var fi = new FileInfo(filePath);
                        if (fi.Length <= 4096)
                        {
                            string content = File.ReadAllText(filePath, Encoding.UTF8);
                            string fHost;
                            int fPort;
                            if (TryParseServerListText(content, out fHost, out fPort))
                            {
                                bool isCustom = !hasDefault || !string.Equals(fHost, defHost, StringComparison.Ordinal) || fPort != defPort;
                                return new PsyNetEndpoint { Host = fHost, Port = fPort, Source = "file", IsCustom = isCustom };
                            }
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            string listUrl = GetString(mp, "serverListUrl").Trim();
            if (listUrl.StartsWith("https://", StringComparison.Ordinal))
            {
                Func<string, string> fetcher = fetchUrl ?? DefaultHttpsFetch;
                string body = fetcher(listUrl);
                string uHost;
                int uPort;
                if (TryParseServerListText(body, out uHost, out uPort))
                {
                    bool isCustom = !hasDefault || !string.Equals(uHost, defHost, StringComparison.Ordinal) || uPort != defPort;
                    return new PsyNetEndpoint { Host = uHost, Port = uPort, Source = "url", IsCustom = isCustom };
                }
            }

            if (hasDefault)
            {
                return new PsyNetEndpoint { Host = defHost, Port = defPort, Source = "default", IsCustom = false };
            }
            return null;
        }

        private static string GetString(IDictionary<string, object> dict, string key)
        {
            object val;
            if (dict != null && dict.TryGetValue(key, out val) && val is string)
            {
                return (string)val;
            }
            return string.Empty;
        }

        public static PsyNetInvite ParseInvite(
            string raw,
            int defaultPort = DefaultPort,
            IEnumerable<string> allowedSchemes = null)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }
            string text = raw.Trim();
            if (text.Length == 0 || text.Length > MaxInviteLength)
            {
                return null;
            }
            for (int i = 0; i < text.Length; i++)
            {
                int code = (int)text[i];
                if (code < 0x20 || code == 0x7F)
                {
                    return null;
                }
            }

            int schemeSep = text.IndexOf("://", StringComparison.Ordinal);
            if (schemeSep >= 0)
            {
                string scheme = text.Substring(0, schemeSep).ToLowerInvariant();
                if (!SchemeRegex.IsMatch(scheme))
                {
                    return null;
                }
                if (allowedSchemes != null)
                {
                    bool found = false;
                    foreach (string s in allowedSchemes)
                    {
                        if (string.Equals(s, scheme, StringComparison.OrdinalIgnoreCase))
                        {
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        return null;
                    }
                }
                string rest = text.Substring(schemeSep + 3);
                string fingerprint = null;
                int hashIdx = rest.IndexOf('#');
                if (hashIdx >= 0)
                {
                    fingerprint = rest.Substring(hashIdx + 1);
                    if (string.IsNullOrEmpty(fingerprint) || !FingerprintRegex.IsMatch(fingerprint))
                    {
                        return null;
                    }
                    rest = rest.Substring(0, hashIdx);
                }
                int slashIdx = rest.IndexOf('/');
                if (slashIdx < 0)
                {
                    return null;
                }
                string authority = rest.Substring(0, slashIdx);
                string code = rest.Substring(slashIdx + 1).Trim('/');
                if (string.IsNullOrEmpty(code) || code.IndexOf('/') >= 0 || !RoomCodeRegex.IsMatch(code))
                {
                    return null;
                }
                string host;
                int port;
                if (!TryParseHostPort(authority, out host, out port, defaultPort))
                {
                    return null;
                }
                return new PsyNetInvite
                {
                    Code = code,
                    Host = host,
                    Port = port,
                    Fingerprint = fingerprint,
                    Scheme = scheme
                };
            }

            int atIdx = text.IndexOf('@');
            if (atIdx >= 0)
            {
                string code = text.Substring(0, atIdx);
                string authority = text.Substring(atIdx + 1);
                string fingerprint = null;
                int hashIdx = authority.IndexOf('#');
                if (hashIdx >= 0)
                {
                    fingerprint = authority.Substring(hashIdx + 1);
                    if (string.IsNullOrEmpty(fingerprint) || !FingerprintRegex.IsMatch(fingerprint))
                    {
                        return null;
                    }
                    authority = authority.Substring(0, hashIdx);
                }
                if (!RoomCodeRegex.IsMatch(code))
                {
                    return null;
                }
                string host;
                int port;
                if (!TryParseHostPort(authority, out host, out port, defaultPort))
                {
                    return null;
                }
                return new PsyNetInvite
                {
                    Code = code,
                    Host = host,
                    Port = port,
                    Fingerprint = fingerprint,
                    Scheme = null
                };
            }

            return null;
        }

        public static string ErrorKeyForCode(string errorCode)
        {
            if (errorCode == "unsupported_game") return "ui.psynet.unsupported_game";
            if (errorCode == "update_required") return "ui.psynet.update_required";
            if (errorCode == "rate_limit") return "ui.psynet.rate_limit";
            if (errorCode == "room_closed") return "ui.psynet.room_closed";
            if (errorCode == "invalid_room") return "ui.psynet.invalid_room";
            if (errorCode == "blocked_name") return "ui.psynet.blocked_name";
            if (errorCode == "not_found") return "ui.psynet.room_not_found";
            if (errorCode == "wrong_game") return "ui.psynet.wrong_game";
            return "ui.psynet.offline";
        }

        private static bool TryParseStrictUInt(string raw, int maxLen, out long value)
        {
            value = 0;
            if (string.IsNullOrEmpty(raw))
            {
                return false;
            }
            string s = raw.Trim();
            if (s.Length == 0 || s.Length > maxLen || !AllDigits(s))
            {
                return false;
            }
            return long.TryParse(s, out value) && value >= 0;
        }

        public static PsyNetLobby ParseLobbyPacket(string packet)
        {
            if (string.IsNullOrEmpty(packet) || Encoding.UTF8.GetByteCount(packet) > MaxPacketBytes)
            {
                return null;
            }
            string trimmed = packet.TrimEnd('\r', '\n');
            string[] parts = trimmed.Split('|');
            if (parts.Length < 13 || parts[0] != ProtocolPrefix || parts[1] != "LOBBY")
            {
                return null;
            }

            string code = SanitizeText(parts[2], 32);
            if (string.IsNullOrEmpty(code) || !RoomCodeRegex.IsMatch(code))
            {
                return null;
            }

            string hostIp = SanitizeText(parts[3], 64);
            if (!IsValidHost(hostIp))
            {
                return null;
            }

            int port;
            int players;
            int maxPlayers;
            long version;
            if (!int.TryParse(parts[4], out port) || !int.TryParse(parts[5], out players) || !int.TryParse(parts[6], out maxPlayers) || !long.TryParse(parts[12].Trim(), out version))
            {
                return null;
            }
            if (port < 1 || port > 65535 || players < 0 || maxPlayers < 1 || maxPlayers > 16 || players > maxPlayers)
            {
                return null;
            }
            if (version < 1 || version > 4294967295L)
            {
                return null;
            }

            string mode = SanitizeUtf8Exact(parts[7], 24);
            string level = SanitizeUtf8Exact(parts[8], 32);
            string hostName = SanitizeUtf8Exact(parts[9], 32);
            string serverName = SanitizeUtf8Exact(parts[11], 48);
            if (mode == null || level == null || hostName == null || serverName == null)
            {
                return null;
            }
            if ((mode.Length > 0 && !RoomCodeRegex.IsMatch(mode)) || (level.Length > 0 && !RoomCodeRegex.IsMatch(level)))
            {
                return null;
            }

            string pwRaw = parts[10].Trim().ToLowerInvariant();
            bool hasPassword;
            if (pwRaw == "1" || pwRaw == "true")
            {
                hasPassword = true;
            }
            else if (pwRaw == "0" || pwRaw == "false" || pwRaw.Length == 0)
            {
                hasPassword = false;
            }
            else
            {
                return null;
            }

            int? pingMs = null;
            if (parts.Length >= 14)
            {
                string pingRaw = parts[13].Trim();
                if (pingRaw.Length > 0)
                {
                    int parsedPing;
                    if (!int.TryParse(pingRaw, out parsedPing) || parsedPing < 1 || parsedPing > 5000)
                    {
                        return null;
                    }
                    pingMs = parsedPing;
                }
            }

            return new PsyNetLobby
            {
                Code = code,
                HostIp = hostIp,
                Port = port,
                Players = players,
                MaxPlayers = maxPlayers,
                Mode = mode,
                Level = level,
                HostName = hostName,
                HasPassword = hasPassword,
                ServerName = serverName,
                Version = version,
                PingMs = pingMs
            };
        }

        public static bool TryParseRoomPacket(string packet, out string roomGame, out PsyNetLobby lobby)
        {
            roomGame = null;
            lobby = null;
            if (string.IsNullOrEmpty(packet) || Encoding.UTF8.GetByteCount(packet) > MaxPacketBytes)
            {
                return false;
            }
            string trimmed = packet.TrimEnd('\r', '\n');
            string[] parts = trimmed.Split('|');
            if (parts.Length < 12 || parts[0] != ProtocolPrefix || parts[1] != "ROOM")
            {
                return false;
            }

            string code = SanitizeText(parts[2], 32);
            if (string.IsNullOrEmpty(code) || !RoomCodeRegex.IsMatch(code))
            {
                return false;
            }
            string game = SanitizeText(parts[3], 16);
            if (string.IsNullOrEmpty(game) || !GameIdRegex.IsMatch(game))
            {
                return false;
            }

            long version;
            long players;
            long maxPlayers;
            if (!TryParseStrictUInt(parts[4], 10, out version) ||
                !TryParseStrictUInt(parts[5], 5, out players) ||
                !TryParseStrictUInt(parts[6], 5, out maxPlayers))
            {
                return false;
            }
            if (version < 1 || version > 4294967295L || maxPlayers < 1 || maxPlayers > 16 || players > maxPlayers)
            {
                return false;
            }

            string pwRaw = parts[7].Trim().ToLowerInvariant();
            bool hasPassword;
            if (pwRaw == "1" || pwRaw == "true")
            {
                hasPassword = true;
            }
            else if (pwRaw == "0" || pwRaw == "false" || pwRaw.Length == 0)
            {
                hasPassword = false;
            }
            else
            {
                return false;
            }

            string mode = SanitizeUtf8Exact(parts[8], 24);
            string level = SanitizeUtf8Exact(parts[9], 32);
            string hostName = SanitizeUtf8Exact(parts[10], 32);
            string serverName = SanitizeUtf8Exact(parts[11], 48);
            if (mode == null || level == null || hostName == null || serverName == null)
            {
                return false;
            }
            if ((mode.Length > 0 && !RoomCodeRegex.IsMatch(mode)) || (level.Length > 0 && !RoomCodeRegex.IsMatch(level)))
            {
                return false;
            }

            int? pingMs = null;
            if (parts.Length >= 13)
            {
                string pingRaw = parts[12].Trim();
                if (pingRaw.Length > 0)
                {
                    long parsedPing;
                    if (!TryParseStrictUInt(pingRaw, 5, out parsedPing) || parsedPing < 1 || parsedPing > 5000)
                    {
                        return false;
                    }
                    pingMs = (int)parsedPing;
                }
            }

            roomGame = game;
            lobby = new PsyNetLobby
            {
                Code = code,
                HostIp = string.Empty,
                Port = 0,
                Players = (int)players,
                MaxPlayers = (int)maxPlayers,
                Mode = mode,
                Level = level,
                HostName = hostName,
                HasPassword = hasPassword,
                ServerName = serverName,
                Version = version,
                PingMs = pingMs
            };
            return true;
        }

        public static PsyNetParsedPacket ParseServerPacket(string packet)
        {
            if (string.IsNullOrEmpty(packet) || Encoding.UTF8.GetByteCount(packet) > MaxPacketBytes)
            {
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            string trimmed = packet.TrimEnd('\r', '\n');
            string[] parts = trimmed.Split('|');
            if (parts.Length < 2 || parts[0] != ProtocolPrefix)
            {
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }

            string kind = parts[1];
            if (kind == "LIST_CHALLENGE" && parts.Length >= 3)
            {
                string token = parts[2].Trim();
                if (TokenRegex.IsMatch(token))
                {
                    return new PsyNetParsedPacket { Kind = "LIST_CHALLENGE", Token = token };
                }
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            if (kind == "LOBBY")
            {
                PsyNetLobby lobby = ParseLobbyPacket(packet);
                if (lobby != null)
                {
                    return new PsyNetParsedPacket { Kind = "LOBBY", Lobby = lobby };
                }
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            if (kind == "ROOM")
            {
                string roomGame;
                PsyNetLobby lobby;
                if (TryParseRoomPacket(packet, out roomGame, out lobby))
                {
                    return new PsyNetParsedPacket { Kind = "ROOM", Game = roomGame, Lobby = lobby };
                }
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            if (kind == "NOTFOUND" && parts.Length >= 3)
            {
                return new PsyNetParsedPacket { Kind = "NOTFOUND", RoomCode = SanitizeText(parts[2], 32) };
            }
            if (kind == "PONG" && parts.Length >= 4)
            {
                long pubCount;
                long totalCount;
                if (!TryParseStrictUInt(parts[2], 8, out pubCount) || pubCount > 100000 ||
                    !TryParseStrictUInt(parts[3], 8, out totalCount) || totalCount > 100000)
                {
                    return new PsyNetParsedPacket { Kind = "INVALID" };
                }
                string serverName = parts.Length >= 5 ? SanitizeText(parts[4], 64) : string.Empty;
                string motd = parts.Length >= 6 ? SanitizeText(parts[5], 128) : string.Empty;
                return new PsyNetParsedPacket
                {
                    Kind = "PONG",
                    PublicRooms = (int)pubCount,
                    TotalRooms = (int)totalCount,
                    ServerName = serverName,
                    Motd = motd
                };
            }
            if (kind == "LIST_END" && parts.Length >= 3)
            {
                int count;
                if (int.TryParse(parts[2].Trim(), out count) && count >= 0 && count <= MaxRooms)
                {
                    return new PsyNetParsedPacket { Kind = "LIST_END", Count = count };
                }
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            if (kind == "UNSUPPORTED_GAME" && parts.Length >= 2)
            {
                string game = parts.Length >= 3 ? SanitizeText(parts[2], 32) : string.Empty;
                return new PsyNetParsedPacket { Kind = "UNSUPPORTED_GAME", Game = game };
            }
            if (kind == "UPDATE_REQUIRED" && parts.Length >= 4)
            {
                return new PsyNetParsedPacket
                {
                    Kind = "UPDATE_REQUIRED",
                    Game = SanitizeText(parts[2], 32),
                    MinVersion = SanitizeText(parts[3], 32)
                };
            }
            if (kind == "RATE_LIMIT")
            {
                return new PsyNetParsedPacket { Kind = "RATE_LIMIT" };
            }
            if (kind == "ROOM_CLOSED" || kind == "INVALID_ROOM" || kind == "BLOCKED_NAME")
            {
                return new PsyNetParsedPacket { Kind = kind };
            }
            return new PsyNetParsedPacket { Kind = "UNKNOWN", RawKind = SanitizeText(kind, 32) };
        }

        public static PsyNetListResult ListLobbies(string host, int port, string gameId, double timeoutSeconds = 2.0, long? protocolVersion = null)
        {
            if (string.IsNullOrEmpty(gameId) || !GameIdRegex.IsMatch(gameId) || !IsValidHost(host) || port < 1 || port > 65535)
            {
                return new PsyNetListResult
                {
                    Ok = false,
                    ErrorCode = "offline",
                    ErrorStringKey = ErrorKeyForCode("offline")
                };
            }

            IPAddress[] addresses;
            try
            {
                IPAddress direct;
                if (IPAddress.TryParse(host, out direct))
                {
                    addresses = new[] { direct };
                }
                else
                {
                    addresses = Dns.GetHostAddresses(host);
                }
            }
            catch (SocketException)
            {
                return new PsyNetListResult
                {
                    Ok = false,
                    ErrorCode = "offline",
                    ErrorStringKey = ErrorKeyForCode("offline")
                };
            }

            if (addresses == null || addresses.Length == 0)
            {
                return new PsyNetListResult
                {
                    Ok = false,
                    ErrorCode = "offline",
                    ErrorStringKey = ErrorKeyForCode("offline")
                };
            }

            PsyNetListResult lastResult = new PsyNetListResult
            {
                Ok = false,
                ErrorCode = "offline",
                ErrorStringKey = ErrorKeyForCode("offline")
            };

            for (int addrIdx = 0; addrIdx < addresses.Length; addrIdx++)
            {
                var endpoint = new IPEndPoint(addresses[addrIdx], port);
                bool retried = false;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (attempt == 1)
                    {
                        retried = true;
                    }
                    lastResult = SingleListAttempt(endpoint, gameId, timeoutSeconds, retried, protocolVersion);
                    if (lastResult.Ok)
                    {
                        if (lastResult.Lobbies.Count >= lastResult.ExpectedCount || lastResult.Lobbies.Count >= MaxRooms || attempt == 1)
                        {
                            return lastResult;
                        }
                    }
                    else if (lastResult.ErrorCode != "offline")
                    {
                        return lastResult;
                    }
                }
                if (lastResult.Ok)
                {
                    return lastResult;
                }
            }
            return lastResult;
        }

        private static PsyNetListResult SingleListAttempt(IPEndPoint endpoint, string gameId, double timeoutSeconds, bool retried, long? protocolVersion)
        {
            using (var sock = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
            {
                int timeoutMs = Math.Max(50, (int)(timeoutSeconds * 1000.0));
                byte[] initialReq = Encoding.UTF8.GetBytes(ProtocolPrefix + "|LIST3|" + gameId);
                try
                {
                    sock.SendTo(initialReq, endpoint);
                }
                catch (SocketException)
                {
                    return new PsyNetListResult
                    {
                        Ok = false,
                        ErrorCode = "offline",
                        ErrorStringKey = ErrorKeyForCode("offline"),
                        Retried = retried
                    };
                }

                byte[] buffer = new byte[MaxPacketBytes + 64];
                string token = null;
                Stopwatch sw = Stopwatch.StartNew();

                while (token == null)
                {
                    int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "offline",
                            ErrorStringKey = ErrorKeyForCode("offline"),
                            Retried = retried
                        };
                    }
                    sock.ReceiveTimeout = remaining;
                    int received;
                    EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    try
                    {
                        received = sock.ReceiveFrom(buffer, ref remote);
                    }
                    catch (SocketException)
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "offline",
                            ErrorStringKey = ErrorKeyForCode("offline"),
                            Retried = retried
                        };
                    }

                    if (!endpoint.Equals(remote))
                    {
                        continue;
                    }

                    PsyNetParsedPacket parsed = ParseServerPacket(Encoding.UTF8.GetString(buffer, 0, received));
                    if (parsed.Kind == "LIST_CHALLENGE")
                    {
                        token = parsed.Token;
                    }
                    else if (parsed.Kind == "UNSUPPORTED_GAME")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "unsupported_game",
                            ErrorStringKey = ErrorKeyForCode("unsupported_game"),
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "UPDATE_REQUIRED")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "update_required",
                            ErrorStringKey = ErrorKeyForCode("update_required"),
                            MinVersion = parsed.MinVersion,
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "RATE_LIMIT")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "rate_limit",
                            ErrorStringKey = ErrorKeyForCode("rate_limit"),
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "ROOM_CLOSED" || parsed.Kind == "INVALID_ROOM" || parsed.Kind == "BLOCKED_NAME")
                    {
                        string errCode = parsed.Kind.ToLowerInvariant();
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = errCode,
                            ErrorStringKey = ErrorKeyForCode(errCode),
                            Retried = retried
                        };
                    }
                }

                byte[] challengedReq = Encoding.UTF8.GetBytes(ProtocolPrefix + "|LIST3|" + gameId + "|" + token);
                if (challengedReq.Length > MaxPacketBytes)
                {
                    return new PsyNetListResult
                    {
                        Ok = false,
                        ErrorCode = "offline",
                        ErrorStringKey = ErrorKeyForCode("offline"),
                        Retried = retried
                    };
                }
                try
                {
                    sock.SendTo(challengedReq, endpoint);
                }
                catch (SocketException)
                {
                    return new PsyNetListResult
                    {
                        Ok = false,
                        ErrorCode = "offline",
                        ErrorStringKey = ErrorKeyForCode("offline"),
                        Retried = retried
                    };
                }

                var lobbies = new List<PsyNetLobby>();
                var seenCodes = new HashSet<string>(StringComparer.Ordinal);
                int? listEndCount = null;
                int activeTimeoutMs = timeoutMs;
                sw.Restart();

                while (true)
                {
                    int remaining = activeTimeoutMs - (int)sw.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        if (listEndCount.HasValue)
                        {
                            return new PsyNetListResult
                            {
                                Ok = true,
                                Lobbies = lobbies,
                                ExpectedCount = listEndCount.Value,
                                Retried = retried
                            };
                        }
                        return new PsyNetListResult
                        {
                            Ok = false,
                            Lobbies = lobbies,
                            ErrorCode = "offline",
                            ErrorStringKey = ErrorKeyForCode("offline"),
                            Retried = retried
                        };
                    }

                    sock.ReceiveTimeout = remaining;
                    int received;
                    EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    try
                    {
                        received = sock.ReceiveFrom(buffer, ref remote);
                    }
                    catch (SocketException)
                    {
                        if (listEndCount.HasValue)
                        {
                            return new PsyNetListResult
                            {
                                Ok = true,
                                Lobbies = lobbies,
                                ExpectedCount = listEndCount.Value,
                                Retried = retried
                            };
                        }
                        return new PsyNetListResult
                        {
                            Ok = false,
                            Lobbies = lobbies,
                            ErrorCode = "offline",
                            ErrorStringKey = ErrorKeyForCode("offline"),
                            Retried = retried
                        };
                    }

                    if (!endpoint.Equals(remote))
                    {
                        continue;
                    }

                    PsyNetParsedPacket parsed = ParseServerPacket(Encoding.UTF8.GetString(buffer, 0, received));
                    if (parsed.Kind == "LOBBY")
                    {
                        if (protocolVersion.HasValue && parsed.Lobby.Version != protocolVersion.Value)
                        {
                            parsed.Lobby.IsCompatible = false;
                        }
                        if (!seenCodes.Contains(parsed.Lobby.Code) && lobbies.Count < MaxRooms)
                        {
                            seenCodes.Add(parsed.Lobby.Code);
                            lobbies.Add(parsed.Lobby);
                        }
                        if (listEndCount.HasValue && lobbies.Count >= listEndCount.Value)
                        {
                            return new PsyNetListResult
                            {
                                Ok = true,
                                Lobbies = lobbies,
                                ExpectedCount = listEndCount.Value,
                                Retried = retried
                            };
                        }
                    }
                    else if (parsed.Kind == "LIST_END")
                    {
                        listEndCount = parsed.Count;
                        if (lobbies.Count >= parsed.Count)
                        {
                            return new PsyNetListResult
                            {
                                Ok = true,
                                Lobbies = lobbies,
                                ExpectedCount = parsed.Count,
                                Retried = retried
                            };
                        }
                        int tailTimeout = (int)sw.ElapsedMilliseconds + 250;
                        if (tailTimeout < activeTimeoutMs) activeTimeoutMs = tailTimeout;
                    }
                    else if (parsed.Kind == "UNSUPPORTED_GAME")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "unsupported_game",
                            ErrorStringKey = ErrorKeyForCode("unsupported_game"),
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "UPDATE_REQUIRED")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "update_required",
                            ErrorStringKey = ErrorKeyForCode("update_required"),
                            MinVersion = parsed.MinVersion,
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "RATE_LIMIT")
                    {
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = "rate_limit",
                            ErrorStringKey = ErrorKeyForCode("rate_limit"),
                            Retried = retried
                        };
                    }
                    else if (parsed.Kind == "ROOM_CLOSED" || parsed.Kind == "INVALID_ROOM" || parsed.Kind == "BLOCKED_NAME")
                    {
                        string errCode = parsed.Kind.ToLowerInvariant();
                        return new PsyNetListResult
                        {
                            Ok = false,
                            ErrorCode = errCode,
                            ErrorStringKey = ErrorKeyForCode(errCode),
                            Retried = retried
                        };
                    }
                }
            }
        }

        public static PsyNetPingResult PingServer(string host, int port, string gameId, double timeoutSeconds = 2.0)
        {
            if (string.IsNullOrEmpty(gameId) || !GameIdRegex.IsMatch(gameId) || !IsValidHost(host) || port < 1 || port > 65535)
            {
                return new PsyNetPingResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }

            IPAddress[] addresses;
            try
            {
                IPAddress direct;
                addresses = IPAddress.TryParse(host, out direct) ? new[] { direct } : Dns.GetHostAddresses(host);
            }
            catch (SocketException)
            {
                return new PsyNetPingResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }
            if (addresses == null || addresses.Length == 0)
            {
                return new PsyNetPingResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }

            byte[] req = Encoding.UTF8.GetBytes(ProtocolPrefix + "|PING|" + gameId);
            byte[] buffer = new byte[MaxPacketBytes + 64];
            int timeoutMs = Math.Max(50, (int)(timeoutSeconds * 1000.0));

            for (int i = 0; i < addresses.Length; i++)
            {
                var endpoint = new IPEndPoint(addresses[i], port);
                using (var sock = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    try
                    {
                        sock.SendTo(req, endpoint);
                    }
                    catch (SocketException)
                    {
                        continue;
                    }
                    while (true)
                    {
                        int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
                        if (remaining <= 0) break;
                        sock.ReceiveTimeout = remaining;
                        EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                        int received;
                        try
                        {
                            received = sock.ReceiveFrom(buffer, ref remote);
                        }
                        catch (SocketException)
                        {
                            break;
                        }
                        if (!endpoint.Equals(remote)) continue;
                        int elapsedMs = Math.Max(0, (int)sw.ElapsedMilliseconds);
                        PsyNetParsedPacket parsed = ParseServerPacket(Encoding.UTF8.GetString(buffer, 0, received));
                        if (parsed.Kind == "PONG")
                        {
                            return new PsyNetPingResult
                            {
                                Ok = true,
                                LatencyMs = elapsedMs,
                                PublicRooms = parsed.PublicRooms,
                                TotalRooms = parsed.TotalRooms,
                                ServerName = parsed.ServerName ?? string.Empty,
                                Motd = parsed.Motd ?? string.Empty
                            };
                        }
                        if (parsed.Kind == "UNSUPPORTED_GAME")
                        {
                            return new PsyNetPingResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "unsupported_game", ErrorStringKey = ErrorKeyForCode("unsupported_game") };
                        }
                        if (parsed.Kind == "UPDATE_REQUIRED")
                        {
                            return new PsyNetPingResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "update_required", ErrorStringKey = ErrorKeyForCode("update_required") };
                        }
                        if (parsed.Kind == "RATE_LIMIT")
                        {
                            return new PsyNetPingResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "rate_limit", ErrorStringKey = ErrorKeyForCode("rate_limit") };
                        }
                        if (parsed.Kind == "ROOM_CLOSED" || parsed.Kind == "INVALID_ROOM" || parsed.Kind == "BLOCKED_NAME")
                        {
                            string errCode = parsed.Kind.ToLowerInvariant();
                            return new PsyNetPingResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = errCode, ErrorStringKey = ErrorKeyForCode(errCode) };
                        }
                    }
                }
            }
            return new PsyNetPingResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
        }

        public static PsyNetLookupResult LookupRoom(string host, int port, string gameId, string roomCode, double timeoutSeconds = 2.0, long? protocolVersion = null)
        {
            string code = (roomCode ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(gameId) || !GameIdRegex.IsMatch(gameId) || !RoomCodeRegex.IsMatch(code) || !IsValidHost(host) || port < 1 || port > 65535)
            {
                return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }

            IPAddress[] addresses;
            try
            {
                IPAddress direct;
                addresses = IPAddress.TryParse(host, out direct) ? new[] { direct } : Dns.GetHostAddresses(host);
            }
            catch (SocketException)
            {
                return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }
            if (addresses == null || addresses.Length == 0)
            {
                return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            }

            PsyNetLookupResult lastResult = new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
            for (int addrIdx = 0; addrIdx < addresses.Length; addrIdx++)
            {
                var endpoint = new IPEndPoint(addresses[addrIdx], port);
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    lastResult = SingleLookupAttempt(endpoint, gameId, code, timeoutSeconds, protocolVersion);
                    if (lastResult.Ok || lastResult.ErrorCode != "offline")
                    {
                        return lastResult;
                    }
                }
            }
            return lastResult;
        }

        private static PsyNetLookupResult SingleLookupAttempt(IPEndPoint endpoint, string gameId, string roomCode, double timeoutSeconds, long? protocolVersion)
        {
            using (var sock = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
            {
                int timeoutMs = Math.Max(50, (int)(timeoutSeconds * 1000.0));
                Stopwatch sw = Stopwatch.StartNew();
                byte[] initialReq = Encoding.UTF8.GetBytes(ProtocolPrefix + "|LOOKUP3|" + gameId + "|" + roomCode);
                try
                {
                    sock.SendTo(initialReq, endpoint);
                }
                catch (SocketException)
                {
                    return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                }

                byte[] buffer = new byte[MaxPacketBytes + 64];
                string token = null;
                while (token == null)
                {
                    int remaining = timeoutMs - (int)sw.ElapsedMilliseconds;
                    if (remaining <= 0)
                    {
                        return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                    }
                    sock.ReceiveTimeout = remaining;
                    EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    int received;
                    try
                    {
                        received = sock.ReceiveFrom(buffer, ref remote);
                    }
                    catch (SocketException)
                    {
                        return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                    }
                    if (!endpoint.Equals(remote)) continue;
                    int elapsedMs = Math.Max(0, (int)sw.ElapsedMilliseconds);
                    PsyNetParsedPacket parsed = ParseServerPacket(Encoding.UTF8.GetString(buffer, 0, received));
                    if (parsed.Kind == "LIST_CHALLENGE")
                    {
                        token = parsed.Token;
                    }
                    else if (parsed.Kind == "UNSUPPORTED_GAME")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "unsupported_game", ErrorStringKey = ErrorKeyForCode("unsupported_game") };
                    }
                    else if (parsed.Kind == "UPDATE_REQUIRED")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "update_required", ErrorStringKey = ErrorKeyForCode("update_required"), MinVersion = parsed.MinVersion };
                    }
                    else if (parsed.Kind == "RATE_LIMIT")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "rate_limit", ErrorStringKey = ErrorKeyForCode("rate_limit") };
                    }
                    else if (parsed.Kind == "ROOM_CLOSED" || parsed.Kind == "INVALID_ROOM" || parsed.Kind == "BLOCKED_NAME")
                    {
                        string errCode = parsed.Kind.ToLowerInvariant();
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = errCode, ErrorStringKey = ErrorKeyForCode(errCode) };
                    }
                }

                byte[] challengedReq = Encoding.UTF8.GetBytes(ProtocolPrefix + "|LOOKUP3|" + gameId + "|" + roomCode + "|" + token);
                if (challengedReq.Length > MaxPacketBytes)
                {
                    return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                }
                try
                {
                    sock.SendTo(challengedReq, endpoint);
                }
                catch (SocketException)
                {
                    return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                }

                long phaseStartMs = sw.ElapsedMilliseconds;
                while (true)
                {
                    int remaining = timeoutMs - (int)(sw.ElapsedMilliseconds - phaseStartMs);
                    if (remaining <= 0)
                    {
                        return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                    }
                    sock.ReceiveTimeout = remaining;
                    EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                    int received;
                    try
                    {
                        received = sock.ReceiveFrom(buffer, ref remote);
                    }
                    catch (SocketException)
                    {
                        return new PsyNetLookupResult { Ok = false, ErrorCode = "offline", ErrorStringKey = ErrorKeyForCode("offline") };
                    }
                    if (!endpoint.Equals(remote)) continue;
                    int elapsedMs = Math.Max(0, (int)sw.ElapsedMilliseconds);
                    PsyNetParsedPacket parsed = ParseServerPacket(Encoding.UTF8.GetString(buffer, 0, received));
                    if (parsed.Kind == "ROOM")
                    {
                        if (!string.Equals(parsed.Game, gameId, StringComparison.Ordinal))
                        {
                            return new PsyNetLookupResult
                            {
                                Ok = false,
                                RoomGame = parsed.Game ?? string.Empty,
                                LatencyMs = elapsedMs,
                                ErrorCode = "wrong_game",
                                ErrorStringKey = ErrorKeyForCode("wrong_game")
                            };
                        }
                        if (protocolVersion.HasValue && parsed.Lobby.Version != protocolVersion.Value)
                        {
                            parsed.Lobby.IsCompatible = false;
                        }
                        return new PsyNetLookupResult { Ok = true, Lobby = parsed.Lobby, RoomGame = parsed.Game, LatencyMs = elapsedMs };
                    }
                    if (parsed.Kind == "NOTFOUND")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "not_found", ErrorStringKey = ErrorKeyForCode("not_found") };
                    }
                    if (parsed.Kind == "UNSUPPORTED_GAME")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "unsupported_game", ErrorStringKey = ErrorKeyForCode("unsupported_game") };
                    }
                    if (parsed.Kind == "UPDATE_REQUIRED")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "update_required", ErrorStringKey = ErrorKeyForCode("update_required"), MinVersion = parsed.MinVersion };
                    }
                    if (parsed.Kind == "RATE_LIMIT")
                    {
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = "rate_limit", ErrorStringKey = ErrorKeyForCode("rate_limit") };
                    }
                    if (parsed.Kind == "ROOM_CLOSED" || parsed.Kind == "INVALID_ROOM" || parsed.Kind == "BLOCKED_NAME")
                    {
                        string errCode = parsed.Kind.ToLowerInvariant();
                        return new PsyNetLookupResult { Ok = false, LatencyMs = elapsedMs, ErrorCode = errCode, ErrorStringKey = ErrorKeyForCode(errCode) };
                    }
                }
            }
        }

        internal static string Subnet24(string ip)
        {
            if (string.IsNullOrEmpty(ip)) return string.Empty;
            string[] parts = ip.Split('.');
            if (parts.Length != 4) return string.Empty;
            IPAddress parsed;
            if (!IPAddress.TryParse(ip, out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork) return string.Empty;
            return parts[0] + "." + parts[1] + "." + parts[2];
        }

        public static List<string> DetectLocalIPv4Addresses()
        {
            var result = new List<string>();
            try
            {
                NetworkInterface[] ifaces = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < ifaces.Length; i++)
                {
                    NetworkInterface iface = ifaces[i];
                    if (iface.OperationalStatus != OperationalStatus.Up || iface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }
                    IPInterfaceProperties props = iface.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            string ip = ua.Address.ToString();
                            if (!ip.StartsWith("127.", StringComparison.Ordinal) && ip != "0.0.0.0" && !result.Contains(ip))
                            {
                                result.Add(ip);
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            return result;
        }

        public static string DetectLanIp()
        {
            try
            {
                using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    sock.Connect("192.0.2.1", 80);
                    var ep = sock.LocalEndPoint as IPEndPoint;
                    if (ep != null)
                    {
                        string ip = ep.Address.ToString();
                        if (!string.IsNullOrEmpty(ip) && !ip.StartsWith("127.", StringComparison.Ordinal) && ip != "0.0.0.0")
                        {
                            return ip;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }
            List<string> addrs = DetectLocalIPv4Addresses();
            return addrs.Count > 0 ? addrs[0] : "127.0.0.1";
        }

        public static UdpPortCheckResult CheckUdpPortAvailable(int port, string host = "")
        {
            if (port < 1 || port > 65535)
            {
                return new UdpPortCheckResult { Available = false, Port = port, ErrorCode = "invalid_port", Detail = "Port must be between 1 and 65535" };
            }
            string bindHost = (host ?? string.Empty).Trim();
            IPAddress bindAddr = IPAddress.Any;
            if (!string.IsNullOrEmpty(bindHost))
            {
                if (!IPAddress.TryParse(bindHost, out bindAddr))
                {
                    bindAddr = IPAddress.Any;
                }
            }
            try
            {
                using (var sock = new Socket(bindAddr.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    try
                    {
                        sock.ExclusiveAddressUse = true;
                    }
                    catch (SocketException)
                    {
                    }
                    catch (PlatformNotSupportedException)
                    {
                    }
                    sock.Bind(new IPEndPoint(bindAddr, port));
                    return new UdpPortCheckResult { Available = true, Port = port };
                }
            }
            catch (SocketException ex)
            {
                return new UdpPortCheckResult
                {
                    Available = false,
                    Port = port,
                    ErrorCode = ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? "port_in_use" : "bind_error",
                    Detail = ex.Message
                };
            }
        }

        public static PsyNetLobby ParseLanBeacon(string payload, string senderIp, string prefix, string format = "version_last", long? protocolVersion = null)
        {
            if (string.IsNullOrEmpty(payload) || Encoding.UTF8.GetByteCount(payload) > MaxPacketBytes)
            {
                return null;
            }
            if (string.IsNullOrEmpty(prefix) || !LanPrefixRegex.IsMatch(prefix))
            {
                return null;
            }
            string ipText = (senderIp ?? string.Empty).Trim();
            if (!IsValidHost(ipText))
            {
                return null;
            }
            string trimmed = payload.TrimEnd('\r', '\n');
            string[] parts = trimmed.Split('|');
            if (parts.Length == 0 || parts[0] != prefix)
            {
                return null;
            }

            long port;
            long players;
            long maxPlayers;
            string mode;
            string level;
            string hostName;
            bool hasPassword;
            string serverName;
            long version;

            if (format == "version_first")
            {
                if (parts.Length != 9 && parts.Length != 10)
                {
                    return null;
                }
                if (!TryParseStrictUInt(parts[1], 5, out version) || version > 65535 ||
                    !TryParseStrictUInt(parts[2], 5, out port) || port < 1 || port > 65535 ||
                    !TryParseStrictUInt(parts[3], 5, out players) ||
                    !TryParseStrictUInt(parts[4], 5, out maxPlayers) || maxPlayers < 1 || maxPlayers > 255 || players > maxPlayers)
                {
                    return null;
                }
                for (int i = 5; i < parts.Length; i++)
                {
                    for (int j = 0; j < parts[i].Length; j++)
                    {
                        int c = (int)parts[i][j];
                        if (c < 0x20 || c == 0x7F) return null;
                    }
                }
                if (parts[5].Length >= 24 || parts[6].Length >= 24 || parts[7].Length >= 24) return null;
                if (parts[8] != "0" && parts[8] != "1") return null;
                if (parts.Length == 10 && parts[9].Length >= 49) return null;
                mode = SanitizeText(parts[5], 24);
                level = SanitizeText(parts[6], 24);
                hostName = SanitizeText(parts[7], 24);
                if (string.IsNullOrEmpty(hostName)) return null;
                hasPassword = parts[8] == "1";
                serverName = parts.Length == 10 ? SanitizeText(parts[9], 48) : string.Empty;
            }
            else if (format == "version_last")
            {
                if (parts.Length < 7 || parts.Length > 10)
                {
                    return null;
                }
                if (!TryParseStrictUInt(parts[1], 6, out port) || port < 1 || port > 65535 ||
                    !TryParseStrictUInt(parts[2], 6, out players) || players > 255 ||
                    !TryParseStrictUInt(parts[3], 6, out maxPlayers) || maxPlayers < 1 || maxPlayers > 255 || players > maxPlayers)
                {
                    return null;
                }
                mode = SanitizeText(parts[4], 32);
                level = SanitizeText(parts[5], 32);
                hostName = SanitizeText(parts[6], 32);
                if (string.IsNullOrEmpty(hostName)) return null;
                hasPassword = false;
                if (parts.Length >= 8)
                {
                    string pwRaw = parts[7].Trim().ToLowerInvariant();
                    if (pwRaw == "1" || pwRaw == "true") hasPassword = true;
                    else if (pwRaw == "0" || pwRaw == "false" || pwRaw.Length == 0) hasPassword = false;
                    else return null;
                }
                serverName = parts.Length >= 9 ? SanitizeText(parts[8], 48) : string.Empty;
                version = 1;
                if (parts.Length >= 10 && parts[9].Trim().Length > 0)
                {
                    if (!TryParseStrictUInt(parts[9], 6, out version) || version > 65535)
                    {
                        return null;
                    }
                }
            }
            else
            {
                return null;
            }

            return new PsyNetLobby
            {
                Code = "lan:" + ipText + ":" + port.ToString(),
                HostIp = ipText,
                Port = (int)port,
                Players = (int)players,
                MaxPlayers = (int)maxPlayers,
                Mode = mode,
                Level = level,
                HostName = hostName,
                HasPassword = hasPassword,
                ServerName = serverName,
                Version = version,
                PingMs = 0,
                IsCompatible = !protocolVersion.HasValue || version == protocolVersion.Value,
                IsLan = true
            };
        }

        private static byte[] DecodeHexBytes(string hex)
        {
            if (string.IsNullOrEmpty(hex) || !HexBytesRegex.IsMatch(hex))
            {
                return null;
            }
            byte[] data = new byte[hex.Length / 2];
            for (int i = 0; i < data.Length; i++)
            {
                byte b;
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out b))
                {
                    return null;
                }
                data[i] = b;
            }
            return data;
        }

        private static string BytesToHex(byte[] data, int count)
        {
            int len = Math.Min(count, 64);
            var sb = new StringBuilder(len * 2);
            for (int i = 0; i < len; i++)
            {
                sb.Append(data[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static HostProbeResult ProbeUdpHost(string host, int port, string requestHex, string responsePrefixHex = "", int timeoutMs = 1500)
        {
            string hostText = (host ?? string.Empty).Trim();
            if (!IsValidHost(hostText) || port < 1 || port > 65535)
            {
                return new HostProbeResult { Reachable = false, StatusCode = "invalid_address", Detail = "Invalid host or port" };
            }
            string reqHex = (requestHex ?? string.Empty).Trim();
            if (reqHex.Length > 256)
            {
                return new HostProbeResult { Reachable = false, StatusCode = "invalid_address", Detail = "Invalid requestHex" };
            }
            byte[] reqBytes = DecodeHexBytes(reqHex);
            if (reqBytes == null)
            {
                return new HostProbeResult { Reachable = false, StatusCode = "invalid_address", Detail = "Invalid requestHex" };
            }
            string prefHex = (responsePrefixHex ?? string.Empty).Trim();
            byte[] prefixBytes = new byte[0];
            if (!string.IsNullOrEmpty(prefHex))
            {
                if (prefHex.Length > 64)
                {
                    return new HostProbeResult { Reachable = false, StatusCode = "invalid_address", Detail = "Invalid responsePrefixHex" };
                }
                prefixBytes = DecodeHexBytes(prefHex);
                if (prefixBytes == null)
                {
                    return new HostProbeResult { Reachable = false, StatusCode = "invalid_address", Detail = "Invalid responsePrefixHex" };
                }
            }
            int clampedMs = Math.Max(100, Math.Min(10000, timeoutMs));

            IPAddress[] addresses;
            try
            {
                IPAddress direct;
                addresses = IPAddress.TryParse(hostText, out direct) ? new[] { direct } : Dns.GetHostAddresses(hostText);
            }
            catch (SocketException ex)
            {
                return new HostProbeResult { Reachable = false, StatusCode = "unreachable", Detail = ex.Message };
            }
            if (addresses == null || addresses.Length == 0)
            {
                return new HostProbeResult { Reachable = false, StatusCode = "unreachable", Detail = "DNS returned no addresses" };
            }

            bool sawMismatch = false;
            byte[] buffer = new byte[MaxPacketBytes + 64];
            for (int addrIdx = 0; addrIdx < addresses.Length; addrIdx++)
            {
                var endpoint = new IPEndPoint(addresses[addrIdx], port);
                using (var sock = new Socket(endpoint.AddressFamily, SocketType.Dgram, ProtocolType.Udp))
                {
                    Stopwatch sw = Stopwatch.StartNew();
                    long nextSendMs = 0;
                    while (true)
                    {
                        long elapsed = sw.ElapsedMilliseconds;
                        if (elapsed >= clampedMs) break;
                        if (elapsed >= nextSendMs)
                        {
                            try
                            {
                                sock.SendTo(reqBytes, endpoint);
                            }
                            catch (SocketException)
                            {
                                break;
                            }
                            nextSendMs = elapsed + 250;
                        }
                        int waitMs = (int)Math.Min(clampedMs - elapsed, Math.Max(20L, nextSendMs - elapsed));
                        sock.ReceiveTimeout = Math.Max(20, waitMs);
                        EndPoint remote = new IPEndPoint(endpoint.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                        int received;
                        try
                        {
                            received = sock.ReceiveFrom(buffer, ref remote);
                        }
                        catch (SocketException ex)
                        {
                            if (ex.SocketErrorCode == SocketError.TimedOut) continue;
                            break;
                        }
                        if (!endpoint.Equals(remote)) continue;
                        int elapsedMs = Math.Max(0, (int)sw.ElapsedMilliseconds);
                        bool matches = prefixBytes.Length == 0 || received >= prefixBytes.Length;
                        if (matches && prefixBytes.Length > 0)
                        {
                            for (int k = 0; k < prefixBytes.Length; k++)
                            {
                                if (buffer[k] != prefixBytes[k])
                                {
                                    matches = false;
                                    break;
                                }
                            }
                        }
                        if (matches)
                        {
                            return new HostProbeResult
                            {
                                Reachable = true,
                                StatusCode = "ok",
                                LatencyMs = elapsedMs,
                                ResponseHex = BytesToHex(buffer, received)
                            };
                        }
                        sawMismatch = true;
                    }
                }
            }
            if (sawMismatch)
            {
                return new HostProbeResult { Reachable = true, StatusCode = "refused", Detail = "Unexpected probe response" };
            }
            return new HostProbeResult { Reachable = false, StatusCode = "unreachable", Detail = "No response before timeout" };
        }
    }

    public sealed class LanBeaconScanner : IDisposable
    {
        private sealed class Entry
        {
            public double LastSeen;
            public PsyNetLobby Lobby;
        }

        private readonly int _port;
        private readonly string _prefix;
        private readonly string _format;
        private readonly double _ttlSeconds;
        private readonly long? _protocolVersion;
        private readonly string _localSub24;
        private Socket _sock;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public LanBeaconScanner(int port, string prefix, string format = "version_last", double ttlSeconds = 6.0, long? protocolVersion = null, string localSubnet24 = null)
        {
            _port = port;
            _prefix = prefix;
            _format = format;
            _ttlSeconds = Math.Max(1.0, ttlSeconds);
            _protocolVersion = protocolVersion;
            _localSub24 = localSubnet24 ?? PsyNetClient.Subnet24(PsyNetClient.DetectLanIp());
        }

        public bool Start()
        {
            Stop();
            Socket s = null;
            try
            {
                s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                s.Blocking = false;
                s.Bind(new IPEndPoint(IPAddress.Any, _port));
                _sock = s;
                return true;
            }
            catch (SocketException)
            {
                if (s != null)
                {
                    try { s.Close(); } catch (Exception) { }
                }
                return false;
            }
        }

        public void Stop()
        {
            if (_sock != null)
            {
                try { _sock.Close(); } catch (Exception) { }
                _sock = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        public PsyNetLobby FeedPacket(byte[] data, int length, string senderIp, double? now = null)
        {
            if (data == null || length <= 0) return null;
            string text = Encoding.UTF8.GetString(data, 0, Math.Min(length, data.Length));
            return FeedPacket(text, senderIp, now);
        }

        public PsyNetLobby FeedPacket(string payload, string senderIp, double? now = null)
        {
            double stamp = now.HasValue ? now.Value : _clock.Elapsed.TotalSeconds;
            PsyNetLobby parsed = PsyNetClient.ParseLanBeacon(payload, senderIp, _prefix, _format, _protocolVersion);
            if (parsed == null) return null;
            string key = parsed.HostName.ToLowerInvariant() + "|" + parsed.Port.ToString();
            Entry existing;
            bool hasExisting = _entries.TryGetValue(key, out existing);
            if (!hasExisting && _entries.Count >= PsyNetClient.MaxRooms)
            {
                string oldestKey = null;
                double oldestTime = double.MaxValue;
                foreach (KeyValuePair<string, Entry> kv in _entries)
                {
                    if (kv.Value.LastSeen < oldestTime)
                    {
                        oldestTime = kv.Value.LastSeen;
                        oldestKey = kv.Key;
                    }
                }
                if (oldestKey != null) _entries.Remove(oldestKey);
            }
            string chosenIp = parsed.HostIp;
            if (hasExisting && existing.Lobby.HostIp != parsed.HostIp)
            {
                bool exSame = !string.IsNullOrEmpty(_localSub24) && PsyNetClient.Subnet24(existing.Lobby.HostIp) == _localSub24;
                bool newSame = !string.IsNullOrEmpty(_localSub24) && PsyNetClient.Subnet24(parsed.HostIp) == _localSub24;
                if (exSame && !newSame) chosenIp = existing.Lobby.HostIp;
                else if (!newSame && (stamp - existing.LastSeen) < 3.0) chosenIp = existing.Lobby.HostIp;
            }
            if (chosenIp != parsed.HostIp)
            {
                parsed.HostIp = chosenIp;
                parsed.Code = "lan:" + chosenIp + ":" + parsed.Port.ToString();
            }
            _entries[key] = new Entry { LastSeen = stamp, Lobby = parsed };
            return parsed;
        }

        public List<PsyNetLobby> Poll(double? now = null)
        {
            double stamp = now.HasValue ? now.Value : _clock.Elapsed.TotalSeconds;
            if (_sock != null)
            {
                byte[] buffer = new byte[PsyNetClient.MaxPacketBytes];
                for (int i = 0; i < 64; i++)
                {
                    EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                    int received;
                    try
                    {
                        received = _sock.ReceiveFrom(buffer, ref remote);
                    }
                    catch (SocketException)
                    {
                        break;
                    }
                    if (received <= 0) break;
                    var ep = remote as IPEndPoint;
                    if (ep != null)
                    {
                        FeedPacket(buffer, received, ep.Address.ToString(), stamp);
                    }
                }
            }
            var expired = new List<string>();
            foreach (KeyValuePair<string, Entry> kv in _entries)
            {
                if ((stamp - kv.Value.LastSeen) > _ttlSeconds)
                {
                    expired.Add(kv.Key);
                }
            }
            for (int i = 0; i < expired.Count; i++)
            {
                _entries.Remove(expired[i]);
            }
            var list = new List<Entry>(_entries.Values);
            list.Sort((a, b) =>
            {
                int cmp = b.LastSeen.CompareTo(a.LastSeen);
                if (cmp != 0) return cmp;
                cmp = string.CompareOrdinal(a.Lobby.HostIp, b.Lobby.HostIp);
                if (cmp != 0) return cmp;
                return a.Lobby.Port.CompareTo(b.Lobby.Port);
            });
            var outLobbies = new List<PsyNetLobby>(list.Count);
            for (int i = 0; i < list.Count; i++) outLobbies.Add(list[i].Lobby);
            return outLobbies;
        }
    }
}

