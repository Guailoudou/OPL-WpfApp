using iNKORE.UI.WPF.Modern;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Policy;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
using OPL_WpfApp.Utils;
using System.Runtime.InteropServices;
using System.Text;


namespace OPL_WpfApp
{
    /// <summary>
    /// App.xaml 的交互逻辑
    /// </summary>
    public partial class App : Application
    {
        
        private static Mutex mutex = new Mutex(true, "{OPL_Guailoudou}");
        internal static bool HadExistingSettingsOnStartup { get; private set; }
        protected override void OnStartup(StartupEventArgs e)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string[] args = e.Args;
            if (args.Length == 3 && args[0] == "/service")
            {
                var t = new Thread(() =>
                {
                    try
                    {
                        var currentProcess = Process.GetCurrentProcess();
                        if (int.TryParse(args[2], out int processId))
                        {
                            try
                            {
                                var uiProcess = Process.GetProcessById(processId);
                                // 继续处理
                                if (uiProcess.MainModule == null || currentProcess.MainModule == null)
                                {
                                    // 如果无法获取模块信息，为安全起见，直接返回
                                    return;
                                }
                                if (uiProcess.MainModule.FileName != currentProcess.MainModule.FileName)
                                    return;
                                uiProcess.WaitForExit();
                                Tunnel.Service.Remove(args[1], false);
                            }
                            catch (ArgumentException)
                            {
                                // 进程不存在，直接返回
                                return;
                            }
                        }
                        //var uiProcess = Process.GetProcessById(int.Parse(args[2]));
                        //if (uiProcess.MainModule.FileName != currentProcess.MainModule.FileName)
                        //    return;
                        //uiProcess.WaitForExit();
                        //Tunnel.Service.Remove(args[1], false);
                    }
                    catch { }
                });
                t.Start();
                Tunnel.Service.Run(args[1]);
                t.Interrupt();
                Environment.Exit(0);
                return;
            }
            // 未解压运行检查（issue #16）：必须在单实例检查和提权之前，
            // 否则用户会先点 UAC 才看到提示，未解压实例还会占单实例锁。
            // --allow-temp 作为开发/测试的逃生口。
            if (!args.Contains("--allow-temp") && TempRunGuard.IsRunningFromTempDirectory())
            {
                MessageBox.Show(
                    "检测到程序正在临时目录中运行，可能是未解压就直接打开了压缩包。\n" +
                    "请先将压缩包完整解压到任意文件夹，再运行其中的 OPL_WpfApp.exe，" +
                    "否则配置、日志和更新都无法正常保存。",
                    "请先解压");
                Environment.Exit(0);
                return;
            }
            bool isFirstInstance = true;
            // 检查互斥量是否已被其他实例占用
            try
            {
                isFirstInstance = mutex.WaitOne(0, false);
            }catch (AbandonedMutexException)
            {
                mutex.ReleaseMutex();
            }
            
            if (!isFirstInstance)
            {

                ActivateExistingInstance();
                //mutex.ReleaseMutex();
                //Current.Shutdown();
                Environment.Exit(0); 
                return;
            }
            else
            {
                // 继续
                base.OnStartup(e);
                mutex.ReleaseMutex();
            }
            string OPPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin","openp2p.exe");
            Exception elevationError = null;
            if (!IsProcessElevated())
            {
                // 重启进程并请求管理员权限
                elevationError = RestartAsAdmin();
            }
            AppDomain.CurrentDomain.AssemblyResolve += OnResolveAssembly;
            
            string settingsFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "set.json");
            HadExistingSettingsOnStartup = File.Exists(settingsFilePath);

            set set = new set();
            if (set.settings?.Color != null && set.settings?.Color != "")
            {
                // 检查 ThemeManager.Current 是否为 null
                if (ThemeManager.Current != null)
                {
                    ThemeManager.Current.AccentColor = set.ParseColor(set.settings.Color);
                    var color = ThemeManager.Current.AccentColor ?? Colors.Black;
                    args = args.Concat(new[] { $"-bg={color}" }).ToArray();
                }
            }

            // Clear an abandoned update before the main window starts a new check.
            string savePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "nvb.zip");
            try { File.Delete(savePath); }
            catch (DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.Log("[警告] 无法清理上次下载的更新包：" + ex.Message);
            }

            var mainWindow = new MainWindow_opl(args);
            mainWindow.Show();
            if (elevationError != null)
                ShowElevationFailure(mainWindow, elevationError);
            
        }

        protected override void OnExit(ExitEventArgs e)
        {
            
            // 应用程序退出时的清理操作
            base.OnExit(e);
            if (mutex != null)
            {
                mutex.ReleaseMutex();
                mutex.Close();
            }
            string savePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "nvb.zip");
            string saveOPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "openp2p.zip");
            if (File.Exists(saveOPath))
            {
                var update = UpdateService.Default.ReadCached();
                if (new set().settings.Auto_upop && UpdateInfo.IsMd5(update?.OpHash))
                {
                    string binPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
                    ExtractZipAndOverwrite(saveOPath, binPath, Path.Combine(binPath, OpenP2pNode.CurrentExecutable), update.OpHash);
                }
            }
            if (File.Exists(savePath))
            {
                if (!new set().settings.Auto_up)
                    return;
                var update = UpdateService.Default.ReadCached();
                if (update == null || !update.IsNewerThanCurrent() || !UpdateInfo.IsMd5(update.UpHash))
                    return;
                string pathToExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updata.exe");
                ProcessStartInfo startInfo = new ProcessStartInfo();
                startInfo.FileName = pathToExe;
                startInfo.Arguments = $"{update.UpHash.ToLowerInvariant()} \"{Process.GetCurrentProcess().MainModule.FileName}\"";
                startInfo.UseShellExecute = true;
                startInfo.WorkingDirectory = Path.GetDirectoryName(pathToExe);
                startInfo.CreateNoWindow = true; // 不显示新的命令行窗口
                try
                {
                    Process.Start(startInfo);
                    Console.WriteLine("更新程序已启动。");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"启动程序时发生错误: {ex.Message}");
                }
            }
        }
        public static bool ExtractZipAndOverwrite(string zipPath, string extractPath, string verifyPath = null, string expectedHash = null)
        {
            if (File.Exists(zipPath) && Directory.Exists(extractPath))
            {
                try
                {
                    // 使用ZipFile.OpenRead打开zip文件，这样不会锁定文件
                    using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                    {
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            // 构建解压后文件的完整路径
                            string fullFilePath = Path.Combine(extractPath, entry.FullName);

                            // 确保目录存在
                            if (entry.FullName.EndsWith("/"))
                            {
                                Directory.CreateDirectory(fullFilePath);
                            }
                            else
                            {
                                // 如果文件已存在，则删除旧文件以准备覆盖
                                if (File.Exists(fullFilePath))
                                {
                                    File.Delete(fullFilePath);
                                }

                                // 解压文件到指定路径
                                using (Stream inputStream = entry.Open())
                                using (FileStream outputStream = new FileStream(fullFilePath, FileMode.CreateNew))
                                {
                                    inputStream.CopyTo(outputStream);
                                }
                            }
                        }
                    }

                    if (expectedHash != null && !string.Equals(Net.CalculateMD5Hash(verifyPath), expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("解压后的文件 MD5 校验失败。");
                        if (File.Exists(verifyPath)) File.Delete(verifyPath);
                        File.Delete(zipPath);
                        return false;
                    }

                    Console.WriteLine("解压完成，更新完毕。");
                    File.Delete(zipPath);
                    return true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"解压过程中发生错误: {ex.Message}");
                    try { File.Delete(zipPath); } catch { }
                    return false;
                }
            }
            else
            {
                Console.WriteLine("ZIP文件或目标文件夹不存在。");
                return false;
            }
        }
        private static Assembly OnResolveAssembly(object sender, ResolveEventArgs args)
        {
            Assembly executingAssembly = Assembly.GetExecutingAssembly();
            var executingAssemblyName = executingAssembly.GetName();
            var resName = executingAssemblyName.Name + ".resources";

            AssemblyName assemblyName = new AssemblyName(args.Name); string path = "";
            if (resName == assemblyName.Name)
            {
                path = executingAssemblyName.Name + ".g.resources"; ;
            }
            else
            {
                path = assemblyName.Name + ".dll";
                if (assemblyName.CultureInfo != null && assemblyName.CultureInfo.Equals(CultureInfo.InvariantCulture) == false)
                {
                    path = String.Format(@"{0}\{1}", assemblyName.CultureInfo, path);
                }
            }

            using (Stream stream = executingAssembly.GetManifestResourceStream(path))
            {
                if (stream == null)
                    return null;

                byte[] assemblyRawBytes = new byte[stream.Length];
                stream.Read(assemblyRawBytes, 0, assemblyRawBytes.Length);
                return Assembly.Load(assemblyRawBytes);
            }
        }
        private static bool IsProcessElevated()
        {
            WindowsIdentity identity = WindowsIdentity.GetCurrent();
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }

        public static Exception RestartAsAdmin()
        {
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo();
                startInfo.UseShellExecute = true;
                startInfo.WorkingDirectory = Environment.CurrentDirectory;
                startInfo.FileName = Process.GetCurrentProcess().MainModule.FileName;
                startInfo.Verb = "runas"; // 请求管理员权限

                using (var elevatedProcess = Process.Start(startInfo))
                {
                    if (elevatedProcess == null)
                        throw new InvalidOperationException("Windows 未能启动管理员进程。");
                }
                Environment.Exit(0); // 退出当前进程
                return null;
            }
            catch (Exception error)
            {
                return error;
            }
        }

        private static string GetElevationFailureMessage(Exception error)
        {
            int? errorCode = (error as System.ComponentModel.Win32Exception)?.NativeErrorCode;
            string reason;
            switch (errorCode)
            {
                case 1223:
                    reason = "管理员授权被取消或未完成。需要使用上述功能时，请重新启动程序并允许授权；如提示输入管理员账号，请提供有效凭据。";
                    break;
                case 8235:
                    reason = "可能启用了“只提升签名并验证的可执行文件”策略，当前软件没有签名。个人电脑如果误开启了该策略，可在win+r打开运行，输入 secpol.msc  然后→“本地策略”→“安全选项”中，将“用户账户控制：只提升签名并验证的可执行文件”设为“已禁用”，再尝试启动。";
                    break;
                default:
                    reason = "可能受到账号权限、安全软件或系统管理策略限制。请查看拦截记录，或将下方错误详情提供给开发者或系统管理员。";
                    break;
            }

            return "程序将以普通权限继续运行，部分功能可能受到影响。\n\n" +
                "可能受影响的功能\n" +
                "• OpenP2P 端口转发：自动添加防火墙规则可能失败，导致部分连接受阻；如果已经放行，仍可能正常使用。\n" +
                "• WireGuard 网络：创建、连接或关闭网络可能失败。\n" +
                "• EasyTier 组网：可能无法创建虚拟网卡或完成网络配置。\n" +
                "• 自动添加 Windows 安全中心排除项：可能失败。\n" +
                "• 配置保存、日志和自动更新：如果程序位于受保护目录，可能无法写入文件。\n\n" +
                "本次失败原因及解决方法\n" + reason + "\n\n" +
                "错误详情\n错误信息：" + error.Message + "\n错误代码：" +
                (errorCode.HasValue ? errorCode.Value.ToString(CultureInfo.InvariantCulture) : $"HRESULT 0x{error.HResult:X8}");
        }

        private static void ShowElevationFailure(Window owner, Exception error)
        {
            string message = GetElevationFailureMessage(error);
            Logger.Log("未能获取管理员权限。" + message, "警告");
            var dialog = new MessageBox
            {
                Owner = owner,
                Title = "未能获取管理员权限",
                Caption = "未能获取管理员权限",
                MessageBoxButtons = MessageBoxButton.OK,
                OKButtonText = "确定，继续运行",
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new System.Windows.Controls.ScrollViewer
                {
                    MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 240),
                    VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                    Content = new System.Windows.Controls.TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = Math.Min(560, SystemParameters.WorkArea.Width - 120)
                    }
                }
            };
            dialog.ShowDialog();
        }
        // 窗口操作相关
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const int SW_RESTORE = 9;
        private const uint WM_SYSCOMMAND = 0x0112;
        private const uint SC_RESTORE = 0xF120;

        private static void ActivateExistingInstance()
        {
            string windowTitle = "Openp2p Launcher - 联机工具";
            IntPtr hWnd = FindWindow(null, windowTitle);
            if (hWnd != IntPtr.Zero)
            {
                if (IsIconic(hWnd))
                {
                    ShowWindow(hWnd, SW_RESTORE);
                    SendMessage(hWnd, WM_SYSCOMMAND, (IntPtr)SC_RESTORE, IntPtr.Zero);
                    
                }
                SetForegroundWindow(hWnd);
            }
        }

        void Application_DispatcherUnhandledException(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
        {
           MessageBox.Show($"出现未经处理的异常，如果影响到看功能的使用，可以的话，请将该页面截图或日志给开发者，这有助于解决这个问题: \nMessage:{e.Exception.Message}\nSource: {e.Exception.Source}\nStack Trace: {e.Exception.StackTrace}");
            Logger.Log($"Message: {e.Exception.Message}","错误");
            Logger.Log($"Source: {e.Exception.Source}", "错误");
            Logger.Log($"Stack Trace: {e.Exception.StackTrace}", "错误");
            e.Handled = true;
        }
        

    }
}
