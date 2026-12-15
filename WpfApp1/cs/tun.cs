using System.Text;
using System.Threading.Tasks;
using System.IO;
using Path = System.IO.Path;
using Tunnel;
using userdata;
using System;
using System.Runtime.Remoting.Messaging;
using OPL_WpfApp.Utils;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Shapes;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
public class tunnel
{
    private static readonly string userDirectory = Path.Combine(Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), "bin");
    private Thread transferUpdateThread;
    private readonly string configFile = Path.Combine(userDirectory, "opltun.conf");
    private Tunnel.Ringlogger log;
    private readonly string logFile = Path.Combine(userDirectory, "log.bin");

    private volatile bool threadsRunning;
    private volatile bool isRunning = false;
    private Label tunspeed;
    private readonly tunconfig tunconfig = new tunconfig();
    public void csh(Label tunspeed)
    {
        this.tunspeed = tunspeed;
        Directory.CreateDirectory(userDirectory);
        log = new Tunnel.Ringlogger(logFile, "GUI");
        
        new Updata(Net.Getmirror("https://file.gldhn.top/file/json/wireguard_keys.json"), "wgkey.json");
        new Updata(Net.Getmirror("https://file.gldhn.top/file/dll/tunnel.dll"), "tunnel.dll", AppDomain.CurrentDomain.BaseDirectory);
        new Updata(Net.Getmirror("https://file.gldhn.top/file/dll/wireguard.dll"), "wireguard.dll", AppDomain.CurrentDomain.BaseDirectory);
    }
    public string BuildConfig(int id, int port) => tunconfig.buildconfig(id == 1, port, id);

    public bool OpenTunnel(string config)
    {
        try
        {
            File.WriteAllText(configFile, config);
            Service.Add(configFile, true);
            isRunning = true;
            threadsRunning = true;
            transferUpdateThread = new Thread(tailTransfer);
            transferUpdateThread.Start();
            return true;
        }
        catch (Exception ex)
        {
            CloseTunnel();
            Logger.Log(ex.Message);
            MessageBox.Show("无法启动组网服务：" + ex.Message, "组网失败");
            return false;
        }
    }

    public void CloseTunnel()
    {
        threadsRunning = false;
        try
        {
            if (transferUpdateThread?.IsAlive == true)
            {
                transferUpdateThread.Interrupt();
                transferUpdateThread.Join();
            }
            if (isRunning) Service.Remove(configFile, true);
        }
        catch (Exception ex) { Logger.Log(ex.Message); }
        isRunning = false;
        try { File.Delete(configFile); }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Logger.Log(ex.Message); }
    }

    public bool getruning() => isRunning;

    private void tailTransfer()
    {
        Tunnel.Driver.Adapter adapter = null;
        while (threadsRunning)
        {
            if (adapter == null)
            {
                while (threadsRunning)
                {
                    try
                    {
                        adapter = Tunnel.Service.GetAdapter(configFile);
                        break;
                    }
                    catch
                    {
                        try
                        {
                            Thread.Sleep(1000);
                        }
                        catch { }
                    }
                }
            }
            if (adapter == null)
                continue;
            try
            {
                ulong rx = 0, tx = 0;
                var config = adapter.GetConfiguration();
                foreach (var peer in config.Peers)
                {
                    rx += peer.RxBytes;
                    tx += peer.TxBytes;
                }
                tunspeed.Dispatcher.InvokeAsync(() =>
                {
                    tunspeed.Content = String.Format("{0} RX, {1} TX", rx, tx);
                });
                Thread.Sleep(1000);
            }
            catch { adapter = null; }
        }
    }
}
