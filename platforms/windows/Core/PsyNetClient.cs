using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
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
            return "ui.psynet.offline";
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
            if (kind == "LIST_END" && parts.Length >= 3)
            {
                int count;
                if (int.TryParse(parts[2].Trim(), out count) && count >= 0 && count <= MaxRooms)
                {
                    return new PsyNetParsedPacket { Kind = "LIST_END", Count = count };
                }
                return new PsyNetParsedPacket { Kind = "INVALID" };
            }
            if (kind == "UNSUPPORTED_GAME" && parts.Length >= 3)
            {
                return new PsyNetParsedPacket { Kind = "UNSUPPORTED_GAME", Game = SanitizeText(parts[2], 32) };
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
    }
}
