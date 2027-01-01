using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace Psylaunch
{
    public static class JoinIpc
    {
        public const uint DiscordOpHandshake = 0;
        public const uint DiscordOpFrame = 1;
        public const uint DiscordOpClose = 2;
        public const uint DiscordOpPing = 3;
        public const uint DiscordOpPong = 4;
        public const int DiscordMaxFrameBytes = 65536;

        public static Dictionary<string, object> BuildJoinSessionPayload(
            PsyNetInvite invite,
            string gameId = "demo",
            long protocolVersion = 1,
            DateTimeOffset? nowUtc = null)
        {
            long pv = protocolVersion < 1 ? 1 : protocolVersion;
            DateTimeOffset now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
            var room = new Dictionary<string, object>
            {
                { "code", invite.Code }
            };
            if (!string.IsNullOrEmpty(invite.Fingerprint))
            {
                room["fingerprint"] = invite.Fingerprint;
            }
            return new Dictionary<string, object>
            {
                { "schemaVersion", 1 },
                { "gameId", gameId },
                { "protocolVersion", pv },
                { "role", "join" },
                {
                    "server", new Dictionary<string, object>
                    {
                        { "host", invite.Host },
                        { "port", invite.Port }
                    }
                },
                { "room", room },
                { "createdAtUtc", now.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) }
            };
        }

        public static Dictionary<string, object> BuildJoinLaunchInvite(PsyNetInvite invite)
        {
            var outDict = new Dictionary<string, object>
            {
                { "code", invite.Code },
                { "host", invite.Host },
                { "port", invite.Port },
                { "server", invite.Server }
            };
            if (!string.IsNullOrEmpty(invite.Fingerprint))
            {
                outDict["fingerprint"] = invite.Fingerprint;
            }
            if (!string.IsNullOrEmpty(invite.Scheme))
            {
                outDict["scheme"] = invite.Scheme;
            }
            return outDict;
        }

        public static bool InviteUsesCustomServer(PsyNetInvite invite, PsyNetEndpoint configured)
        {
            if (configured == null)
            {
                return true;
            }
            return !string.Equals(invite.Host, configured.Host, StringComparison.OrdinalIgnoreCase) || invite.Port != configured.Port;
        }

        public static PsyNetInvite ExtractInviteArg(IList<string> argv, IEnumerable<string> allowedSchemes = null)
        {
            if (argv == null)
            {
                return null;
            }
            for (int i = 0; i < argv.Count; i++)
            {
                string arg = argv[i] ?? string.Empty;
                if (arg == "--join" && i + 1 < argv.Count)
                {
                    return PsyNetClient.ParseInvite(argv[i + 1], PsyNetClient.DefaultPort, allowedSchemes);
                }
                if (arg.StartsWith("--join=", StringComparison.Ordinal))
                {
                    return PsyNetClient.ParseInvite(arg.Substring("--join=".Length), PsyNetClient.DefaultPort, allowedSchemes);
                }
                if (arg.IndexOf("://", StringComparison.Ordinal) >= 0)
                {
                    PsyNetInvite parsed = PsyNetClient.ParseInvite(arg, PsyNetClient.DefaultPort, allowedSchemes);
                    if (parsed != null)
                    {
                        return parsed;
                    }
                }
            }
            return null;
        }

        public static byte[] EncodeDiscordFrame(uint opcode, IDictionary<string, object> payload)
        {
            string json = MiniJson.Write(payload, false);
            byte[] body = Encoding.UTF8.GetBytes(json);
            if (body.Length > DiscordMaxFrameBytes)
            {
                throw new InvalidOperationException("Discord IPC frame exceeds 65536 bytes");
            }
            byte[] outBuf = new byte[8 + body.Length];
            WriteUInt32LE(outBuf, 0, opcode);
            WriteUInt32LE(outBuf, 4, (uint)body.Length);
            Buffer.BlockCopy(body, 0, outBuf, 8, body.Length);
            return outBuf;
        }

        public static bool TryDecodeDiscordFrame(
            byte[] data,
            int count,
            out uint opcode,
            out Dictionary<string, object> payload,
            out int consumed)
        {
            opcode = 0;
            payload = null;
            consumed = 0;
            if (data == null || count < 8)
            {
                return false;
            }
            opcode = ReadUInt32LE(data, 0);
            uint len = ReadUInt32LE(data, 4);
            if (len > DiscordMaxFrameBytes || count < 8 + (int)len)
            {
                return false;
            }
            string json = Encoding.UTF8.GetString(data, 8, (int)len);
            object parsed = MiniJson.Parse(json);
            payload = parsed as Dictionary<string, object>;
            if (payload == null)
            {
                return false;
            }
            consumed = 8 + (int)len;
            return true;
        }

        public static PsyNetInvite ParseDiscordActivityJoin(
            IDictionary<string, object> payload,
            IEnumerable<string> allowedSchemes = null)
        {
            if (payload == null)
            {
                return null;
            }
            object cmdObj;
            object evtObj;
            object dataObj;
            if (!payload.TryGetValue("cmd", out cmdObj) || !string.Equals(cmdObj as string, "DISPATCH", StringComparison.Ordinal))
            {
                return null;
            }
            if (!payload.TryGetValue("evt", out evtObj) || !string.Equals(evtObj as string, "ACTIVITY_JOIN", StringComparison.Ordinal))
            {
                return null;
            }
            if (!payload.TryGetValue("data", out dataObj))
            {
                return null;
            }
            var data = dataObj as IDictionary<string, object>;
            object secretObj;
            if (data == null || !data.TryGetValue("secret", out secretObj) || !(secretObj is string))
            {
                return null;
            }
            return PsyNetClient.ParseInvite((string)secretObj, PsyNetClient.DefaultPort, allowedSchemes);
        }

        public static List<string> CandidatePipeNames()
        {
            var list = new List<string>(10);
            for (int i = 0; i < 10; i++)
            {
                list.Add("discord-ipc-" + i.ToString(CultureInfo.InvariantCulture));
            }
            return list;
        }

        private static void WriteUInt32LE(byte[] buf, int offset, uint val)
        {
            buf[offset] = (byte)(val & 0xFF);
            buf[offset + 1] = (byte)((val >> 8) & 0xFF);
            buf[offset + 2] = (byte)((val >> 16) & 0xFF);
            buf[offset + 3] = (byte)((val >> 24) & 0xFF);
        }

        private static uint ReadUInt32LE(byte[] buf, int offset)
        {
            return (uint)buf[offset]
                | ((uint)buf[offset + 1] << 8)
                | ((uint)buf[offset + 2] << 16)
                | ((uint)buf[offset + 3] << 24);
        }
    }

    public sealed class DiscordJoinListener : IDisposable
    {
        private readonly string _appId;
        private readonly IEnumerable<string> _allowedSchemes;
        private readonly Action<PsyNetInvite> _onInvite;
        private volatile bool _stopRequested;
        private Thread _thread;

        public DiscordJoinListener(
            string appId,
            Action<PsyNetInvite> onInvite,
            IEnumerable<string> allowedSchemes = null)
        {
            _appId = (appId ?? string.Empty).Trim();
            _onInvite = onInvite;
            _allowedSchemes = allowedSchemes;
        }

        public void Start()
        {
            if (string.IsNullOrEmpty(_appId) || !IsDigits(_appId) || _thread != null)
            {
                return;
            }
            _stopRequested = false;
            _thread = new Thread(RunLoop) { IsBackground = true, Name = "psylaunch-discord-ipc" };
            _thread.Start();
        }

        public void Stop()
        {
            _stopRequested = true;
            if (_thread != null)
            {
                try { _thread.Join(1000); } catch { }
                _thread = null;
            }
        }

        public void Dispose()
        {
            Stop();
        }

        private static bool IsDigits(string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] < '0' || s[i] > '9') return false;
            }
            return s.Length > 0;
        }

        private void RunLoop()
        {
            while (!_stopRequested)
            {
                bool connected = false;
                List<string> pipes = JoinIpc.CandidatePipeNames();
                for (int i = 0; i < pipes.Count; i++)
                {
                    if (_stopRequested) return;
                    try
                    {
                        using (var pipe = new NamedPipeClientStream(".", pipes[i], PipeDirection.InOut, PipeOptions.None))
                        {
                            pipe.Connect(200);
                            connected = true;
                            ServePipe(pipe);
                            break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                Thread.Sleep(connected ? 1000 : 2000);
            }
        }

        private void ServePipe(NamedPipeClientStream pipe)
        {
            byte[] hs = JoinIpc.EncodeDiscordFrame(
                JoinIpc.DiscordOpHandshake,
                new Dictionary<string, object> { { "v", 1 }, { "client_id", _appId } });
            pipe.Write(hs, 0, hs.Length);
            pipe.Flush();

            var acc = new List<byte>();
            byte[] chunk = new byte[4096];
            bool subscribed = false;

            while (!_stopRequested && pipe.IsConnected)
            {
                int n = pipe.Read(chunk, 0, chunk.Length);
                if (n <= 0)
                {
                    return;
                }
                for (int i = 0; i < n; i++)
                {
                    acc.Add(chunk[i]);
                }

                uint opcode;
                Dictionary<string, object> payload;
                int consumed;
                while (JoinIpc.TryDecodeDiscordFrame(acc.ToArray(), acc.Count, out opcode, out payload, out consumed))
                {
                    acc.RemoveRange(0, consumed);
                    if (opcode == JoinIpc.DiscordOpClose)
                    {
                        return;
                    }
                    if (opcode == JoinIpc.DiscordOpPing)
                    {
                        byte[] pong = JoinIpc.EncodeDiscordFrame(JoinIpc.DiscordOpPong, payload);
                        pipe.Write(pong, 0, pong.Length);
                        pipe.Flush();
                        continue;
                    }
                    if (opcode == JoinIpc.DiscordOpFrame)
                    {
                        object cmdObj;
                        object evtObj;
                        if (!subscribed && payload.TryGetValue("cmd", out cmdObj) && (cmdObj as string) == "DISPATCH"
                            && payload.TryGetValue("evt", out evtObj) && (evtObj as string) == "READY")
                        {
                            subscribed = true;
                            byte[] sub = JoinIpc.EncodeDiscordFrame(
                                JoinIpc.DiscordOpFrame,
                                new Dictionary<string, object>
                                {
                                    { "cmd", "SUBSCRIBE" },
                                    { "evt", "ACTIVITY_JOIN" },
                                    { "args", new Dictionary<string, object>() },
                                    { "nonce", Guid.NewGuid().ToString("N") }
                                });
                            pipe.Write(sub, 0, sub.Length);
                            pipe.Flush();
                        }
                        PsyNetInvite invite = JoinIpc.ParseDiscordActivityJoin(payload, _allowedSchemes);
                        if (invite != null && _onInvite != null)
                        {
                            _onInvite(invite);
                        }
                    }
                }
            }
        }
    }
}
