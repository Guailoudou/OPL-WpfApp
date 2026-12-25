using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OPL_WpfApp.Utils;

namespace userdata
{
    internal class Multicast
    {
        private const string MulticastGroup = "224.0.2.60";
        private const int MulticastPort = 4445;
        private const int BroadcastIntervalMs = 1500;
        private const int SlpProbeTimeoutMs = 2000;
        private const int SlpInitialDelayMs = 300;
        private const int SlpMaxAttempts = 5;
        private const int SlpRetryIntervalMs = 5000;
        private const int SlpPlayerRefreshIntervalMs = 15000;

        private static readonly object Sync = new object();
        private static readonly Dictionary<int, BroadcastEntry> ActiveEntries = new Dictionary<int, BroadcastEntry>();
        private static readonly Dictionary<int, CancellationTokenSource> PendingProbes = new Dictionary<int, CancellationTokenSource>();
        private static readonly Regex McKeywordRegex = new Regex(@"(?<![a-z])mc(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static CancellationTokenSource _loopCts;
        private static Task _loopTask;
        private static long _sessionGeneration;

        public sealed class McServerInfo
        {
            public string VersionName { get; set; }
            public int? PlayersOnline { get; set; }
            public int? PlayersMax { get; set; }
        }

        public sealed class ServerStatusResult
        {
            public string Host { get; set; }
            public int Port { get; set; }
            public bool TcpReachable { get; set; }
            public int LatencyMs { get; set; }
            public bool IsMinecraft { get; set; }
            public string VersionName { get; set; }
            public int? ProtocolVersion { get; set; }
            public int? PlayersOnline { get; set; }
            public int? PlayersMax { get; set; }
            public List<string> SamplePlayers { get; set; }
            public string MotdText { get; set; }
            public string FaviconBase64 { get; set; }
            public string ErrorMessage { get; set; }
        }

        public static event Action<int, McServerInfo> McStatusChanged;

        private sealed class BroadcastEntry
        {
            public int Port { get; set; }
            public string TunnelName { get; set; }
            public string Motd { get; set; }
            public bool SlpVerified { get; set; }
            public DateTime LastRefreshUtc { get; set; }
            public bool RefreshInFlight { get; set; }
        }

        public Multicast()
        {
        }

        public static bool IsMulticastOpen()
        {
            lock (Sync)
            {
                return ActiveEntries.Count > 0;
            }
        }

        /// <summary>
        /// 异步探测已连接的 TCP 隧道是否为 Minecraft Java 服务端（SLP 协议，最多尝试 5 次，每次间隔 5 秒），
        /// 识别成功后展示版本与在线人数并加入虚拟局域网多播列表；支持多条 MC 隧道并存。
        /// </summary>
        public static async Task RegisterTcpTunnelAsync(int srcPort, string tunnelName, int dstPort)
        {
            if (srcPort < 1 || srcPort > 65535)
                return;

            long generation;
            CancellationTokenSource probeCts;
            lock (Sync)
            {
                generation = _sessionGeneration;
                if (PendingProbes.TryGetValue(srcPort, out CancellationTokenSource existing))
                {
                    try { existing.Cancel(); existing.Dispose(); } catch { }
                }
                probeCts = new CancellationTokenSource();
                PendingProbes[srcPort] = probeCts;
            }

            CancellationToken ct = probeCts.Token;
            bool fallbackAdded = false;
            bool isFallbackCandidate = IsLikelyMinecraftFallback(tunnelName, dstPort);

            try
            {
                await Task.Delay(SlpInitialDelayMs, ct).ConfigureAwait(false);

                for (int attempt = 1; attempt <= SlpMaxAttempts && !ct.IsCancellationRequested; attempt++)
                {
                    SlpProbeResult probe = await ProbeMinecraftSlpAsync(srcPort, SlpProbeTimeoutMs, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested)
                        return;

                    if (probe.IsMinecraft)
                    {
                        string motd = BuildMotd(tunnelName, probe.VersionName);
                        string reason = BuildSlpLogReason(probe);
                        AddOrUpdateEntry(generation, srcPort, tunnelName, motd, slpVerified: true, reason: reason);
                        NotifyMcStatusChanged(srcPort, new McServerInfo
                        {
                            VersionName = probe.VersionName,
                            PlayersOnline = probe.PlayersOnline,
                            PlayersMax = probe.PlayersMax
                        });
                        return;
                    }

                    // 符合 MC 端口/名称兜底条件时，首次未命中即先开启基础广播，同时继续后续 SLP 探测以补全版本与在线人数
                    if (!fallbackAdded && isFallbackCandidate)
                    {
                        fallbackAdded = true;
                        string fallbackMotd = BuildMotd(tunnelName, null);
                        AddOrUpdateEntry(generation, srcPort, tunnelName, fallbackMotd, slpVerified: false, reason: "按端口/名称兜底识别为 MC");
                    }

                    if (attempt < SlpMaxAttempts)
                        await Task.Delay(SlpRetryIntervalMs, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // 隧道断开或服务已停止，安静退出
            }
            catch (Exception ex)
            {
                Logger.Log($"[警告] MC 局域网探测异常 (端口 {srcPort})：{ex.Message}", "警告");
            }
            finally
            {
                lock (Sync)
                {
                    if (PendingProbes.TryGetValue(srcPort, out CancellationTokenSource current) &&
                        ReferenceEquals(current, probeCts))
                    {
                        PendingProbes.Remove(srcPort);
                    }
                }
                try { probeCts.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// 隧道断开时立即取消探测并从局域网广播列表中移除，避免残留失效房间。
        /// </summary>
        public static void UnregisterPort(int srcPort)
        {
            if (srcPort < 1 || srcPort > 65535)
                return;

            bool removed;
            bool shouldStopLoop = false;
            CancellationTokenSource ctsToStop = null;

            lock (Sync)
            {
                if (PendingProbes.TryGetValue(srcPort, out CancellationTokenSource probeCts))
                {
                    PendingProbes.Remove(srcPort);
                    try { probeCts.Cancel(); } catch { }
                }

                removed = ActiveEntries.Remove(srcPort);
                if (removed && ActiveEntries.Count == 0 && _loopCts != null)
                {
                    shouldStopLoop = true;
                    ctsToStop = _loopCts;
                    _loopCts = null;
                    _loopTask = null;
                }
            }

            if (removed)
                Logger.Log($"[提示]移除虚拟局域网发现 port:{srcPort}");

            NotifyMcStatusChanged(srcPort, null);

            if (shouldStopLoop && ctsToStop != null)
            {
                try { ctsToStop.Cancel(); } catch { }
            }
        }

        /// <summary>
        /// 停止所有虚拟局域网发现广播并取消进行中的探测。
        /// </summary>
        public static void Stop()
        {
            bool hadEntries;
            List<int> clearedPorts;
            CancellationTokenSource ctsToStop;
            List<CancellationTokenSource> probesToCancel;

            lock (Sync)
            {
                _sessionGeneration++;
                hadEntries = ActiveEntries.Count > 0;
                clearedPorts = ActiveEntries.Keys.ToList();
                ActiveEntries.Clear();

                probesToCancel = PendingProbes.Values.ToList();
                PendingProbes.Clear();

                ctsToStop = _loopCts;
                _loopCts = null;
                _loopTask = null;
            }

            foreach (int p in clearedPorts)
                NotifyMcStatusChanged(p, null);

            foreach (CancellationTokenSource probe in probesToCancel)
            {
                try { probe.Cancel(); } catch { }
            }

            if (ctsToStop != null)
            {
                try { ctsToStop.Cancel(); } catch { }
            }

            if (hadEntries)
                Logger.Log("[提示]关闭虚拟局域网发现");
        }

        private static void AddOrUpdateEntry(long expectedGeneration, int port, string tunnelName, string motd, bool slpVerified, string reason)
        {
            bool startLoop = false;
            CancellationToken loopToken = CancellationToken.None;
            long currentGen;

            lock (Sync)
            {
                if (_sessionGeneration != expectedGeneration)
                    return;

                currentGen = _sessionGeneration;
                ActiveEntries[port] = new BroadcastEntry
                {
                    Port = port,
                    TunnelName = tunnelName,
                    Motd = motd,
                    SlpVerified = slpVerified,
                    LastRefreshUtc = DateTime.UtcNow,
                    RefreshInFlight = false
                };

                if (_loopCts == null || _loopTask == null || _loopTask.IsCompleted)
                {
                    _loopCts = new CancellationTokenSource();
                    loopToken = _loopCts.Token;
                    startLoop = true;
                }
            }

            Logger.Log($"[提示]开启虚拟局域网发现 to:{port}（{reason}）");

            if (startLoop)
            {
                Task task = Task.Run(() => BroadcastLoopAsync(currentGen, loopToken));
                lock (Sync)
                {
                    _loopTask = task;
                }
            }
        }

        private static async Task BroadcastLoopAsync(long generation, CancellationToken ct)
        {
            try
            {
                using (var client = new UdpClient(0))
                {
                    var remoteEP = new IPEndPoint(IPAddress.Parse(MulticastGroup), MulticastPort);
                    byte[] ttl = { 2 };
                    client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, ttl);

                    while (!ct.IsCancellationRequested)
                    {
                        BroadcastEntry[] snapshot;
                        List<BroadcastEntry> toRefresh = null;
                        DateTime now = DateTime.UtcNow;

                        lock (Sync)
                        {
                            if (ActiveEntries.Count == 0)
                                break;
                            snapshot = ActiveEntries.Values.ToArray();
                            foreach (BroadcastEntry entry in snapshot)
                            {
                                if (entry.SlpVerified && !entry.RefreshInFlight &&
                                    (now - entry.LastRefreshUtc).TotalMilliseconds >= SlpPlayerRefreshIntervalMs)
                                {
                                    entry.RefreshInFlight = true;
                                    if (toRefresh == null)
                                        toRefresh = new List<BroadcastEntry>();
                                    toRefresh.Add(entry);
                                }
                            }
                        }

                        if (toRefresh != null)
                        {
                            foreach (BroadcastEntry entry in toRefresh)
                                _ = RefreshEntryStatusAsync(generation, entry.Port, entry.TunnelName, ct);
                        }

                        foreach (BroadcastEntry entry in snapshot)
                        {
                            if (ct.IsCancellationRequested)
                                break;

                            string message = $"[MOTD]{entry.Motd}[/MOTD][AD]{entry.Port}[/AD]";
                            byte[] data = Encoding.UTF8.GetBytes(message);
                            try
                            {
                                await client.SendAsync(data, data.Length, remoteEP).ConfigureAwait(false);
                            }
                            catch { }
                        }

                        await Task.Delay(BroadcastIntervalMs, ct).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Logger.Log($"[警告] 虚拟局域网广播异常退出：{ex.Message}", "警告");
            }
        }

        private static async Task RefreshEntryStatusAsync(long expectedGeneration, int port, string tunnelName, CancellationToken ct)
        {
            try
            {
                SlpProbeResult probe = await ProbeMinecraftSlpAsync(port, SlpProbeTimeoutMs, ct).ConfigureAwait(false);
                bool shouldNotify = false;
                lock (Sync)
                {
                    if (_sessionGeneration != expectedGeneration || !ActiveEntries.TryGetValue(port, out BroadcastEntry entry))
                        return;

                    entry.LastRefreshUtc = DateTime.UtcNow;
                    entry.RefreshInFlight = false;
                    if (probe.IsMinecraft)
                    {
                        entry.Motd = BuildMotd(tunnelName, probe.VersionName);
                        shouldNotify = true;
                    }
                }

                if (shouldNotify)
                {
                    NotifyMcStatusChanged(port, new McServerInfo
                    {
                        VersionName = probe.VersionName,
                        PlayersOnline = probe.PlayersOnline,
                        PlayersMax = probe.PlayersMax
                    });
                }
            }
            catch
            {
                lock (Sync)
                {
                    if (_sessionGeneration == expectedGeneration && ActiveEntries.TryGetValue(port, out BroadcastEntry entry))
                    {
                        entry.LastRefreshUtc = DateTime.UtcNow;
                        entry.RefreshInFlight = false;
                    }
                }
            }
        }

        private static void NotifyMcStatusChanged(int port, McServerInfo info)
        {
            try
            {
                McStatusChanged?.Invoke(port, info);
            }
            catch { }
        }

        internal static bool IsLikelyMinecraftFallback(string tunnelName, int dstPort)
        {
            if (dstPort == 25565)
                return true;

            if (string.IsNullOrWhiteSpace(tunnelName))
                return false;

            if (tunnelName.IndexOf("minecraft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                tunnelName.IndexOf("我的世界", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            return McKeywordRegex.IsMatch(tunnelName);
        }

        private static string BuildSlpLogReason(SlpProbeResult probe)
        {
            var sb = new StringBuilder("SLP 识别为 MC");
            if (!string.IsNullOrEmpty(probe.VersionName))
                sb.Append(' ').Append(probe.VersionName);
            if (probe.PlayersOnline.HasValue)
            {
                sb.Append("，在线 ");
                if (probe.PlayersMax.HasValue && probe.PlayersMax.Value > 0)
                    sb.Append(probe.PlayersOnline.Value).Append('/').Append(probe.PlayersMax.Value);
                else
                    sb.Append(probe.PlayersOnline.Value).Append(" 人");
            }
            return sb.ToString();
        }

        internal static string BuildMotd(string tunnelName, string mcVersion)
        {
            string safeName = SanitizeMotdPart(tunnelName);
            if (string.IsNullOrEmpty(safeName))
                safeName = "远程世界";

            string safeVersion = SanitizeMotdPart(mcVersion);
            if (!string.IsNullOrEmpty(safeVersion))
                return $"§2§l[OPL]§b{safeName} §7({safeVersion})";

            return $"§2§l[OPL]§b{safeName} §7-by GLD";
        }

        private static string SanitizeMotdPart(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;

            string cleaned = value
                .Replace("[", "(")
                .Replace("]", ")")
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim();

            return cleaned.Length > 36 ? cleaned.Substring(0, 36) : cleaned;
        }

        internal readonly struct SlpProbeResult
        {
            public bool IsMinecraft { get; }
            public string VersionName { get; }
            public int? PlayersOnline { get; }
            public int? PlayersMax { get; }

            public SlpProbeResult(bool isMinecraft, string versionName, int? playersOnline, int? playersMax)
            {
                IsMinecraft = isMinecraft;
                VersionName = versionName;
                PlayersOnline = playersOnline;
                PlayersMax = playersMax;
            }
        }

        /// <summary>
        /// 向本地转发端口发送标准 Minecraft Java Server List Ping (SLP) 状态请求以识别 MC 服务端。
        /// </summary>
        internal static async Task<SlpProbeResult> ProbeMinecraftSlpAsync(int port, int timeoutMs, CancellationToken ct)
        {
            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linkedCts.CancelAfter(timeoutMs);
                CancellationToken token = linkedCts.Token;

                using (var tcp = new TcpClient(AddressFamily.InterNetwork))
                using (token.Register(() => { try { tcp.Close(); } catch { } }))
                {
                    try
                    {
                        await tcp.ConnectAsync(IPAddress.Loopback, port).ConfigureAwait(false);
                        NetworkStream stream = tcp.GetStream();

                        byte[] handshake = BuildSlpHandshakePacket("127.0.0.1", (ushort)port);
                        byte[] payload = new byte[handshake.Length + 2];
                        Buffer.BlockCopy(handshake, 0, payload, 0, handshake.Length);
                        payload[handshake.Length] = 0x01;
                        payload[handshake.Length + 1] = 0x00; // Status Request

                        await stream.WriteAsync(payload, 0, payload.Length, token).ConfigureAwait(false);
                        await stream.FlushAsync(token).ConfigureAwait(false);

                        int packetLen = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (packetLen <= 0 || packetLen > 1024 * 1024)
                            return default;

                        int packetId = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (packetId != 0x00)
                            return default;

                        int jsonLen = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (jsonLen <= 0 || jsonLen > 512 * 1024)
                            return default;

                        byte[] jsonBytes = await ReadExactAsync(stream, jsonLen, token).ConfigureAwait(false);
                        if (jsonBytes == null)
                            return default;

                        string json = Encoding.UTF8.GetString(jsonBytes);
                        JObject obj = JObject.Parse(json);
                        bool looksLikeMc = obj["version"] != null || obj["players"] != null || obj["description"] != null;
                        if (!looksLikeMc)
                            return default;

                        string versionName = obj["version"]?["name"]?.Value<string>();
                        int? playersOnline = TryReadNullableInt(obj["players"]?["online"]);
                        int? playersMax = TryReadNullableInt(obj["players"]?["max"]);
                        return new SlpProbeResult(true, versionName, playersOnline, playersMax);
                    }
                    catch
                    {
                        return default;
                    }
                }
            }
        }

        /// <summary>
        /// 探测指定主机与端口的服务器状态（先测 TCP 连通与延迟，再尝试 Minecraft Java SLP 解析版本、人数、MOTD 与图标）。
        /// </summary>
        public static async Task<ServerStatusResult> ProbeServerStatusAsync(string host, int port, int timeoutMs = 4500, CancellationToken ct = default)
        {
            var result = new ServerStatusResult
            {
                Host = (host ?? string.Empty).Trim(),
                Port = port
            };

            if (string.IsNullOrWhiteSpace(result.Host) || port < 1 || port > 65535)
            {
                result.ErrorMessage = "请输入有效的服务器地址和端口（1-65535）。";
                return result;
            }

            using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                linkedCts.CancelAfter(timeoutMs);
                CancellationToken token = linkedCts.Token;

                IPAddress targetIp;
                try
                {
                    if (!IPAddress.TryParse(result.Host, out targetIp))
                    {
                        IPAddress[] addrs = await Dns.GetHostAddressesAsync(result.Host).ConfigureAwait(false);
                        targetIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                            ?? addrs.FirstOrDefault();
                    }
                    if (targetIp == null)
                    {
                        result.ErrorMessage = "无法解析该域名，请检查拼写或网络连接。";
                        return result;
                    }
                }
                catch (Exception ex)
                {
                    result.ErrorMessage = "域名解析失败：" + ex.Message;
                    return result;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                using (var tcp = new TcpClient(targetIp.AddressFamily))
                using (token.Register(() => { try { tcp.Close(); } catch { } }))
                {
                    try
                    {
                        await tcp.ConnectAsync(targetIp, port).ConfigureAwait(false);
                        sw.Stop();
                        result.TcpReachable = true;
                        result.LatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
                    }
                    catch (OperationCanceledException)
                    {
                        result.ErrorMessage = "连接超时，服务器未响应或端口未开放。";
                        return result;
                    }
                    catch (SocketException sex)
                    {
                        result.ErrorMessage = sex.SocketErrorCode == SocketError.ConnectionRefused
                            ? "连接被目标主机拒绝（端口未监听或服务未启动）。"
                            : $"连接失败：{sex.Message}";
                        return result;
                    }
                    catch (Exception ex)
                    {
                        result.ErrorMessage = token.IsCancellationRequested
                            ? "连接超时，服务器未响应或端口未开放。"
                            : "连接失败：" + ex.Message;
                        return result;
                    }

                    // TCP 已连通，尝试 MC Java SLP 握手（使用真实域名，兼容代理/群组服）
                    try
                    {
                        NetworkStream stream = tcp.GetStream();
                        byte[] handshake = BuildSlpHandshakePacket(result.Host, (ushort)port);
                        byte[] payload = new byte[handshake.Length + 2];
                        Buffer.BlockCopy(handshake, 0, payload, 0, handshake.Length);
                        payload[handshake.Length] = 0x01;
                        payload[handshake.Length + 1] = 0x00;

                        var statusSw = System.Diagnostics.Stopwatch.StartNew();
                        await stream.WriteAsync(payload, 0, payload.Length, token).ConfigureAwait(false);
                        await stream.FlushAsync(token).ConfigureAwait(false);

                        int packetLen = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (packetLen <= 0 || packetLen > 1024 * 1024)
                            return result;

                        int packetId = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (packetId != 0x00)
                            return result;

                        int jsonLen = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                        if (jsonLen <= 0 || jsonLen > 512 * 1024)
                            return result;

                        byte[] jsonBytes = await ReadExactAsync(stream, jsonLen, token).ConfigureAwait(false);
                        statusSw.Stop();
                        if (jsonBytes == null)
                            return result;

                        string json = Encoding.UTF8.GetString(jsonBytes);
                        JObject obj = JObject.Parse(json);
                        bool looksLikeMc = obj["version"] != null || obj["players"] != null || obj["description"] != null;
                        if (!looksLikeMc)
                            return result;

                        result.IsMinecraft = true;
                        // 先用端到端 SLP Status 往返耗时覆盖本地 TUN/回环的假 1ms TCP 握手延迟
                        result.LatencyMs = (int)Math.Max(1, statusSw.ElapsedMilliseconds);
                        result.VersionName = StripMcFormatting(obj["version"]?["name"]?.Value<string>());
                        result.ProtocolVersion = TryReadNullableInt(obj["version"]?["protocol"]);
                        result.PlayersOnline = TryReadNullableInt(obj["players"]?["online"]);
                        result.PlayersMax = TryReadNullableInt(obj["players"]?["max"]);
                        result.MotdText = StripMcFormatting(ExtractMcDescription(obj["description"]));

                        string favicon = obj["favicon"]?.Value<string>();
                        if (!string.IsNullOrWhiteSpace(favicon))
                        {
                            int comma = favicon.IndexOf(',');
                            result.FaviconBase64 = comma >= 0 ? favicon.Substring(comma + 1) : favicon;
                        }

                        if (obj["players"]?["sample"] is JArray sampleArr && sampleArr.Count > 0)
                        {
                            var names = new List<string>();
                            foreach (JToken item in sampleArr)
                            {
                                string pName = StripMcFormatting(item?["name"]?.Value<string>());
                                if (!string.IsNullOrWhiteSpace(pName))
                                    names.Add(pName);
                            }
                            if (names.Count > 0)
                                result.SamplePlayers = names;
                        }

                        // 继续发送标准 SLP Ping (0x01) -> Pong (0x01) 测真实应用层 RTT
                        try
                        {
                            long pingToken = DateTime.UtcNow.Ticks;
                            byte[] pingPacket = new byte[10];
                            pingPacket[0] = 0x09; // Packet length = 1 + 8
                            pingPacket[1] = 0x01; // Packet ID: Ping
                            for (int i = 0; i < 8; i++)
                                pingPacket[2 + i] = (byte)((pingToken >> (56 - i * 8)) & 0xFF);

                            var pingSw = System.Diagnostics.Stopwatch.StartNew();
                            await stream.WriteAsync(pingPacket, 0, pingPacket.Length, token).ConfigureAwait(false);
                            await stream.FlushAsync(token).ConfigureAwait(false);

                            int pongLen = await ReadVarIntAsync(stream, token).ConfigureAwait(false);
                            int pongId = pongLen > 0 ? await ReadVarIntAsync(stream, token).ConfigureAwait(false) : -1;
                            if (pongId == 0x01)
                            {
                                byte[] pongPayload = await ReadExactAsync(stream, 8, token).ConfigureAwait(false);
                                pingSw.Stop();
                                if (pongPayload != null)
                                    result.LatencyMs = (int)Math.Max(1, pingSw.ElapsedMilliseconds);
                            }
                        }
                        catch
                        {
                            // 部分代理服不响应 Ping 包，回退保留上方 Status RTT
                        }
                    }
                    catch
                    {
                        // TCP 已连通但非 MC Java SLP 或服务端关闭连接，保留 TcpReachable = true
                    }
                }
            }

            return result;
        }

        private static string ExtractMcDescription(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return string.Empty;

            if (token.Type == JTokenType.String)
                return token.Value<string>() ?? string.Empty;

            var sb = new StringBuilder();
            if (token is JObject obj)
            {
                string text = obj["text"]?.Value<string>();
                if (!string.IsNullOrEmpty(text))
                    sb.Append(text);

                if (obj["extra"] is JArray extra)
                {
                    foreach (JToken child in extra)
                        sb.Append(ExtractMcDescription(child));
                }
            }
            else if (token is JArray arr)
            {
                foreach (JToken child in arr)
                    sb.Append(ExtractMcDescription(child));
            }
            return sb.ToString();
        }

        private static string StripMcFormatting(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            string cleaned = Regex.Replace(text, @"§.", string.Empty);
            cleaned = cleaned.Replace("\r\n", "\n").Replace("\r", "\n");
            var lines = cleaned.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
            return string.Join("\n", lines);
        }

        private static int? TryReadNullableInt(JToken token)
        {
            if (token == null || token.Type == JTokenType.Null)
                return null;
            try
            {
                return token.Value<int>();
            }
            catch
            {
                return null;
            }
        }

        private static byte[] BuildSlpHandshakePacket(string host, ushort port)
        {
            byte[] hostBytes = Encoding.UTF8.GetBytes(host);
            using (var payload = new MemoryStream())
            {
                WriteVarInt(payload, 0x00); // Packet ID: Handshake
                WriteVarInt(payload, 763);  // Protocol version (status query accepted across 1.7-1.21+)
                WriteVarInt(payload, hostBytes.Length);
                payload.Write(hostBytes, 0, hostBytes.Length);
                payload.WriteByte((byte)(port >> 8));
                payload.WriteByte((byte)(port & 0xFF));
                WriteVarInt(payload, 1);    // Next state: 1 (Status)

                byte[] body = payload.ToArray();
                using (var packet = new MemoryStream())
                {
                    WriteVarInt(packet, body.Length);
                    packet.Write(body, 0, body.Length);
                    return packet.ToArray();
                }
            }
        }

        private static void WriteVarInt(Stream stream, int value)
        {
            uint v = (uint)value;
            while ((v & ~0x7Fu) != 0)
            {
                stream.WriteByte((byte)((v & 0x7Fu) | 0x80u));
                v >>= 7;
            }
            stream.WriteByte((byte)v);
        }

        private static async Task<int> ReadVarIntAsync(Stream stream, CancellationToken ct)
        {
            int numRead = 0;
            int result = 0;
            byte[] buf = new byte[1];

            while (true)
            {
                int n = await stream.ReadAsync(buf, 0, 1, ct).ConfigureAwait(false);
                if (n == 0)
                    return -1;

                byte read = buf[0];
                result |= (read & 0x7F) << (7 * numRead);
                numRead++;
                if (numRead > 5)
                    return -1;

                if ((read & 0x80) == 0)
                    return result;
            }
        }

        private static async Task<byte[]> ReadExactAsync(Stream stream, int length, CancellationToken ct)
        {
            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = await stream.ReadAsync(buffer, offset, length - offset, ct).ConfigureAwait(false);
                if (read == 0)
                    return null;
                offset += read;
            }
            return buffer;
        }

        // ==================== 局域网 MC 端口监听（供 Mult.xaml 使用） ====================

        public bool _isRunning = false;
        private UdpClient _udpClient;
        public event EventHandler<string> DataReceived;

        public async Task StartListeningAsync()
        {
            try
            {
                _udpClient = new UdpClient(MulticastPort);
                var groupEP = new IPEndPoint(IPAddress.Parse(MulticastGroup), 0);
                _udpClient.JoinMulticastGroup(groupEP.Address);
                _isRunning = true;
                Logger.Log("开始监听多播消息...");

                while (_isRunning)
                {
                    UdpReceiveResult result = await _udpClient.ReceiveAsync();
                    string receivedMessage = Encoding.UTF8.GetString(result.Buffer);

                    OnDataReceived(receivedMessage);
                    StopListening();
                    _isRunning = false;
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"已关闭监听: {ex.Message}");
            }
            finally
            {
                _udpClient?.Close();
            }
        }

        protected virtual void OnDataReceived(string message)
        {
            DataReceived?.Invoke(this, message);
        }

        public void StopListening()
        {
            _isRunning = false;
            _udpClient?.Close();
            Logger.Log("停止监听多播消息...");
        }
    }
}
