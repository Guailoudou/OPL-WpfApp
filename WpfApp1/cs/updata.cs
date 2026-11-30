using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OPL_WpfApp.Utils;
using OPL_WpfApp;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;
namespace userdata
{
    internal class Updata
    {
        public Task DownloadTask { get; } = Task.CompletedTask;

        public Updata(string url,string SaveName, string absolutePath="",bool iszip=false,
            string expectedHash=null, string verifyPath=null, string updaterUrl=null)
        {
            if (SaveName == "openp2p.zip" && string.IsNullOrWhiteSpace(expectedHash))
            {
                MainWindow_opl.over = false;
                Logger.Log("[错误]缺少openp2p文件校验值，已取消更新", "错误");
                return;
            }

            string absolutePathed;
            if(absolutePath=="")
                absolutePathed = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", SaveName);
            else
                absolutePathed = Path.Combine(absolutePath, SaveName);
            if (!File.Exists(absolutePathed))
            {
                DownloadTask = Dmfile(url, SaveName, absolutePath, iszip, expectedHash, verifyPath);
                if (SaveName == "nvb.zip")
                    _ = Dmfile(updaterUrl ?? Net.Getmirror("https://file.gldhn.top/file/updata.exe"), "updata.exe", AppDomain.CurrentDomain.BaseDirectory);
            }else
            {
                Logger.Log($"[提示]文件已存在，无需下载：{absolutePathed}");
            }

        }
        public async Task Dmfile(string url,string name,string savePath = "", bool iszip = false,
            string expectedHash = null, string verifyPath = null)
        {
            Logger.Log($"[提示]开始下载文件：{url} 保存名 ：{name}");
            string dsavePath = AppDomain.CurrentDomain.BaseDirectory;
            if (savePath == "")
                dsavePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", name);
            else
                dsavePath = Path.Combine(savePath, name);
            //Thread.Sleep(2000);
            using (HttpClient client = new HttpClient())
            {
                try
                {
                    // 发送GET请求获取文件的字节流
                    byte[] fileBytes = await client.GetByteArrayAsync(url);

                    // 将字节流写入到本地文件
                    File.WriteAllBytes(dsavePath, fileBytes);

                    Logger.Log($"[提示]文件已成功下载到：{dsavePath}");
                    if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updata.exe")) && name == "nvb.zip")
                        MessageBox.Show("已完成更新文件下载，建议重启以完成最后更新！", "提示");
                    if(name== "openp2p.zip" || name == "openp2p21.zip")
                    {
                        string saveOPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", name);
                        string openP2pVerifyPath = name == "openp2p.zip"
                            ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", OpenP2pNode.CurrentExecutable)
                            : null;
                        bool extracted = File.Exists(saveOPath) && OPL_WpfApp.App.ExtractZipAndOverwrite(
                            saveOPath,
                            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin"),
                            openP2pVerifyPath,
                            expectedHash);
                        if (name == "openp2p.zip")
                            MainWindow_opl.over = extracted;
                        if (extracted)
                        {
                            Logger.Log($"[提示]已完成关键文件下载！可以启动程序了");
                        }
                        else
                        {
                            Logger.Log("[错误]关键文件解压或校验失败，请重试", "错误");
                        }
                    }
                    if (iszip)
                    {
                        if (File.Exists(dsavePath))
                        {
                            if (OPL_WpfApp.App.ExtractZipAndOverwrite(
                                dsavePath, savePath, verifyPath, expectedHash))
                                Logger.Log($"[提示]已解压文件：{dsavePath}");
                            else
                                Logger.Log($"[错误]解压文件失败：{dsavePath}", "错误");
                        }
                    }
                }
                catch (HttpRequestException ex)
                {
                    Logger.Log($"下载失败: {ex.Message} ");
                    if (name == "openp2p.zip")
                    {
                        MessageBox.Show("关键文件下载失败，你可以尝试重启或者下载压缩包版本，如果你之前可以正常启动，可以在设置关闭openp2p文件校验后重启", "错误");
                    }
                }
                catch (OperationCanceledException)
                {
                    Logger.Log("[警告] 文件下载已取消或超时：" + name);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    Logger.Log($"文件操作失败: {ex.Message}");
                }
            }
        }
    }
}
