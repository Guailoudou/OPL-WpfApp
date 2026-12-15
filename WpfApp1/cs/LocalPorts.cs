using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace userdata
{
    internal static class LocalPorts
    {
        [Flags]
        private enum Transport { Tcp = 1, Udp = 2, Both = Tcp | Udp }

        private sealed class Listener
        {
            public string Name;
            public Transport Protocol;
            public bool Loopback;
            public int Original;
            public int Selected;
            public Action<int> Apply;

            public bool Available(int port)
            {
                var address = Loopback ? IPAddress.Loopback :
                    Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any;
                return ((Protocol & Transport.Tcp) == 0 || CanBind(address, port, ProtocolType.Tcp)) &&
                       ((Protocol & Transport.Udp) == 0 || CanBind(address, port, ProtocolType.Udp));
            }
        }

        private static bool CanBind(IPAddress address, int port, ProtocolType protocol)
        {
            bool tcp = protocol == ProtocolType.Tcp;
            using (var socket = new Socket(address.AddressFamily, tcp ? SocketType.Stream : SocketType.Dgram, protocol))
            {
                if (address.AddressFamily == AddressFamily.InterNetworkV6)
                    socket.DualMode = true;
                socket.ExclusiveAddressUse = true;
                try
                {
                    socket.Bind(new IPEndPoint(address, port));
                    if (tcp) socket.Listen(1);
                    return true;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse ||
                                                 ex.SocketErrorCode == SocketError.AccessDenied)
                {
                    return false;
                }
            }
        }

        internal static bool Check(Config config, bool fast, App host, Func<string, bool> confirm, out bool changed)
        {
            changed = false;
            var listeners = new List<Listener>();
            if (config.Network.PublicIPPort != 0)
                listeners.Add(new Listener { Name = "核心监听", Protocol = Transport.Both,
                    Original = config.Network.PublicIPPort, Apply = p => config.Network.PublicIPPort = p });
            if (host != null)
                listeners.Add(new Listener { Name = "组网房主", Protocol = Transport.Udp,
                    Original = host.SrcPort, Apply = p => host.SrcPort = p });

            foreach (var app in config.Apps)
            {
                if (app == null || app.Enabled == 0) continue;
                if (string.IsNullOrWhiteSpace(app.PeerNode) ||
                    string.Equals(app.PeerNode.Trim(), config.Network.Node, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"隧道「{app.AppName}」的对端 UID 为空或与本机相同，请修改或停用该隧道。");

                bool udp = string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase);
                bool local = app.Whitelist == "127.0.0.1" || app.Whitelist == "localhost" || app.Whitelist == "::1";
                listeners.Add(new Listener { Name = $"{app.AppName} → {app.PeerNode}:{app.DstPort}",
                    Protocol = udp ? Transport.Udp : Transport.Tcp, Loopback = fast || (!udp && local),
                    Original = app.SrcPort, Apply = p => app.SrcPort = p });
            }

            while (true)
            {
                var reserved = new Dictionary<int, Transport>();
                var conflicts = new List<Listener>();
                foreach (var item in listeners)
                {
                    int port = item.Original;
                    if (port < 1 || port > 65535)
                        throw new InvalidOperationException($"{item.Name} 的本地端口必须在 1 到 65535 之间。");
                    reserved.TryGetValue(port, out var used);
                    if ((used & item.Protocol) != 0 || !item.Available(port))
                        conflicts.Add(item);
                    reserved[port] = used | item.Protocol;
                    item.Selected = port;
                }
                if (conflicts.Count == 0) return true;

                // 先保留所有原端口，避免建议占用后续规则的端口。
                var suggestions = new List<string>();
                foreach (var item in conflicts)
                {
                    int port = Nearby(item.Original).FirstOrDefault(p =>
                        (!reserved.TryGetValue(p, out var used) || (used & item.Protocol) == 0) && item.Available(p));
                    if (port == 0) throw new InvalidOperationException($"{item.Name} 找不到可用的本地端口。");
                    reserved.TryGetValue(port, out var existing);
                    reserved[port] = existing | item.Protocol;
                    item.Selected = port;
                    string protocol = item.Protocol == Transport.Both ? "TCP/UDP" : item.Protocol.ToString().ToUpperInvariant();
                    suggestions.Add($"{item.Name}\n{protocol} 本地端口   {item.Original} → {port}");
                }
                if (!confirm(string.Join("\n\n", suggestions))) return false;
                // 弹窗期间也可能有其他程序启动，整批复查通过才应用。
                if (!listeners.All(item => item.Available(item.Selected))) continue;
                foreach (var item in conflicts) item.Apply(item.Selected);
                changed = true;
                return true;
            }
        }

        private static IEnumerable<int> Nearby(int port)
        {
            for (int d = 1; port + d <= 65535 || port - d >= 1; d++)
            {
                if (port + d <= 65535) yield return port + d;
                if (port - d >= 1) yield return port - d;
            }
        }
    }
}
