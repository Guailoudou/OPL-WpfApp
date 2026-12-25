using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OPL_WpfApp.Utils;

namespace userdata
{
    internal enum DiagnosticLevel
    {
        Pass,
        Warn,
        Fail
    }

    internal sealed class DiagnosticItem
    {
        public string Title { get; set; }
        public DiagnosticLevel Level { get; set; }
        public string Summary { get; set; }
        public string Detail { get; set; }
        public string Advice { get; set; }
    }

    internal sealed class DiagnosticContext
    {
        public string LocalUid { get; set; }
        public OpenP2pNode SelectedNode { get; set; }
        public IReadOnlyList<OpenP2pNode> AvailableNodes { get; set; }
        public Config CurrentConfig { get; set; }
        public bool IsServiceRunning { get; set; }
        public bool IsEasyTierRunning { get; set; }
        public int ConnectedTunnelCount { get; set; }
    }

    internal sealed class DiagnosticReport
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public string AppVersionText { get; set; } = AppVersion.Display;
        public string NodeName { get; set; }
        public string LocalUid { get; set; }
        public List<DiagnosticItem> Items { get; set; } = new List<DiagnosticItem>();

        public int FailCount => Items.Count(i => i.Level == DiagnosticLevel.Fail);
        public int WarnCount => Items.Count(i => i.Level == DiagnosticLevel.Warn);

        public string ToPlainText()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"===== OPL 网络诊断报告 ({Timestamp:yyyy-MM-dd HH:mm:ss}) =====");
            sb.AppendLine($"版本: {AppVersionText} | 系统: {(Environment.Is64BitOperatingSystem ? "Windows x64" : "Windows x86")} | 节点: {NodeName ?? "未知"} | UID: {LocalUid ?? "未知"}");
            sb.AppendLine();
            foreach (DiagnosticItem item in Items)
            {
                string tag = item.Level == DiagnosticLevel.Pass ? "[正常]"
                    : item.Level == DiagnosticLevel.Warn ? "[注意]" : "[异常]";
                sb.AppendLine($"{tag} {item.Title}: {item.Summary}");
                if (!string.IsNullOrWhiteSpace(item.Detail))
                    sb.AppendLine($"    详情: {item.Detail}");
                if (!string.IsNullOrWhiteSpace(item.Advice))
                    sb.AppendLine($"    建议: {item.Advice}");
            }
            return sb.ToString().TrimEnd();
        }
    }

    internal static class NetworkDiagnosticService
    {
        private static readonly (string Host, int Port)[] StunServers =
        {
            ("stun.fastp2p.top", 3478),
            ("stun.miwifi.com", 3478),
            ("stun.chat.bilibili.com", 3478),
            ("stun.qq.com", 3478),
            ("stun.cloudflare.com", 3478),
            ("stun.l.google.com", 19302)
        };

        public static async Task<DiagnosticReport> RunAsync(DiagnosticContext ctx, CancellationToken ct)
        {
            var report = new DiagnosticReport
            {
                Timestamp = DateTime.Now,
                AppVersionText = AppVersion.Display,
                NodeName = ctx?.SelectedNode?.Name ?? ctx?.CurrentConfig?.Network?.ServerHost ?? "本地自定义配置",
                LocalUid = ctx?.LocalUid ?? string.Empty
            };

            Task<DiagnosticItem> natTask = Task.Run(() => ProbeNatAsync(ct), ct);
            Task<DiagnosticItem> ipv6Task = Task.Run(() => ProbeIpv6Async(ct), ct);
            Task<DiagnosticItem> proxyTask = Task.Run(() => CheckProxyAndTun(), ct);
            Task<DiagnosticItem> nodesTask = Task.Run(() => ProbeNodesAsync(ctx, ct), ct);
            Task<DiagnosticItem> envTask = Task.Run(() => CheckEnvironmentAndCores(ctx), ct);
            Task<DiagnosticItem> portsTask = Task.Run(() => CheckLocalPorts(ctx), ct);

            DiagnosticItem[] results = await Task.WhenAll(
                natTask, ipv6Task, proxyTask, nodesTask, envTask, portsTask).ConfigureAwait(false);

            report.Items.AddRange(results);
            return report;
        }

        private static DiagnosticItem CheckProxyAndTun()
        {
            bool hasTun = FastP2pSupport.DetectProxyOrTunAdapters(out string tunNames);
            string sysProxy = DetectSystemHttpProxy();

            if (!hasTun && string.IsNullOrEmpty(sysProxy))
            {
                return new DiagnosticItem
                {
                    Title = "代理与虚拟网卡",
                    Level = DiagnosticLevel.Pass,
                    Summary = "未检测到代理 TUN 或加速器虚拟网卡干扰"
                };
            }

            var details = new List<string>();
            if (hasTun)
                details.Add("虚拟网卡：" + tunNames);
            if (!string.IsNullOrEmpty(sysProxy))
                details.Add("系统代理：" + sysProxy);

            return new DiagnosticItem
            {
                Title = "代理与虚拟网卡",
                Level = DiagnosticLevel.Warn,
                Summary = hasTun ? "检测到代理 / 加速器虚拟网卡" : "检测到系统 HTTP 代理",
                Detail = string.Join("；", details),
                Advice = "代理 TUN 模式或游戏加速器可能会劫持 UDP/TCP 打洞流量。如遇长期连接中，请尝试临时关闭代理/加速器，或将 OPL 与核心程序加入直连规则。"
            };
        }

        private static string DetectSystemHttpProxy()
        {
            try
            {
                IWebProxy proxy = WebRequest.GetSystemWebProxy();
                if (proxy == null)
                    return null;
                var testUri = new Uri("https://fastp2p.top/");
                if (proxy.IsBypassed(testUri))
                    return null;
                Uri proxyUri = proxy.GetProxy(testUri);
                if (proxyUri != null && !string.Equals(proxyUri.Host, testUri.Host, StringComparison.OrdinalIgnoreCase))
                    return proxyUri.Authority;
            }
            catch { }
            return null;
        }

        private static async Task<DiagnosticItem> ProbeIpv6Async(CancellationToken ct)
        {
            List<string> globalV6 = new List<string>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;

                    IPInterfaceProperties props;
                    try { props = nic.GetIPProperties(); }
                    catch { continue; }

                    foreach (UnicastIPAddressInformation uni in props.UnicastAddresses)
                    {
                        IPAddress addr = uni?.Address;
                        if (addr == null || addr.AddressFamily != AddressFamily.InterNetworkV6)
                            continue;
                        if (addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal || addr.IsIPv6Multicast ||
                            IPAddress.IsLoopback(addr))
                            continue;

                        byte[] bytes = addr.GetAddressBytes();
                        // 排除 ULA fc00::/7 和 Teredo 2001:0000::/32
                        if ((bytes[0] & 0xFE) == 0xFC)
                            continue;
                        if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
                            continue;

                        globalV6.Add(addr.ToString());
                    }
                }
            }
            catch { }

            if (globalV6.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "IPv6 连通性",
                    Level = DiagnosticLevel.Warn,
                    Summary = "仅 IPv4（未检测到公网 IPv6 地址）",
                    Advice = "纯 IPv4 遇到双侧对称型 NAT 时打洞耗时较长。若宽带支持，建议在路由器/光猫开启 IPv6，双端均有 IPv6 时通常可秒连。"
                };
            }

            // 快速实测公网 IPv6 出站连通性（AliDNS / DNSPod IPv6 53 端口 TCP）
            int? rtt = await TryTcpConnectAsync(IPAddress.Parse("2400:3200::1"), 53, 2500, ct).ConfigureAwait(false);
            if (!rtt.HasValue)
                rtt = await TryTcpConnectAsync(IPAddress.Parse("2402:4e00::"), 53, 2500, ct).ConfigureAwait(false);

            if (rtt.HasValue)
            {
                return new DiagnosticItem
                {
                    Title = "IPv6 连通性",
                    Level = DiagnosticLevel.Pass,
                    Summary = $"公网 IPv6 可用（延迟 {rtt.Value} ms）",
                    Detail = "本机地址：" + globalV6[0]
                };
            }

            return new DiagnosticItem
            {
                Title = "IPv6 连通性",
                Level = DiagnosticLevel.Warn,
                Summary = "本机有 IPv6 地址，但公网 IPv6 探测超时",
                Detail = "本机地址：" + globalV6[0],
                Advice = "请检查路由器 IPv6 防火墙或上游宽带是否放行 IPv6 出站，否则将自动回退至 IPv4。"
            };
        }

        private static async Task<DiagnosticItem> ProbeNatAsync(CancellationToken ct)
        {
            var mappings = new List<(string Server, IPEndPoint Mapped)>();
            try
            {
                // 并行解析所有 STUN 域名（最多等 1.5s）
                var dnsTasks = StunServers.Select(async s =>
                {
                    try
                    {
                        Task<IPAddress[]> resolveTask = Dns.GetHostAddressesAsync(s.Host);
                        Task completed = await Task.WhenAny(resolveTask, Task.Delay(1500, ct)).ConfigureAwait(false);
                        if (completed != resolveTask)
                            return (s.Host, s.Port, Ip: (IPAddress)null);
                        IPAddress ipv4 = resolveTask.Result.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                        return (s.Host, s.Port, Ip: ipv4);
                    }
                    catch
                    {
                        return (s.Host, s.Port, Ip: (IPAddress)null);
                    }
                }).ToArray();

                var resolved = (await Task.WhenAll(dnsTasks).ConfigureAwait(false))
                    .Where(r => r.Ip != null)
                    .ToList();

                if (resolved.Count > 0)
                {
                    using (var udp = new UdpClient(AddressFamily.InterNetwork))
                    using (var rng = RandomNumberGenerator.Create())
                    {
                        var pending = new Dictionary<string, (string Host, IPAddress ServerIp, byte[] TxId)>(StringComparer.Ordinal);
                        var respondedServerIps = new HashSet<string>(StringComparer.Ordinal);

                        // 同一本地 UDP 端口并发向所有 STUN 服务器发 Binding Request
                        foreach (var target in resolved)
                        {
                            byte[] txId = new byte[12];
                            rng.GetBytes(txId);
                            byte[] req = new byte[20];
                            req[0] = 0x00; req[1] = 0x01;
                            req[2] = 0x00; req[3] = 0x00;
                            req[4] = 0x21; req[5] = 0x12; req[6] = 0xA4; req[7] = 0x42;
                            Buffer.BlockCopy(txId, 0, req, 8, 12);

                            string key = Convert.ToBase64String(txId);
                            pending[key] = (target.Host, target.Ip, txId);
                            try
                            {
                                await udp.SendAsync(req, req.Length, new IPEndPoint(target.Ip, target.Port)).ConfigureAwait(false);
                            }
                            catch { }
                        }

                        DateTime deadline = DateTime.UtcNow.AddMilliseconds(2200);
                        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested && mappings.Count < 2)
                        {
                            int remaining = (int)Math.Max(50, (deadline - DateTime.UtcNow).TotalMilliseconds);
                            Task<UdpReceiveResult> recvTask = udp.ReceiveAsync();
                            Task delayTask = Task.Delay(remaining, ct);
                            Task completed = await Task.WhenAny(recvTask, delayTask).ConfigureAwait(false);
                            if (completed != recvTask)
                                break;

                            byte[] data = recvTask.Result.Buffer;
                            if (data == null || data.Length < 20 || data[0] != 0x01 || data[1] != 0x01)
                                continue;

                            byte[] respTxId = new byte[12];
                            Buffer.BlockCopy(data, 8, respTxId, 0, 12);
                            string key = Convert.ToBase64String(respTxId);
                            if (!pending.TryGetValue(key, out var entry))
                                continue;
                            pending.Remove(key);

                            IPEndPoint parsed = ParseStunBindingResponse(data, entry.TxId);
                            if (parsed != null && respondedServerIps.Add(entry.ServerIp.ToString()))
                                mappings.Add((entry.Host, parsed));
                        }
                    }
                }
            }
            catch { }

            if (mappings.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "UDP NAT 类型探测",
                    Level = DiagnosticLevel.Fail,
                    Summary = "STUN 探测全部超时（UDP 出站可能受限）",
                    Advice = "请检查路由器防火墙、校园网/企业网策略或安全软件是否拦截了 UDP 出站流量。"
                };
            }

            if (mappings.Count == 1)
            {
                return new DiagnosticItem
                {
                    Title = "UDP NAT 类型探测",
                    Level = DiagnosticLevel.Warn,
                    Summary = $"公网映射 {mappings[0].Mapped}（仅 1 个 STUN 响应，无法完整判定 NAT 类型）",
                    Detail = $"探测源：{mappings[0].Server}"
                };
            }

            IPEndPoint first = mappings[0].Mapped;
            IPEndPoint second = mappings[1].Mapped;
            bool sameIp = Equals(first.Address, second.Address);
            bool samePort = first.Port == second.Port;

            if (sameIp && samePort)
            {
                return new DiagnosticItem
                {
                    Title = "UDP NAT 类型探测",
                    Level = DiagnosticLevel.Pass,
                    Summary = $"圆锥型 NAT（易于 P2P 直连）",
                    Detail = $"公网映射：{first}（经 {mappings[0].Server} 与 {mappings[1].Server} 验证一致）"
                };
            }

            if (sameIp)
            {
                return new DiagnosticItem
                {
                    Title = "UDP NAT 类型探测",
                    Level = DiagnosticLevel.Warn,
                    Summary = "对称型 NAT（Symmetric NAT，打洞难度较高）",
                    Detail = $"{mappings[0].Server} → {first}；{mappings[1].Server} → {second}",
                    Advice = "对称型 NAT 下常规 OpenP2P 直连较慢，建议优先使用「FastP2P 实验节点」或开启 IPv6；若双方均为对称型 NAT，穿透通常需要 15–30 秒，请耐心等待。"
                };
            }

            return new DiagnosticItem
            {
                Title = "UDP NAT 类型探测",
                Level = DiagnosticLevel.Warn,
                Summary = "多出口公网 IP / 复杂 CGNAT 环境",
                Detail = $"{mappings[0].Server} → {first}；{mappings[1].Server} → {second}",
                Advice = "多公网出口环境打洞较困难，建议优先尝试「FastP2P 实验节点」或使用「EasyTier」组网模式。"
            };
        }

        private static IPEndPoint ParseStunBindingResponse(byte[] data, byte[] expectedTxId)
        {
            if (data == null || data.Length < 20)
                return null;
            // Binding Success Response: 0x0101
            if (data[0] != 0x01 || data[1] != 0x01)
                return null;
            for (int i = 0; i < 12; i++)
            {
                if (data[8 + i] != expectedTxId[i])
                    return null;
            }

            int msgLen = (data[2] << 8) | data[3];
            int limit = Math.Min(data.Length, 20 + msgLen);
            int offset = 20;
            IPEndPoint mappedFallback = null;

            while (offset + 4 <= limit)
            {
                int attrType = (data[offset] << 8) | data[offset + 1];
                int attrLen = (data[offset + 2] << 8) | data[offset + 3];
                offset += 4;
                if (offset + attrLen > limit)
                    break;

                if (attrType == 0x0020 && attrLen >= 8 && data[offset + 1] == 0x01) // XOR-MAPPED-ADDRESS IPv4
                {
                    int xPort = ((data[offset + 2] << 8) | data[offset + 3]) ^ 0x2112;
                    byte[] ipBytes =
                    {
                        (byte)(data[offset + 4] ^ 0x21),
                        (byte)(data[offset + 5] ^ 0x12),
                        (byte)(data[offset + 6] ^ 0xA4),
                        (byte)(data[offset + 7] ^ 0x42)
                    };
                    return new IPEndPoint(new IPAddress(ipBytes), xPort);
                }

                if (attrType == 0x0001 && attrLen >= 8 && data[offset + 1] == 0x01) // MAPPED-ADDRESS IPv4
                {
                    int port = (data[offset + 2] << 8) | data[offset + 3];
                    byte[] ipBytes = { data[offset + 4], data[offset + 5], data[offset + 6], data[offset + 7] };
                    mappedFallback = new IPEndPoint(new IPAddress(ipBytes), port);
                }

                int padded = (attrLen + 3) & ~3;
                offset += padded;
            }

            return mappedFallback;
        }

        private static async Task<DiagnosticItem> ProbeNodesAsync(DiagnosticContext ctx, CancellationToken ct)
        {
            var nodes = new List<OpenP2pNode>();
            if (ctx?.AvailableNodes != null)
                nodes.AddRange(ctx.AvailableNodes.Where(n => n != null && !string.IsNullOrWhiteSpace(n.Host)));

            if (nodes.Count == 0 && !string.IsNullOrWhiteSpace(ctx?.CurrentConfig?.Network?.ServerHost))
            {
                nodes.Add(new OpenP2pNode
                {
                    Id = ctx.CurrentConfig.Network.ServerHost,
                    Name = "当前配置节点",
                    Host = ctx.CurrentConfig.Network.ServerHost
                });
            }

            if (nodes.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "节点连通性与延迟",
                    Level = DiagnosticLevel.Warn,
                    Summary = "暂无可测速的节点列表",
                    Advice = "请前往「设置 -> 连接节点」点击刷新节点。"
                };
            }

            var probeTasks = nodes.Select(async node =>
            {
                int port = node.UsesFastP2pCore ? FastP2pSupport.ServerPort : 27183;
                int? rtt = await TryTcpHostConnectAsync(node.Host, port, 3000, ct).ConfigureAwait(false);
                return (Node: node, Rtt: rtt);
            }).ToArray();

            var results = await Task.WhenAll(probeTasks).ConfigureAwait(false);
            string selectedId = ctx?.SelectedNode?.Id;
            var detailParts = results.Select(r =>
            {
                bool isCurrent = !string.IsNullOrEmpty(selectedId) &&
                                 string.Equals(r.Node.Id, selectedId, StringComparison.OrdinalIgnoreCase);
                string prefix = isCurrent ? "★" : "";
                string rttText = r.Rtt.HasValue ? $"{r.Rtt.Value} ms" : "超时/不可达";
                return $"{prefix}{r.Node.Name}({rttText})";
            }).ToList();

            var currentResult = results.FirstOrDefault(r =>
                !string.IsNullOrEmpty(selectedId) &&
                string.Equals(r.Node.Id, selectedId, StringComparison.OrdinalIgnoreCase));
            if (currentResult.Node == null)
                currentResult = results[0];

            if (!currentResult.Rtt.HasValue)
            {
                var reachable = results.Where(r => r.Rtt.HasValue).OrderBy(r => r.Rtt.Value).ToList();
                var preferred = reachable.FirstOrDefault(r => r.Node.UsesFastP2pCore);
                var best = preferred.Node != null ? preferred : reachable.FirstOrDefault();
                string advice = best.Node != null
                    ? $"当前节点无法连通，建议前往「设置 -> 连接节点」切换至「{best.Node.Name}」（延迟 {best.Rtt.Value} ms）。"
                    : "所有节点均无法连通，请检查本机网络连接、DNS 或防火墙是否拦截了 OPL。";

                return new DiagnosticItem
                {
                    Title = "节点连通性与延迟",
                    Level = DiagnosticLevel.Fail,
                    Summary = $"当前节点「{currentResult.Node.Name}」不可达",
                    Detail = string.Join(" | ", detailParts),
                    Advice = advice
                };
            }

            if (currentResult.Rtt.Value > 200)
            {
                return new DiagnosticItem
                {
                    Title = "节点连通性与延迟",
                    Level = DiagnosticLevel.Warn,
                    Summary = $"当前节点「{currentResult.Node.Name}」延迟较高（{currentResult.Rtt.Value} ms）",
                    Detail = string.Join(" | ", detailParts),
                    Advice = "节点延迟较高可能导致握手缓慢，如有更低延迟节点可按需切换。"
                };
            }

            return new DiagnosticItem
            {
                Title = "节点连通性与延迟",
                Level = DiagnosticLevel.Pass,
                Summary = $"当前节点「{currentResult.Node.Name}」连接正常（{currentResult.Rtt.Value} ms）",
                Detail = string.Join(" | ", detailParts)
            };
        }

        private static DiagnosticItem CheckEnvironmentAndCores(DiagnosticContext ctx)
        {
            bool isAdmin = false;
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    isAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { }

            string binDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
            bool hasOpenP2p = File.Exists(Path.Combine(binDir, OpenP2pNode.CurrentExecutable));
            bool hasFastP2p = File.Exists(FastP2pSupport.ExecutablePath);
            bool needFastP2p = ctx?.SelectedNode?.UsesFastP2pCore == true;

            var issues = new List<string>();
            var advices = new List<string>();
            DiagnosticLevel level = DiagnosticLevel.Pass;

            if (TempRunGuard.IsRunningFromTempDirectory())
            {
                level = DiagnosticLevel.Fail;
                issues.Add("程序运行在系统临时目录（疑似未解压）");
                advices.Add("请将压缩包完整解压到 D:\\OPL 等常规目录后再运行");
            }

            if (needFastP2p && !hasFastP2p)
            {
                level = DiagnosticLevel.Fail;
                issues.Add("缺少 fastp2p.exe 核心");
                advices.Add("请等待后台自动下载完成，或前往「设置」添加安全中心排除项后重试");
            }
            else if (!needFastP2p && !hasOpenP2p)
            {
                level = DiagnosticLevel.Fail;
                issues.Add("缺少 openp2p.exe 核心");
                advices.Add("核心可能被安全软件拦截，请在「设置」点击「添加排除项」并重启软件");
            }

            if (!isAdmin)
            {
                if (level == DiagnosticLevel.Pass)
                    level = DiagnosticLevel.Warn;
                issues.Add("当前为普通权限运行（未提权）");
                advices.Add("以管理员身份运行可自动配置防火墙规则并支持 EasyTier / 虚拟组网");
            }

            string coreDetail = $"权限：{(isAdmin ? "管理员" : "普通用户")} | OpenP2P：{(hasOpenP2p ? "就绪" : "缺失")} | FastP2P：{(hasFastP2p ? "就绪" : "未下载")}";

            if (issues.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "运行环境与核心文件",
                    Level = DiagnosticLevel.Pass,
                    Summary = "管理员权限与核心文件均正常",
                    Detail = coreDetail
                };
            }

            return new DiagnosticItem
            {
                Title = "运行环境与核心文件",
                Level = level,
                Summary = string.Join("；", issues),
                Detail = coreDetail,
                Advice = string.Join("；", advices)
            };
        }

        private static DiagnosticItem CheckLocalPorts(DiagnosticContext ctx)
        {
            var apps = ctx?.CurrentConfig?.Apps;
            var enabledApps = apps == null
                ? new List<App>()
                : apps.Where(a => a != null && a.Enabled != 0).ToList();

            if (enabledApps.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "隧道配置与本地端口",
                    Level = DiagnosticLevel.Pass,
                    Summary = "当前为纯房主模式（0 条启用隧道），无需本地端口转发"
                };
            }

            if (ctx.IsServiceRunning)
            {
                return new DiagnosticItem
                {
                    Title = "隧道配置与本地端口",
                    Level = DiagnosticLevel.Pass,
                    Summary = $"服务运行中：已启用 {enabledApps.Count} 条隧道，已连接 {ctx.ConnectedTunnelCount} 条"
                };
            }

            var problems = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string localUid = (ctx.LocalUid ?? string.Empty).Trim();

            foreach (App app in enabledApps)
            {
                string proto = string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp";
                string key = $"{proto}:{app.SrcPort}";
                if (!string.IsNullOrEmpty(localUid) &&
                    string.Equals((app.PeerNode ?? string.Empty).Trim(), localUid, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{app.AppName ?? key} 目标 UID 为本机（自连无效）");
                    continue;
                }

                if (app.SrcPort < 1 || app.SrcPort > 65535)
                {
                    problems.Add($"{app.AppName ?? key} 本地端口无效");
                    continue;
                }

                if (!seen.Add(key))
                {
                    problems.Add($"本地端口 {key} 在多条已启用隧道中重复");
                    continue;
                }

                if (!CanBindLocalPort(proto, app.SrcPort))
                    problems.Add($"本地端口 {key} 已被其他程序占用");
            }

            if (problems.Count == 0)
            {
                return new DiagnosticItem
                {
                    Title = "隧道配置与本地端口",
                    Level = DiagnosticLevel.Pass,
                    Summary = $"已检查 {enabledApps.Count} 条启用隧道，本地端口均可用"
                };
            }

            return new DiagnosticItem
            {
                Title = "隧道配置与本地端口",
                Level = DiagnosticLevel.Fail,
                Summary = $"发现 {problems.Count} 处端口或配置冲突",
                Detail = string.Join("；", problems),
                Advice = "点击「启动」时 OPL 会自动建议更换可用本地端口，或可手动编辑对应隧道的本地端口。"
            };
        }

        private static bool CanBindLocalPort(string protocol, int port)
        {
            try
            {
                if (protocol == "udp")
                {
                    using (var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)))
                        return true;
                }
                else
                {
                    var listener = new TcpListener(IPAddress.Loopback, port);
                    try
                    {
                        listener.Start();
                        return true;
                    }
                    finally
                    {
                        try { listener.Stop(); } catch { }
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        private static async Task<int?> TryTcpHostConnectAsync(string host, int port, int timeoutMs, CancellationToken ct)
        {
            try
            {
                IPAddress[] addrs = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                IPAddress target = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? addrs.FirstOrDefault();
                if (target == null)
                    return null;
                return await TryTcpConnectAsync(target, port, timeoutMs, ct).ConfigureAwait(false);
            }
            catch
            {
                return null;
            }
        }

        private static async Task<int?> TryTcpConnectAsync(IPAddress address, int port, int timeoutMs, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var client = new TcpClient(address.AddressFamily))
                {
                    Task connectTask = client.ConnectAsync(address, port);
                    Task delayTask = Task.Delay(timeoutMs, ct);
                    Task completed = await Task.WhenAny(connectTask, delayTask).ConfigureAwait(false);
                    if (completed != connectTask)
                        return null;
                    await connectTask.ConfigureAwait(false);
                    sw.Stop();
                    return (int)Math.Max(1, sw.ElapsedMilliseconds);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
