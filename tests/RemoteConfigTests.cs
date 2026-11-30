using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using userdata;

internal static class RemoteConfigTests
{
    private static readonly string MaxToken = ulong.MaxValue.ToString(CultureInfo.InvariantCulture);
    private static readonly string OldPresets = @"{
      ""version"":81, ""uplog"":""Old release notes"",
      ""presets"":[{""name"":""Game"",""tunnel"":[{""Sport"":1234,""Cport"":0,""type"":""TCP""}]}],
      ""servers"": [
        {""ServerHost"":""MAIN.example.test"",""ServerName"":""主节点"",""Token"":""MAX_TOKEN""},
        {""ServerHost"":""backup.example.test"",""ServerName"":""Backup"",""Token"":42}
      ]
    }".Replace("MAX_TOKEN", MaxToken);
    private static readonly string Nodes = @"{
      ""schemaVersion"":1, ""defaultNodeId"":""main.example.test"", ""nodes"": [
        {""id"":""backup.example.test"",""host"":""new.example.test"",""name"":""Renamed"",""token"":""42"",""core"":""legacy""},
        {""id"":""main.example.test"",""host"":""main.example.test"",""name"":""Main"",""token"":MAX_TOKEN,""core"":""current""}
      ]
    }".Replace("MAX_TOKEN", MaxToken);
    private const string NoNodes = @"{""schemaVersion"":1,""nodes"":[]}";

    private static void Main() => RunAsync().GetAwaiter().GetResult();

    private static async Task RunAsync()
    {
        VerifyCatalogValidation();
        await VerifySplitAndFallback();
        await VerifyIndependentUpdateCheck();
        Console.WriteLine("Remote configuration tests passed.");
    }

    private static void VerifyCatalogValidation()
    {
        var old = NodeCatalog.Parse(OldPresets, legacy: true);
        var current = NodeCatalog.Parse(Nodes);
        Require(old.Select(null, "missing.example.test").Id == "main.example.test", "Legacy main node is the default.");
        Require(old.Select(null, "BACKUP.example.test.").UsesLegacyCore, "Migrate a previously configured hostname.");
        Require(current.Select(null, "local.example.test", allowDefault: false) == null, "Do not override a local-only node.");
        var selected = current.Select("backup.example.test", "main.example.test");
        Require(selected.Name == "Renamed" && selected.Host == "new.example.test" && selected.UsesLegacyCore,
            "A rename, host change, and reordering preserve selection by ID and by core kind.");
        Require(current.Select("removed.example.test", "main.example.test") == null, "Removed selection does not switch to default.");
        Require(current.Nodes[1].Token == ulong.MaxValue, "Unsigned 64-bit tokens keep their precision.");
        Require(NodeCatalog.Parse(Nodes.Replace(@"""legacy""", @"""unsupported""")) == null, "Unknown core is rejected.");
        Require(NodeCatalog.Parse(Nodes.Replace(@"""backup.example.test""", @"""main.example.test""")) == null, "Duplicate IDs are rejected.");
        bool rejected = false;
        try { rejected = NodeCatalog.Parse(Nodes.Replace(MaxToken, MaxToken + "0")) == null; }
        catch (Newtonsoft.Json.JsonException) { rejected = true; }
        Require(rejected, "An out-of-range node token must not be accepted.");

        var entry = TunnelPresetCatalog.Parse(OldPresets, legacy: true).Presets.Single().Tunnel.Single();
        Require(entry.CPort == entry.SPort && entry.Type == "tcp", "Legacy implicit local port and case are normalized.");
        Require(TunnelPresetCatalog.Parse(OldPresets.Replace("1234", "70000"), legacy: true) == null,
            "An invalid port is rejected.");
    }

    private static async Task VerifySplitAndFallback()
    {
        using (var scope = new LocalTest())
        {
            var catalog = new RemoteCatalogService(scope.Files);
            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/preset.json") ? OldPresets : null;
            var templates = await catalog.RefreshPresetsAsync();
            Require(templates.Presets.Count == 1 && catalog.ReadPresets() != null, "First-run template migration is cached.");
            Require(catalog.ReadNodes() == null && !File.Exists(Path.Combine(scope.Cache, "preset.json")),
                "Template migration cannot write unrelated node data or overwrite the legacy cache.");
            Require(scope.Handler.Requests.All(uri => !uri.AbsolutePath.EndsWith("/update.json")),
                "Opening templates doesn't fetch update metadata.");

            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/nodes-v1.json") && request.Host == "gitee.com" ? Nodes : null;
            Require((await catalog.RefreshNodesAsync()).Nodes.Count == 2 && catalog.ReadNodes() != null,
                "A failed main-site request falls back to the mirror.");
            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/nodes-v1.json") ? NoNodes : null;
            Require((await catalog.RefreshNodesAsync()).Nodes.Count == 0, "A valid empty catalog removes all recommended nodes.");
            scope.Handler.Requests.Clear();
            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/preset.json") ? OldPresets : "invalid JSON";
            var offline = await catalog.RefreshNodesAsync();
            Require(offline.Nodes.Count == 0 && scope.Handler.Requests.All(uri => !uri.AbsolutePath.EndsWith("/preset.json")),
                "Once migrated, invalid responses preserve the new cache and do not revive deleted legacy nodes.");

            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/preset.json") ? OldPresets : null;
            Require(await catalog.ReadReleaseNotesAsync(81) == "Old release notes", "Old release notes work before migration.");
            scope.Handler.Resolve = request => request.AbsolutePath.EndsWith("/releases/81.md") ? "# New notes" : null;
            Require(await catalog.ReadReleaseNotesAsync(81) == "# New notes", "Release notes are fetched by PVN.");
            scope.Handler.Resolve = request => null;
            Require(await catalog.ReadReleaseNotesAsync(81) == "# New notes", "Release notes have their own offline cache.");
        }
    }

    private static async Task VerifyIndependentUpdateCheck()
    {
        using (var scope = new LocalTest())
        {
            const string manifest = "{\"version\":82,\"upurl\":\"https://file.gldhn.top/file/uppack/fixture.zip\",\"uphash\":\"0123456789abcdef0123456789abcdef\"}";
            scope.Handler.Resolve = uri => uri.AbsolutePath.EndsWith("/update.json") && uri.Host == "gitee.com" ? manifest : null;
            var service = new UpdateService(scope.Files, scope.Cache);
            await service.CheckAsync(new settings { Auto_up = true });
            Require(scope.Handler.Requests.Count == 2 && scope.Handler.Requests.All(uri => uri.AbsolutePath.EndsWith("/update.json")),
                "Update checks use only update.json and fall back independently of all catalogs.");
            Require(service.ReadCached().Version == 82 && Updata.Downloads.Single().StartsWith("https://gitee.com/", StringComparison.Ordinal),
                "The validated manifest and mirror choice are used for the download.");
            Updata.Downloads.Clear();
            await service.CheckAsync(new settings());
            Require(Updata.Downloads.Count == 0, "An update check respects disabled automatic updates.");
            scope.Handler.Resolve = uri => "{\"version\":null}";
            await service.CheckAsync(new settings { Auto_up = true });
            Require(service.ReadCached().Version == 82 && Updata.Downloads.Count == 0,
                "Invalid manifests neither overwrite the cache nor start a new download from stale metadata.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class LocalTest : IDisposable
    {
        public readonly string Cache;
        public readonly StubHandler Handler = new StubHandler();
        public readonly RemoteFiles Files;
        private readonly HttpClient client;

        public LocalTest()
        {
            string job = Environment.GetEnvironmentVariable("CLAUDE_JOB_DIR");
            Cache = Path.Combine(string.IsNullOrEmpty(job) ? Path.GetTempPath() : Path.Combine(job, "tmp"), "opl-remote-config-" + Guid.NewGuid());
            client = new HttpClient(Handler);
            Files = new RemoteFiles(client, Cache);
        }

        public void Dispose()
        {
            client.Dispose();
            if (Directory.Exists(Cache))
                Directory.Delete(Cache, true);
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public readonly List<Uri> Requests = new List<Uri>();
        public Func<Uri, string> Resolve;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri);
            string body = Resolve(request.RequestUri);
            return Task.FromResult(new HttpResponseMessage(body == null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(body ?? "")
            });
        }
    }
}

// The test links the actual configuration/update logic but must not download executables or start a UI.
namespace OPL_WpfApp
{
    internal static class MainWindow_opl { public static bool over; }
}

namespace OPL_WpfApp.Utils
{
    internal static class Logger { public static void Log(string message) { } }
}

namespace userdata
{
    internal sealed class settings
    {
        public bool Auto_up { get; set; }
        public bool Auto_upop { get; set; }
        public bool Auto_upet { get; set; }
    }

    internal static class Net
    {
        public static int Getpvn() => 81;
        public static string CalculateMD5Hash(string path) => throw new InvalidOperationException("Unexpected executable verification.");
    }

    internal sealed class Updata
    {
        public static readonly List<string> Downloads = new List<string>();
        public Updata(string url, string name, string directory = null, bool zip = false, string expectedHash = null,
            string verifyPath = null, string updaterUrl = null) => Downloads.Add(url);
    }
}
