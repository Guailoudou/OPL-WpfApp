using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace OPL_WpfApp.Utils
{
    public enum OpenP2pLogEventKind
    {
        ServiceOnline,
        ServiceOffline,
        TunnelListeningStarted,
        TunnelListeningEnded,
        LoginError,
        NodeConnectFailed,
        PortConflict,
        DnsError,
        PeerOfflineAutoReconnect,
        PeerOffline,
        PeerOnline,
        NatDetected,
        LoginSucceeded
    }

    public sealed class OpenP2pLogEvent
    {
        public OpenP2pLogEventKind Kind { get; }
        public string Protocol { get; }
        public int Port { get; }
        public string PeerId { get; }
        public string NatType { get; }
        public string PublicIp { get; }
        public string NodeId { get; }

        public bool HasPortInfo => !string.IsNullOrEmpty(Protocol) && Port > 0;
        public string StateKey => HasPortInfo ? Protocol + ":" + Port : null;

        public OpenP2pLogEvent(
            OpenP2pLogEventKind kind,
            string protocol = null,
            int port = 0,
            string peerId = null,
            string natType = null,
            string publicIp = null,
            string nodeId = null)
        {
            Kind = kind;
            Protocol = protocol;
            Port = port;
            PeerId = peerId;
            NatType = natType;
            PublicIp = publicIp;
            NodeId = nodeId;
        }
    }

    /// <summary>
    /// Stateless parser that translates raw openp2p stdout lines into typed domain events.
    /// </summary>
    public static class OpenP2pLogParser
    {
        private static readonly Regex ListenPortDirectRegex = new Regex(
            @"LISTEN\s+ON\s+PORT\s+(tcp|udp):(\d+)\s+(START|END)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ListenPortFallbackRegex = new Regex(
            @"\bPORT\s+(tcp|udp):(\d+)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex StartWordRegex = new Regex(
            @"\bSTART\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex EndWordRegex = new Regex(
            @"\bEND\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PortConflictListenRegex = new Regex(
            @"listen\s+(tcp|udp)\d*\s+(?:0\.0\.0\.0|\[::\]|\[[^\]]+\]|localhost|[\w\.-]+):(\d+)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PortConflictFallbackRegex = new Regex(
            @"\b(tcp|udp)\d*\s*[:\s]\s*(?:[^\s:]+:)?(\d+)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PeerOfflineRegex = new Regex(
            @"(?:checkDirectTunnel|checkRelayTunnel|INFO)\s+([^\s,]+)\s+offline\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PeerOnlineRetryRegex = new Regex(
            @"(?:^|\s)([^\s,]+)\s+online,\s*retryApp\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DirectTunnelOkRegex = new Regex(
            @"buildDirectTunnel\s+ok\.\s+([^\s,]+)\s+use\s+tid\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex RelayTunnelOkRegex = new Regex(
            @"buildRelayTunnel\s+([^\s,]+)\s+use\s+tunnel\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex NatTypeRegex = new Regex(
            @"NAT\s+type\s*:\s*(\w+)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PublicIpRegex = new Regex(
            @"publicIP\s*:\s*(\d{1,3}(?:\.\d{1,3}){3})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex LoginNodeRegex = new Regex(
            @"\bnode=([^\s,]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static IReadOnlyList<OpenP2pLogEvent> ParseLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return Array.Empty<OpenP2pLogEvent>();

            var events = new List<OpenP2pLogEvent>(2);

            if (line.IndexOf("autorunApp start", StringComparison.Ordinal) >= 0)
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.ServiceOnline));

            if (line.IndexOf("autorunApp end", StringComparison.Ordinal) >= 0)
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.ServiceOffline));

            if (line.IndexOf("LISTEN ON PORT", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                OpenP2pLogEvent listenEvent = TryParseListenEvent(line);
                if (listenEvent != null)
                    events.Add(listenEvent);
            }

            if (line.IndexOf("ERROR P2PNetwork login error", StringComparison.Ordinal) >= 0)
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.LoginError));
            else if (IsNodeConnectFailureLine(line))
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.NodeConnectFailed));

            if (line.IndexOf("Only one usage of each socket address", StringComparison.OrdinalIgnoreCase) >= 0)
                events.Add(ParsePortConflict(line));

            if (line.IndexOf("no such host", StringComparison.OrdinalIgnoreCase) >= 0)
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.DnsError));

            if (line.IndexOf("it will auto reconnect when peer node online", StringComparison.Ordinal) >= 0)
            {
                Match peerMatch = PeerOfflineRegex.Match(line);
                if (peerMatch.Success && !IsIgnoredPeerToken(peerMatch.Groups[1].Value))
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PeerOfflineAutoReconnect, peerId: peerMatch.Groups[1].Value));
            }

            if (line.IndexOf("peer offline", StringComparison.OrdinalIgnoreCase) >= 0)
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PeerOffline));

            string onlinePeer = TryParseOnlinePeer(line);
            if (!string.IsNullOrEmpty(onlinePeer))
                events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PeerOnline, peerId: onlinePeer));

            if (line.IndexOf("NAT type", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Match natMatch = NatTypeRegex.Match(line);
                Match ipMatch = PublicIpRegex.Match(line);
                if (natMatch.Success || ipMatch.Success)
                {
                    events.Add(new OpenP2pLogEvent(
                        OpenP2pLogEventKind.NatDetected,
                        natType: natMatch.Success ? natMatch.Groups[1].Value : null,
                        publicIp: ipMatch.Success ? ipMatch.Groups[1].Value : null));
                }
            }

            if (line.IndexOf("login ok", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Match nodeMatch = LoginNodeRegex.Match(line);
                if (nodeMatch.Success)
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.LoginSucceeded, nodeId: nodeMatch.Groups[1].Value));
            }

            return events;
        }

        private static OpenP2pLogEvent TryParseListenEvent(string line)
        {
            Match direct = ListenPortDirectRegex.Match(line);
            if (direct.Success && TryParsePort(direct.Groups[2].Value, out int directPort))
            {
                string proto = direct.Groups[1].Value.ToLowerInvariant();
                bool isStart = string.Equals(direct.Groups[3].Value, "START", StringComparison.OrdinalIgnoreCase);
                return new OpenP2pLogEvent(
                    isStart ? OpenP2pLogEventKind.TunnelListeningStarted : OpenP2pLogEventKind.TunnelListeningEnded,
                    protocol: proto,
                    port: directPort);
            }

            Match fallback = ListenPortFallbackRegex.Match(line);
            if (!fallback.Success || !TryParsePort(fallback.Groups[2].Value, out int fallbackPort))
                return null;

            string protocol = fallback.Groups[1].Value.ToLowerInvariant();
            if (StartWordRegex.IsMatch(line))
                return new OpenP2pLogEvent(OpenP2pLogEventKind.TunnelListeningStarted, protocol: protocol, port: fallbackPort);
            if (EndWordRegex.IsMatch(line))
                return new OpenP2pLogEvent(OpenP2pLogEventKind.TunnelListeningEnded, protocol: protocol, port: fallbackPort);

            return null;
        }

        private static OpenP2pLogEvent ParsePortConflict(string line)
        {
            Match match = PortConflictListenRegex.Match(line);
            if (!match.Success)
                match = PortConflictFallbackRegex.Match(line);

            if (match.Success && TryParsePort(match.Groups[2].Value, out int port))
            {
                return new OpenP2pLogEvent(
                    OpenP2pLogEventKind.PortConflict,
                    protocol: match.Groups[1].Value.ToLowerInvariant(),
                    port: port);
            }

            return new OpenP2pLogEvent(OpenP2pLogEventKind.PortConflict);
        }

        private static string TryParseOnlinePeer(string line)
        {
            if (line.IndexOf("online, retryApp", StringComparison.Ordinal) >= 0)
            {
                Match m = PeerOnlineRetryRegex.Match(line);
                if (m.Success && !IsIgnoredPeerToken(m.Groups[1].Value))
                    return m.Groups[1].Value;
            }

            if (line.IndexOf("buildDirectTunnel ok.", StringComparison.Ordinal) >= 0)
            {
                Match m = DirectTunnelOkRegex.Match(line);
                if (m.Success && !IsIgnoredPeerToken(m.Groups[1].Value))
                    return m.Groups[1].Value;
            }

            if (line.IndexOf("buildRelayTunnel", StringComparison.Ordinal) >= 0)
            {
                Match m = RelayTunnelOkRegex.Match(line);
                if (m.Success && !IsIgnoredPeerToken(m.Groups[1].Value))
                    return m.Groups[1].Value;
            }

            return null;
        }

        private static bool IsNodeConnectFailureLine(string line)
        {
            bool isErrorLine = line.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isErrorLine)
                return false;

            if (line.IndexOf("P2PNetwork", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("fail", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            if (line.IndexOf("websocket", StringComparison.OrdinalIgnoreCase) >= 0 &&
                (line.IndexOf("bad handshake", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("i/o timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("connectex", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 line.IndexOf("connection refused", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }

            return false;
        }

        private static bool IsIgnoredPeerToken(string token)
        {
            return string.IsNullOrWhiteSpace(token)
                || string.Equals(token, "peer", StringComparison.OrdinalIgnoreCase)
                || string.Equals(token, "P2PNetwork", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParsePort(string value, out int port)
        {
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out port)
                && port > 0 && port <= 65535;
        }
    }
}
