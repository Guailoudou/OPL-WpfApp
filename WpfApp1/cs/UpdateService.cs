using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using OPL_WpfApp;
using OPL_WpfApp.Utils;

namespace userdata
{
    internal sealed class UpdateService
    {
        private const string ManifestName = "update.json";
        private readonly RemoteFiles files;
        private readonly string binDirectory;
        public static readonly UpdateService Default = new UpdateService(RemoteFiles.Default,
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin"));

        public UpdateService(RemoteFiles files, string binDirectory)
        {
            this.files = files;
            this.binDirectory = binDirectory;
        }

        public UpdateInfo ReadCached() => files.ReadCache(ManifestName, UpdateInfo.Parse);

        public async Task<UpdateInfo> CheckAsync(settings preferences, bool fastP2pOnly = false)
        {
            var manifest = await files.FetchAsync("json/" + ManifestName, UpdateInfo.Parse);
            if (manifest == null)
            {
                Logger.Log("[警告] 未能获取更新清单，FastP2P 首次安装将尝试使用缓存");
                return null;
            }

            if (fastP2pOnly)
                return manifest.Value;

            // The exit-time updater needs the same manifest as the download.
            if (!files.WriteCache(ManifestName, manifest.Content))
                return manifest.Value;

            var update = manifest.Value;
            string PackageUrl(string url) => manifest.FromMirror ? RemoteFiles.ToMirror(url) : url;

            if (update.IsNewerThanCurrent())
            {
                if (!preferences.Auto_up)
                    Logger.Log("[提示] 有新版主程序，但自动更新已关闭");
                else if (UpdateInfo.IsDownload(update.UpUrl, update.UpHash))
                {
                    Logger.Log("[提示] 开始后台下载主程序更新包");
                    new Updata(PackageUrl(update.UpUrl), "nvb.zip",
                        expectedHash: update.UpHash,
                        updaterUrl: PackageUrl("https://file.gldhn.top/file/updata.exe"));
                }
                else
                    Logger.Log("[警告] 主程序更新缺少有效下载地址或校验值");
            }

            string openP2pPath = Path.Combine(binDirectory, OpenP2pNode.CurrentExecutable);
            if (preferences.Auto_upop && NeedsCoreUpdate(openP2pPath, update.OpUrl, update.OpHash))
            {
                Logger.Log("[提示] 开始后台下载 OpenP2P 更新包");
                MainWindow_opl.over = false;
                new Updata(PackageUrl(update.OpUrl), "openp2p.zip", expectedHash: update.OpHash);
            }

            string easyTierPath = Path.Combine(binDirectory, "easytier-windows-x86_64", "easytier-core.exe");
            if (preferences.Auto_upet && NeedsCoreUpdate(easyTierPath, update.EtUrl, update.EtHash))
            {
                Logger.Log("[提示] 开始后台下载 EasyTier 更新包");
                new Updata(PackageUrl(update.EtUrl), "easytier.zip", binDirectory, true,
                    update.EtHash, easyTierPath);
            }
            return update;
        }

        private static bool NeedsCoreUpdate(string file, string url, string hash) => UpdateInfo.IsDownload(url, hash) &&
            (!File.Exists(file) || !string.Equals(Net.CalculateMD5Hash(file), hash, StringComparison.OrdinalIgnoreCase));
    }

    internal sealed class UpdateInfo
    {
        public int? Version { get; set; }
        public string AppVersion { get; set; }
        public string UpUrl { get; set; }
        public string UpHash { get; set; }
        public string OpUrl { get; set; }
        public string OpHash { get; set; }
        public string FpVersion { get; set; }
        public string FpUrl { get; set; }
        public string FpSha256 { get; set; }
        public string EtUrl { get; set; }
        public string EtHash { get; set; }

        public bool HasFastP2p => userdata.AppVersion.ParseSemVer(FpVersion) != null &&
            FastP2pSupport.IsValidReleaseUrl(FpVersion, FpUrl) && FpSha256?.Length == 64 &&
            Array.TrueForAll(FpSha256.ToCharArray(), Uri.IsHexDigit);

        public bool IsNewerThanCurrent()
        {
            var remote = userdata.AppVersion.ParseSemVer(AppVersion);
            if (remote != null)
                return remote > userdata.AppVersion.Parsed;
            return Version.HasValue && Version.Value > userdata.AppVersion.LegacyVersionCode;
        }

        public static UpdateInfo Parse(string text)
        {
            var manifest = JsonConvert.DeserializeObject<UpdateInfo>(text);
            if (manifest == null)
                return null;

            bool hasAppVersion = !string.IsNullOrWhiteSpace(manifest.AppVersion);
            if (hasAppVersion && userdata.AppVersion.ParseSemVer(manifest.AppVersion) == null)
                return null;
            if (manifest.Version.HasValue && manifest.Version.Value < 0)
                return null;
            if (!hasAppVersion && !manifest.Version.HasValue)
                return null;

            return manifest;
        }

        public static bool IsDownload(string url, string hash) => IsMd5(hash) &&
            Uri.TryCreate(url, UriKind.Absolute, out var parsed) && parsed.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(parsed.UserInfo);

        public static bool IsMd5(string hash) => hash?.Length == 32 && Array.TrueForAll(hash.ToCharArray(), Uri.IsHexDigit);
    }
}
