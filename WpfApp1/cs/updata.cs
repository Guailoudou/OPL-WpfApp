using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using OPL_WpfApp;
using OPL_WpfApp.Utils;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace userdata
{
    internal class Updata
    {
        private const int AttemptsPerSource = 2;
        private const int CopyBufferSize = 81920;

        public Task DownloadTask { get; } = Task.CompletedTask;

        public Updata(string url, string SaveName, string absolutePath = "", bool iszip = false,
            string expectedHash = null, string verifyPath = null, string updaterUrl = null)
        {
            if (SaveName == "openp2p.zip" && string.IsNullOrWhiteSpace(expectedHash))
            {
                MainWindow_opl.over = false;
                Logger.Log("[错误]缺少openp2p文件校验值，已取消更新", "错误");
                return;
            }

            string absolutePathed = string.IsNullOrEmpty(absolutePath)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", SaveName)
                : Path.Combine(absolutePath, SaveName);

            if (!File.Exists(absolutePathed) ||
                SaveName == FastP2pSupport.ExecutableName ||
                SaveName == FastP2pSupport.ArchiveName)
            {
                if (SaveName == "nvb.zip")
                {
                    string resolvedUpdaterUrl = updaterUrl ?? Net.Getmirror("https://file.gldhn.top/file/updata.exe");
                    DownloadTask = DownloadAppUpdateAsync(url, resolvedUpdaterUrl, expectedHash);
                }
                else
                {
                    DownloadTask = Dmfile(url, SaveName, absolutePath, iszip, expectedHash, verifyPath);
                }
            }
            else
            {
                Logger.Log($"[提示]文件已存在，无需下载：{absolutePathed}");
            }
        }

        private async Task DownloadAppUpdateAsync(string packageUrl, string updaterUrl, string packageHash)
        {
            string updaterPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updata.exe");
            Task<bool> packageTask = Dmfile(packageUrl, "nvb.zip", expectedHash: packageHash, notifyAppUpdate: false);
            Task<bool> updaterTask = Dmfile(updaterUrl, "updata.exe", AppDomain.CurrentDomain.BaseDirectory, notifyAppUpdate: false);

            await Task.WhenAll(packageTask, updaterTask);

            if (packageTask.Result && (updaterTask.Result || File.Exists(updaterPath)))
            {
                ShowMessageAsync("已完成更新文件下载，建议重启以完成最后更新！", "提示");
            }
        }

        public async Task<bool> Dmfile(string url, string name, string savePath = "", bool iszip = false,
            string expectedHash = null, string verifyPath = null, bool notifyAppUpdate = true)
        {
            string dsavePath = string.IsNullOrEmpty(savePath)
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", name)
                : Path.Combine(savePath, name);

            List<string> candidates = BuildCandidateUrls(url);
            string lastError = null;
            bool downloaded = false;

            for (int sourceIndex = 0; sourceIndex < candidates.Count && !downloaded; sourceIndex++)
            {
                string currentUrl = candidates[sourceIndex];
                for (int attempt = 1; attempt <= AttemptsPerSource && !downloaded; attempt++)
                {
                    if (attempt > 1)
                        await Task.Delay(1000);

                    string attemptTag = sourceIndex == 0 ? $"主源第{attempt}次" : $"备用源第{attempt}次";
                    Logger.Log($"[提示]开始下载文件（{attemptTag}）：{currentUrl} 保存名 ：{name}");

                    string tempPath = dsavePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    string tempExtractedExe = null;
                    try
                    {
                        await DownloadToTempFileAsync(currentUrl, tempPath, forceNewConnection: attempt > 1);

                        if (name == FastP2pSupport.ArchiveName)
                        {
                            string targetExePath = FastP2pSupport.ExecutablePath;
                            tempExtractedExe = targetExePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                            if (!FastP2pSupport.TryExtractVerifiedExecutable(tempPath, tempExtractedExe, expectedHash, out string extractError))
                            {
                                lastError = extractError ?? "FastP2P 压缩包解压或校验失败";
                                Logger.Log($"[警告]下载校验失败（{attemptTag}）：{name} - {lastError}");
                                continue;
                            }

                            Directory.CreateDirectory(Path.GetDirectoryName(targetExePath));
                            if (File.Exists(targetExePath))
                                File.Replace(tempExtractedExe, targetExePath, null);
                            else
                                File.Move(tempExtractedExe, targetExePath);

                            downloaded = true;
                            Logger.Log($"[提示]FastP2P 核心已解压并校验完成：{targetExePath}");
                            continue;
                        }

                        // 这两种下载的校验值对应文件本身，校验通过后才替换旧文件。
                        bool fastP2p = name == FastP2pSupport.ExecutableName;
                        if (fastP2p || (name == "nvb.zip" && !string.IsNullOrWhiteSpace(expectedHash)))
                        {
                            string actualHash = fastP2p ? FastP2pSupport.Sha256(tempPath) : Net.CalculateMD5Hash(tempPath);
                            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                            {
                                lastError = $"校验值不匹配（期望 {expectedHash}，实际 {actualHash ?? "null"}）";
                                Logger.Log($"[警告]下载校验失败（{attemptTag}）：{name} - {lastError}");
                                continue;
                            }
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(dsavePath));
                        if (File.Exists(dsavePath))
                            File.Replace(tempPath, dsavePath, null);
                        else
                            File.Move(tempPath, dsavePath);

                        downloaded = true;
                        Logger.Log($"[提示]文件已成功下载到：{dsavePath}");
                    }
                    catch (OperationCanceledException)
                    {
                        lastError = "下载超时或已取消";
                        Logger.Log($"[警告]文件下载超时（{attemptTag}）：{name}");
                    }
                    catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is WebException || ex is UnauthorizedAccessException)
                    {
                        string root = ex.GetBaseException()?.Message;
                        lastError = string.IsNullOrWhiteSpace(root) || string.Equals(root, ex.Message, StringComparison.Ordinal)
                            ? ex.Message
                            : $"{ex.Message} ({root})";
                        Logger.Log($"[警告]下载失败（{attemptTag}）：{name} - {lastError}");
                    }
                    finally
                    {
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                        try { if (tempExtractedExe != null && File.Exists(tempExtractedExe)) File.Delete(tempExtractedExe); } catch { }
                    }
                }
            }

            if (!downloaded)
            {
                Logger.Log($"[错误]下载失败: {name} - {lastError ?? "未知错误"}", "错误");
                if (name == "openp2p.zip")
                {
                    ShowMessageAsync("关键文件下载失败，你可以尝试重启或者下载压缩包版本，如果你之前可以正常启动，可以在设置关闭openp2p文件校验后重启", "错误");
                }
                return false;
            }

            if (notifyAppUpdate && name == "nvb.zip" &&
                File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updata.exe")))
            {
                ShowMessageAsync("已完成更新文件下载，建议重启以完成最后更新！", "提示");
            }

            if (name == "openp2p.zip" || name == "openp2p21.zip")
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
                    Logger.Log("[提示]已完成关键文件下载！可以启动程序了");
                else
                    Logger.Log("[错误]关键文件解压或校验失败，请重试", "错误");
            }

            if (iszip && File.Exists(dsavePath))
            {
                if (OPL_WpfApp.App.ExtractZipAndOverwrite(dsavePath, savePath, verifyPath, expectedHash))
                    Logger.Log($"[提示]已解压文件：{dsavePath}");
                else
                    Logger.Log($"[错误]解压文件失败：{dsavePath}", "错误");
            }

            return true;
        }

        private static async Task DownloadToTempFileAsync(string url, string tempPath, bool forceNewConnection)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tempPath));

            using (var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.None
            })
            using (var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMinutes(3)
            })
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (forceNewConnection)
                    request.Headers.ConnectionClose = true;

                using (HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
                {
                    response.EnsureSuccessStatusCode();
                    long? expectedLength = response.Content.Headers.ContentLength;

                    using (Stream responseStream = await response.Content.ReadAsStreamAsync())
                    using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
                    {
                        await responseStream.CopyToAsync(fileStream, CopyBufferSize);
                        await fileStream.FlushAsync();

                        if (expectedLength.HasValue && fileStream.Length != expectedLength.Value)
                        {
                            throw new IOException($"文件下载不完整（期望 {expectedLength.Value} 字节，实际 {fileStream.Length} 字节）");
                        }
                    }
                }
            }
        }

        private static List<string> BuildCandidateUrls(string url)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(url))
                return list;

            list.Add(url);

            string mirror = RemoteFiles.ToMirror(url);
            if (!string.Equals(mirror, url, StringComparison.OrdinalIgnoreCase))
                list.Add(mirror);

            string origin = RemoteFiles.ToOrigin(url);
            if (!string.Equals(origin, url, StringComparison.OrdinalIgnoreCase) &&
                !list.Exists(u => string.Equals(u, origin, StringComparison.OrdinalIgnoreCase)))
                list.Add(origin);

            return list;
        }

        private static void ShowMessageAsync(string message, string title)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
                MessageBox.Show(message, title);
            else
                dispatcher.BeginInvoke(new Action(() => MessageBox.Show(message, title)));
        }
    }
}
