using System;
using System.IO;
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

        public static string ToMirror(string url) => url != null && url.StartsWith(Origin, StringComparison.Ordinal)
            ? Mirror + url.Substring(Origin.Length)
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

        public async Task<string> ReadReleaseNotesAsync(string version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return null;

            string cache = $"release-{version}.md";
            var release = await files.FetchAsync($"releases/{version}.md", NonEmptyText);
            if (release != null)
            {
                files.WriteCache(cache, release.Content);
                return release.Value;
            }

            var cached = files.ReadCache(cache, NonEmptyText);
            if (cached != null)
                return cached;

            var legacy = await files.FetchAsync("json/" + LegacyFile, ParseLegacyNotes);
            if (legacy == null)
                return files.ReadCache("release-legacy.txt", NonEmptyText) ?? files.ReadCache(LegacyFile, ParseLegacyNotes);

            files.WriteCache("release-legacy.txt", legacy.Value);
            return legacy.Value;
        }

        private static string NonEmptyText(string text) => string.IsNullOrWhiteSpace(text) ? null : text;
        private static string ParseLegacyNotes(string text) => NonEmptyText(JsonConvert.DeserializeObject<LegacyNotes>(text)?.Uplog);

        private sealed class LegacyNotes
        {
            public string Uplog { get; set; }
        }
    }
}
