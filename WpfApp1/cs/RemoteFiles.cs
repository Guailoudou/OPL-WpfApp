using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;
using OPL_WpfApp.Utils;

namespace userdata
{
    internal sealed class RemoteFiles
    {
        private const string Origin = "https://file.gldhn.top/file/";
        private const string Mirror = "https://gitee.com/guailoudou/urlfile/raw/main/file/";
        private const string MirrorRaw = "https://raw.giteeusercontent.com/guailoudou/urlfile/raw/main/file/";
        private readonly HttpClient client;
        private readonly string cacheDirectory;

        public static readonly RemoteFiles Default = new RemoteFiles(new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(6),
            MaxResponseContentBufferSize = 1024 * 1024
        }, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin"));

        public RemoteFiles(HttpClient client, string cacheDirectory)
        {
            this.client = client;
            this.cacheDirectory = cacheDirectory;
        }

        public async Task<RemoteFile<T>> FetchAsync<T>(string path, Func<string, T> parse) where T : class
        {
            foreach (string source in new[] { Origin, Mirror })
            {
                try
                {
                    using (var response = await client.GetAsync(source + path))
                    {
                        if (!response.IsSuccessStatusCode || !IsKnownFileUrl(response.RequestMessage?.RequestUri))
                            continue;

                        string text = await response.Content.ReadAsStringAsync();
                        var value = parse(text);
                        if (value != null)
                            return new RemoteFile<T>(value, text, source == Mirror);
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException ||
                                           ex is JsonException || ex is IOException)
                {
                    // A bad response from one source must not suppress the other source or the local cache.
                }
            }
            return null;
        }

        private static bool IsKnownFileUrl(Uri uri)
        {
            string absolute = uri?.IsAbsoluteUri == true ? uri.AbsoluteUri : null;
            return absolute != null && (absolute.StartsWith(Origin, StringComparison.Ordinal) ||
                absolute.StartsWith(Mirror, StringComparison.Ordinal) || absolute.StartsWith(MirrorRaw, StringComparison.Ordinal));
        }

        public T ReadCache<T>(string name, Func<string, T> parse) where T : class
        {
            try
            {
                string path = Path.Combine(cacheDirectory, name);
                return File.Exists(path) ? parse(File.ReadAllText(path)) : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                Logger.Log($"[警告] 无法读取缓存 {name}（{ex.GetType().Name}）");
                return null;
            }
        }

        public bool WriteCache(string name, string text)
        {
            string path = Path.Combine(cacheDirectory, name);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(cacheDirectory);
                File.WriteAllText(temp, text);
                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.Log($"[警告] 无法写入缓存 {name}（{ex.GetType().Name}）");
                return false;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public IReadOnlyList<string> ListCachedFileNames(string searchPattern)
        {
            try
            {
                if (!Directory.Exists(cacheDirectory))
                    return Array.Empty<string>();
                return Directory.GetFiles(cacheDirectory, searchPattern)
                    .Select(Path.GetFileName)
                    .ToArray();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        public static string ToMirror(string url) => url != null && url.StartsWith(Origin, StringComparison.Ordinal)
            ? Mirror + url.Substring(Origin.Length)
            : url;

        public static string ToOrigin(string url) => url != null && url.StartsWith(Mirror, StringComparison.Ordinal)
            ? Origin + url.Substring(Mirror.Length)
            : url;
    }

    internal sealed class RemoteFile<T> where T : class
    {
        public RemoteFile(T value, string content, bool fromMirror)
        {
            Value = value;
            Content = content;
            FromMirror = fromMirror;
        }

        public T Value { get; }
        public string Content { get; }
        public bool FromMirror { get; }
    }

    internal sealed class RemoteCatalogService
    {
        private const string NodesFile = "nodes-v1.json";
        private const string PresetsFile = "tunnel-presets-v1.json";
        private const string ReleasesIndexFile = "releases-v1.json";
        private const string SponsorsFile = "thank.json";
        private const string LegacyFile = "preset.json";
        private readonly RemoteFiles files;

        public RemoteCatalogService(RemoteFiles files) => this.files = files;

        public NodeCatalog ReadNodes() => ReadCatalog(NodesFile, text => NodeCatalog.Parse(text), text => NodeCatalog.Parse(text, true));
        public Task<NodeCatalog> RefreshNodesAsync() => RefreshCatalogAsync(NodesFile, text => NodeCatalog.Parse(text), text => NodeCatalog.Parse(text, true));

        public TunnelPresetCatalog ReadPresets() => ReadCatalog(PresetsFile, text => TunnelPresetCatalog.Parse(text), text => TunnelPresetCatalog.Parse(text, true));
        public Task<TunnelPresetCatalog> RefreshPresetsAsync() => RefreshCatalogAsync(PresetsFile, text => TunnelPresetCatalog.Parse(text), text => TunnelPresetCatalog.Parse(text, true));

        private T ReadCatalog<T>(string name, Func<string, T> parse, Func<string, T> parseLegacy) where T : class
            => files.ReadCache(name, parse) ?? files.ReadCache("legacy-" + name, parse) ?? files.ReadCache(LegacyFile, parseLegacy);

        private async Task<T> RefreshCatalogAsync<T>(string name, Func<string, T> parse, Func<string, T> parseLegacy) where T : class
        {
            var current = await files.FetchAsync("json/" + name, parse);
            if (current != null)
            {
                files.WriteCache(name, current.Content);
                return current.Value;
            }

            // After migrating, a temporary outage must not restore nodes or templates removed from v1.
            var cached = files.ReadCache(name, parse);
            if (cached != null)
                return cached;

            var legacy = await files.FetchAsync("json/" + LegacyFile, parseLegacy);
            if (legacy == null)
                return ReadCatalog(name, parse, parseLegacy);

            files.WriteCache("legacy-" + name, JsonConvert.SerializeObject(legacy.Value));
            return legacy.Value;
        }

        public async Task<IReadOnlyList<string>> ReadReleaseVersionsAsync(string currentVersion)
        {
            var versions = new HashSet<string>(StringComparer.Ordinal);
            if (AppVersion.ParseSemVer(currentVersion) != null)
                versions.Add(currentVersion.Trim());

            var remote = await files.FetchAsync("json/" + ReleasesIndexFile, ParseReleaseIndex);
            ReleaseIndexCatalog index = null;
            if (remote != null)
            {
                files.WriteCache(ReleasesIndexFile, remote.Content);
                index = remote.Value;
            }
            else
            {
                index = files.ReadCache(ReleasesIndexFile, ParseReleaseIndex);
            }

            if (index?.Versions != null)
            {
                foreach (string v in index.Versions)
                {
                    if (AppVersion.ParseSemVer(v) != null)
                        versions.Add(v.Trim());
                }
            }

            foreach (string cachedName in files.ListCachedFileNames("release-*.md"))
            {
                const string prefix = "release-";
                const string suffix = ".md";
                if (cachedName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    cachedName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    string candidate = cachedName.Substring(prefix.Length, cachedName.Length - prefix.Length - suffix.Length);
                    if (AppVersion.ParseSemVer(candidate) != null)
                        versions.Add(candidate);
                }
            }

            return versions
                .OrderByDescending(v => AppVersion.ParseSemVer(v) ?? new Version(0, 0, 0))
                .ToArray();
        }

        public async Task<string> ReadReleaseNotesAsync(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return null;

            string normalized = version.Trim();
            string cache = $"release-{normalized}.md";
            var release = await files.FetchAsync($"releases/{normalized}.md", NonEmptyText);
            if (release != null)
            {
                files.WriteCache(cache, release.Content);
                return release.Value;
            }

            var cached = files.ReadCache(cache, NonEmptyText);
            if (cached != null)
                return cached;

            if (!string.Equals(normalized, AppVersion.Current, StringComparison.Ordinal))
                return null;

            var legacy = await files.FetchAsync("json/" + LegacyFile, ParseLegacyNotes);
            if (legacy == null)
                return files.ReadCache("release-legacy.txt", NonEmptyText) ?? files.ReadCache(LegacyFile, ParseLegacyNotes);

            files.WriteCache("release-legacy.txt", legacy.Value);
            return legacy.Value;
        }

        public async Task<IReadOnlyList<SponsorEntry>> ReadSponsorsAsync()
        {
            var remote = await files.FetchAsync("json/" + SponsorsFile, ParseSponsors);
            if (remote != null)
            {
                files.WriteCache(SponsorsFile, remote.Content);
                return remote.Value;
            }

            return files.ReadCache(SponsorsFile, ParseSponsors);
        }

        private static string NonEmptyText(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
        private static string ParseLegacyNotes(string text) => NonEmptyText(JsonConvert.DeserializeObject<LegacyNotes>(text)?.Uplog);

        private static ReleaseIndexCatalog ParseReleaseIndex(string text)
        {
            var parsed = JsonConvert.DeserializeObject<ReleaseIndexCatalog>(text);
            if (parsed == null || parsed.SchemaVersion != 1 || parsed.Versions == null)
                return null;
            return parsed;
        }

        private static IReadOnlyList<SponsorEntry> ParseSponsors(string text)
        {
            var raw = JsonConvert.DeserializeObject<RawSponsorList>(text);
            if (raw?.List == null)
                return null;

            var merged = new List<SponsorEntry>();
            var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in raw.List)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Name))
                    continue;

                string name = item.Name.Trim();
                string amountText = string.IsNullOrWhiteSpace(item.Num) ? "" : item.Num.Trim();
                bool hasAmount = decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount);

                if (indexByKey.TryGetValue(name, out int existingIdx))
                {
                    if (hasAmount)
                    {
                        merged[existingIdx].Amount += amount;
                        merged[existingIdx].HasAmount = true;
                    }
                }
                else
                {
                    int idx = merged.Count;
                    merged.Add(new SponsorEntry
                    {
                        Name = name,
                        Amount = hasAmount ? amount : 0m,
                        HasAmount = hasAmount,
                        RawAmountText = amountText,
                        OriginalOrder = idx
                    });
                    indexByKey[name] = idx;
                }
            }

            return merged.ToArray();
        }

        private sealed class LegacyNotes
        {
            public string Uplog { get; set; }
        }

        private sealed class ReleaseIndexCatalog
        {
            [JsonProperty("schemaVersion")]
            public int SchemaVersion { get; set; }

            [JsonProperty("versions")]
            public List<string> Versions { get; set; }
        }

        private sealed class RawSponsorList
        {
            [JsonProperty("list")]
            public List<RawSponsorItem> List { get; set; }
        }

        private sealed class RawSponsorItem
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("num")]
            public string Num { get; set; }

            [JsonProperty("platform")]
            public string Platform { get; set; }
        }
    }

    internal sealed class SponsorEntry
    {
        public string Name { get; set; }
        public string Platform { get; set; }
        public decimal Amount { get; set; }
        public bool HasAmount { get; set; }
        public string RawAmountText { get; set; }
        public int OriginalOrder { get; set; }

        public string DisplayAmount => HasAmount
            ? "¥" + (Amount == Math.Truncate(Amount)
                ? Amount.ToString("0", CultureInfo.InvariantCulture)
                : Amount.ToString("0.##", CultureInfo.InvariantCulture))
            : RawAmountText;
    }
}
