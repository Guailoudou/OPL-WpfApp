using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json;
using OPL_WpfApp.Utils;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
namespace userdata
{
    internal class json
    {

        internal const string DefaultServerHost = "api.openp2p.cn";
        int Ologv = 1; //openp2p日志等级
        public Config config;
        public json()
        {
            string absolutePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "config.json");
            if (!File.Exists(absolutePath))
                newjson();
            else
                getjson();
        }

        private static string GenerateUid() => Guid.NewGuid().ToString("N").Substring(0, 16);

        public void newjson() //创建无app配置
        {
            string uid = GenerateUid();
            Logger.Log("[执行]创建新的配置-UID:" + uid);
            config = new Config
            {
                Network = new Network
                {
                    Token = 11602319472897248650UL,
                    Node = uid,
                    User = "gldoffice",
                    ShareBandwidth = 10,
                    ServerHost = DefaultServerHost,
                    ServerPort = 27183,
                    PublicIPPort = 0
                },
                Apps = new List<App> { },

                LogLevel = Ologv

            };
            Save();
            
        }
        internal void SetServer(OpenP2pNode node)
        {
            config.Network.ServerHost = node.Host;
            config.Network.Token = node.Token;
            config.Network.User = "gldoffice";
            config.LogLevel = node.UsesLegacyCore ? 2 : 1;
            Logger.Log("[执行]设置服务器-" + node.Host);
            Save();
        }
        public void Alloff()
        {
            if(config.Apps!=null && config.Apps.Count > 0)
            {
                foreach (App app in config.Apps)
                {
                    app.Enabled = 0;
                }
                Save();
            }
                
        }
        // 先在内存中准备规则，启动前的确认弹窗通过后再保存。
        public void PrepareConnections(List<ConnectionInfo> connections)
        {
            foreach (var conn in connections)
            {
                if (string.IsNullOrWhiteSpace(conn.UID) || string.Equals(conn.UID.Trim(), config.Network.Node, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("请输入其他设备的 UID，不能连接本机。");
                if (conn.CPort < 0 || conn.CPort > 65535)
                    throw new ArgumentException("本地端口应在 1 到 65535 之间。");
            }

            foreach (var app in config.Apps)
                if (app != null) app.Enabled = 0;
            foreach (var conn in connections)
            {
                string protocol = conn.Protocol == "2" ? "udp" : "tcp";
                var app = config.Apps.Find(a => a != null && a.Enabled == 0 && a.PeerNode == conn.UID && a.Protocol == protocol);
                if (app == null)
                {
                    app = CreateApp(conn.UID, conn.Port, protocol, conn.CPort, "自定义");
                    config.Apps.Add(app);
                }
                app.DstPort = conn.Port;
                if (conn.CPort != 0) app.SrcPort = conn.CPort;
                app.Enabled = 1;
            }
        }
        public void Setshare(int n)
        {
            config.Network.ShareBandwidth = n;
            Save();
        }
        public bool newapp(string sUID,int sport, string type,int cport=0,string appname="自定义")
        {
            if (string.Equals(sUID?.Trim(), config.Network.Node, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Log("[错误]自己连自己？");
                MessageBox.Show("不能自己连自己啊！！这无异于试图左脚踩右脚升天！！如果是别人连配置文件一起发你导致的，请在关于页面右上角点击重置按钮，以重新获取新的UID", "错误");
                //抛出异常
                //throw new ArgumentException("自己连自己？", "错误");
                return false;
            }
            if (cport == 0) cport = sport;
            Logger.Log("[执行]创建新的隧道"+sUID+":"+sport+"--"+type+">>"+cport);

            if (config.Apps != null)
                foreach (App apps in config.Apps)
                {
                    if (apps.Enabled == 1 && cport == apps.SrcPort && type == apps.Protocol)
                    {
                        apps.Enabled = 0;
                    }
                }

            config.Apps.Add(CreateApp(sUID, sport, type, cport, appname));
            Save();
            return true;
        }

        private static App CreateApp(string sUID, int sport, string type, int cport, string appname)
        {
            return new App
            {
                AppName = appname,
                PeerNode = sUID,
                Whitelist = "",
                Protocol = type,
                SrcPort = cport == 0 ? sport : cport,
                DstPort = sport,
                DstHost = "localhost",
                Enabled = 1,
                PeerUser = "",
                RelayNode = ""

            };
        }
        //public void ReSetToken()
        //{
        //    getjson();
        //    config.Network.Token = 11602319472897248650UL;
        //    config.LogLevel = Ologv;
        //    config.Network.User = "gldoffice";
        //    Save();
        //}
        public void Save() //写入josn
        {
            string absolutePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "config.json");
            string ujson =  JsonConvert.SerializeObject(config, Formatting.Indented);
            // 创建 bin 文件夹（如果不存在）
            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath));
            using (FileStream stream = new FileStream(absolutePath, FileMode.Create, FileAccess.Write))
            using (StreamWriter writer = new StreamWriter(stream))
            {
                writer.Write(ujson);
            }
        }
        public void del(int index)
        {
            getjson();
            Logger.Log($"[执行]删除隧道 序号:{index} - {config.Apps[index].ToString()}");
            config.Apps.RemoveAt(index);
            Save();
        }
        public void moveUp(int index)
        {
            if (index <= 0 || config.Apps == null || index >= config.Apps.Count) return;
            getjson();
            var temp = config.Apps[index];
            config.Apps[index] = config.Apps[index - 1];
            config.Apps[index - 1] = temp;
            Logger.Log($"[执行]上移隧道 序号:{index} -> {index - 1}");
            Save();
        }
        public void moveDown(int index)
        {
            if (config.Apps == null || index < 0 || index >= config.Apps.Count - 1) return;
            getjson();
            var temp = config.Apps[index];
            config.Apps[index] = config.Apps[index + 1];
            config.Apps[index + 1] = temp;
            Logger.Log($"[执行]下移隧道 序号:{index} -> {index + 1}");
            Save();
        }
        public void onapp(int index) //开启app
        {
            getjson();
            
            foreach (App app in config.Apps)
            {
                if (app.Enabled == 1 && config.Apps[index].SrcPort==app.SrcPort && config.Apps[index].Protocol == app.Protocol)
                {
                    Logger.Log("[错误]无法同时开启2个本地端口相同的隧道");
                    MessageBox.Show("无法同时开启2个本地端口相同的隧道", "警告");
                    return;
                }
            }
            config.Apps[index].Enabled = 1;
            Save();
        }
        public void offapp(int index) //关闭app
        {
            getjson();
            config.Apps[index].Enabled = 0;
            Save();
        }
        public bool getjson() //读取配置
        {
            string absolutePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "config.json");
            try
            {
                string jsonCont = File.ReadAllText(absolutePath);
                Config loadedConfig = JsonConvert.DeserializeObject<Config>(jsonCont);
                if (loadedConfig == null)
                {
                    Logger.Log("[错误]配置文件内容为空，保留当前配置", "错误");
                    return false;
                }

                if (loadedConfig.Network == null)
                {
                    Logger.Log("[错误]配置文件缺少网络配置，保留当前配置", "错误");
                    return false;
                }

                if (loadedConfig.Apps == null)
                    loadedConfig.Apps = new List<App>();

                config = loadedConfig;

                string uid = config.Network.Node?.Trim();
                if (string.IsNullOrEmpty(uid) || string.Equals(uid, "auto", StringComparison.OrdinalIgnoreCase))
                    uid = GenerateUid();
                if (config.Network.Node != uid)
                {
                    config.Network.Node = uid;
                    Save();
                }
                return true;
            }
            catch (JsonException je)
            {
                // 保留上一次有效配置，避免调用方收到空配置。
                Logger.Log($"[错误]读取配置文件失败，保留当前配置：{je.Message}", "错误");
            }
            catch (IOException ioe)
            {
                Logger.Log($"[错误]读取配置文件失败，保留当前配置：{ioe.Message}", "错误");
            }
            catch (UnauthorizedAccessException ex)
            {
                Logger.Log($"[错误]配置文件访问失败：{ex.Message}", "错误");
            }
            return false;
        }
       
    }

    public static class ConnectionParser
    {
        public static List<ConnectionInfo> ParseConnections(string input)
        {
            return ParseConnections(input, out _);
        }

        public static List<ConnectionInfo> ParseConnections(string input, out string nodeId)
        {
            nodeId = null;
            var connections = new List<ConnectionInfo>();
            if (string.IsNullOrEmpty(input)) return connections;

            string body = input.Trim();
            int atIndex = body.LastIndexOf('@');
            if (atIndex > 0)
            {
                string candidateNode = body.Substring(atIndex + 1).Trim();
                if (string.IsNullOrEmpty(candidateNode) ||
                    candidateNode.Length > 253 ||
                    !IsValidNodeTag(candidateNode))
                {
                    throw new ArgumentException("节点标识格式无效", nameof(input));
                }
                nodeId = candidateNode.ToLowerInvariant();
                body = body.Substring(0, atIndex).Trim();
                if (string.IsNullOrEmpty(body))
                    throw new ArgumentException("连接格式无效", nameof(input));
            }

            // 分割字符串中的多个连接信息
            var parts = body.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new ArgumentException("连接格式无效", nameof(input));

            foreach (var part in parts)
            {
                var components = part.Split(':');
                if (components.Length != 2 && components.Length != 3 && components.Length != 4)
                {
                    throw new ArgumentException("连接格式无效", nameof(input));
                }
                if (components.Length == 2)
                {
                    if (!int.TryParse(components[1], out int tmport))
                    {
                        throw new ArgumentException("端口不是有效整数", nameof(input));
                    }
                    if (tmport <= 0 || tmport > 65535)
                    {
                        throw new ArgumentException("端口不在正确范围(0~65535)", nameof(input));
                    }
                    connections.Add(new ConnectionInfo
                    {
                        Protocol = "1",
                        UID = components[0],
                        Port = tmport,
                        CPort = 0
                    });
                    break;
                }
                if (components[0] != "1" && components[0] != "2")
                {
                    throw new ArgumentException("协议无效", nameof(input));
                }
                if (!int.TryParse(components[2], out int port))
                {
                    throw new ArgumentException("端口不是有效整数", nameof(input));
                }
                int cport = 0;
                if (components.Length == 4)
                {
                    if (!int.TryParse(components[3], out int tport))
                    {
                        throw new ArgumentException("端口不是有效整数", nameof(input));
                    }
                    cport = tport;
                }
                if (port <= 0 || port > 65535)
                {
                    throw new ArgumentException("端口不在正确范围(0~65535)", nameof(input));
                }
                var connection = new ConnectionInfo
                {
                    Protocol = components[0],
                    UID = components[1],
                    Port = port,
                    CPort = cport
                };

                connections.Add(connection);
            }

            return connections;
        }

        private static bool IsValidNodeTag(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;
            char first = value[0];
            if (!((first >= 'a' && first <= 'z') || (first >= 'A' && first <= 'Z') || (first >= '0' && first <= '9')))
                return false;

            for (int i = 1; i < value.Length; i++)
            {
                char ch = value[i];
                bool ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') ||
                          (ch >= '0' && ch <= '9') || ch == '_' || ch == '.' || ch == '-';
                if (!ok)
                    return false;
            }
            return true;
        }
    }
    public class App
    {
        public string AppName { get; set; } //隧道名
        public string Protocol { get; set; } //隧道类型
        public string UnderlayProtocol { get; set; }
        public int PunchPriority { get; set; } = 0;
        public string Whitelist { get; set; }
        public int SrcPort { get; set; } //本地端口
        public string PeerNode { get; set; } //被连UID
        public int DstPort { get; set; } //远程端口
        public string DstHost { get; set; } //远程ip
        public string PeerUser { get; set; }
        public string RelayNode { get; set; }
        public int ForceRelay { get; set; } = 0;
        public int Enabled { get; set; } //开启？
        public override string ToString() 
        {
            return AppName+"-"+Protocol+"-"+ PeerNode + "-"+ DstPort + "->"+ SrcPort;
        }
    }

    public class Network
    {
        public ulong Token { get; set; }
        public string Node { get; set; }
        public string User { get; set; }
        public int ShareBandwidth { get; set; }
        public string ServerHost { get; set; }
        public int ServerPort { get; set; }
        public int PublicIPPort { get; set; } = 0;
    }

    public class Config
    {
        public Network Network { get; set; }
        public List<App> Apps { get; set; }
        public int LogLevel { get; set; }
    }

    public class ConnectionInfo
    {
        public string Protocol { get; set; }
        public string UID { get; set; }
        public int Port { get; set; }
        public int CPort { get; set; }
        public override string ToString()
        {
            return $"{Protocol}:{UID}:{Port}";
        }
    }
}
