using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace userdata
{
    internal sealed class RoomPortDto
    {
        [JsonProperty("protocol")]
        public string Protocol { get; set; } = "tcp";

        [JsonProperty("port")]
        public int Port { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }
    }

    internal sealed class PublicRoomDto
    {
        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("game")]
        public string Game { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("tag")]
        public string Tag { get; set; }

        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("nodeId")]
        public string NodeId { get; set; }

        [JsonProperty("nodeName")]
        public string NodeName { get; set; }

        [JsonProperty("dualCore")]
        public bool DualCore { get; set; }

        [JsonProperty("hasPassword")]
        public bool HasPassword { get; set; }

        [JsonProperty("portCount")]
        public int PortCount { get; set; }

        [JsonProperty("mcVersion")]
        public string McVersion { get; set; }

        [JsonProperty("playersOnline")]
        public int PlayersOnline { get; set; }

        [JsonProperty("playersMax")]
        public int PlayersMax { get; set; }

        [JsonProperty("memberCount")]
        public int MemberCount { get; set; }

        [JsonProperty("createdAt")]
        public long CreatedAt { get; set; }
    }

    internal sealed class CreateRoomRequest
    {
        [JsonProperty("hostUid")]
        public string HostUid { get; set; }

        [JsonProperty("nodeId")]
        public string NodeId { get; set; }

        [JsonProperty("nodeName")]
        public string NodeName { get; set; }

        [JsonProperty("dualCore")]
        public bool DualCore { get; set; }

        [JsonProperty("game")]
        public string Game { get; set; } = "minecraft";

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("tag")]
        public string Tag { get; set; }

        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("password")]
        public string Password { get; set; }

        [JsonProperty("isPublic")]
        public bool IsPublic { get; set; }

        [JsonProperty("ports")]
        public List<RoomPortDto> Ports { get; set; } = new List<RoomPortDto>();

        [JsonProperty("mcVersion")]
        public string McVersion { get; set; }

        [JsonProperty("playersOnline")]
        public int PlayersOnline { get; set; }

        [JsonProperty("playersMax")]
        public int PlayersMax { get; set; }
    }

    internal sealed class CreateRoomResponse
    {
        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("hostToken")]
        public string HostToken { get; set; }

        [JsonProperty("expiresIn")]
        public int ExpiresIn { get; set; }

        [JsonProperty("revision")]
        public int Revision { get; set; }

        [JsonProperty("ports")]
        public List<RoomPortDto> Ports { get; set; }
    }

    internal sealed class RoomHeartbeatRequest
    {
        [JsonProperty("hostToken")]
        public string HostToken { get; set; }

        [JsonProperty("nodeId")]
        public string NodeId { get; set; }

        [JsonProperty("nodeName")]
        public string NodeName { get; set; }

        [JsonProperty("dualCore")]
        public bool? DualCore { get; set; }

        [JsonProperty("isPublic")]
        public bool? IsPublic { get; set; }

        [JsonProperty("mcVersion")]
        public string McVersion { get; set; }

        [JsonProperty("playersOnline")]
        public int? PlayersOnline { get; set; }

        [JsonProperty("playersMax")]
        public int? PlayersMax { get; set; }
    }

    internal sealed class RoomHeartbeatResponse
    {
        [JsonProperty("ok")]
        public bool Ok { get; set; }

        [JsonProperty("revision")]
        public int Revision { get; set; }

        [JsonProperty("memberCount")]
        public int MemberCount { get; set; }
    }

    internal sealed class JoinedRoomDto
    {
        [JsonProperty("code")]
        public string Code { get; set; }

        [JsonProperty("game")]
        public string Game { get; set; }

        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("tag")]
        public string Tag { get; set; }

        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("hostUid")]
        public string HostUid { get; set; }

        [JsonProperty("nodeId")]
        public string NodeId { get; set; }

        [JsonProperty("nodeName")]
        public string NodeName { get; set; }

        [JsonProperty("dualCore")]
        public bool DualCore { get; set; }

        [JsonProperty("isPublic")]
        public bool IsPublic { get; set; }

        [JsonProperty("ports")]
        public List<RoomPortDto> Ports { get; set; } = new List<RoomPortDto>();

        [JsonProperty("mcVersion")]
        public string McVersion { get; set; }

        [JsonProperty("playersOnline")]
        public int PlayersOnline { get; set; }

        [JsonProperty("playersMax")]
        public int PlayersMax { get; set; }

        [JsonProperty("memberCount")]
        public int MemberCount { get; set; }

        [JsonProperty("revision")]
        public int Revision { get; set; }
    }

    internal sealed class RoomService
    {
        public static RoomService Instance { get; } = new RoomService();

        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        /// <summary>
        /// 房间模式禁止开放的高危/敏感系统端口，与服务端保持一致。
        /// </summary>
        private static readonly Dictionary<int, string> BlockedPorts = new Dictionary<int, string>
        {
            { 20, "FTP" }, { 21, "FTP" }, { 22, "SSH" }, { 23, "Telnet" }, { 25, "SMTP" },
            { 53, "DNS" }, { 67, "DHCP" }, { 68, "DHCP" }, { 69, "TFTP" }, { 80, "HTTP" },
            { 110, "POP3" }, { 111, "RPC" }, { 135, "RPC" }, { 137, "NetBIOS" }, { 138, "NetBIOS" }, { 139, "NetBIOS" },
            { 143, "IMAP" }, { 161, "SNMP" }, { 389, "LDAP" }, { 443, "HTTPS" }, { 445, "SMB" },
            { 465, "SMTPS" }, { 514, "Syslog" }, { 587, "SMTP" }, { 636, "LDAPS" },
            { 993, "IMAPS" }, { 995, "POP3S" }, { 1433, "MSSQL" }, { 1521, "Oracle" },
            { 2049, "NFS" }, { 3306, "MySQL" }, { 3389, "RDP" }, { 5432, "PostgreSQL" },
            { 5900, "VNC" }, { 5901, "VNC" }, { 5985, "WinRM" }, { 5986, "WinRM" },
            { 6379, "Redis" }, { 9200, "Elasticsearch" }, { 11211, "Memcached" }, { 27017, "MongoDB" }
        };

        private RoomService() { }

        public static bool TryValidatePort(int port, out string error)
        {
            if (port < 1 || port > 65535)
            {
                error = "端口号必须在 1 ~ 65535 之间。";
                return false;
            }
            if (BlockedPorts.TryGetValue(port, out string serviceName))
            {
                error = $"出于安全限制，房间模式禁止开放敏感端口 {port}（{serviceName}）。";
                return false;
            }
            error = null;
            return true;
        }

        private static string BaseUrl => TelemetryService.Instance.ResolveBaseUrl().TrimEnd('/');

        private static HttpRequestMessage CreateRequest(HttpMethod method, string path, object body = null)
        {
            var req = new HttpRequestMessage(method, BaseUrl + path);
            if (!string.IsNullOrEmpty(TelemetryService.DefaultIngestKey))
                req.Headers.TryAddWithoutValidation("X-OPL-Key", TelemetryService.DefaultIngestKey);
            if (body != null)
            {
                string json = JsonConvert.SerializeObject(body, new JsonSerializerSettings
                {
                    NullValueHandling = NullValueHandling.Ignore
                });
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            return req;
        }

        private static string ExtractErrorMessage(string body, int statusCode)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var obj = JObject.Parse(body);
                    string err = obj["error"]?.Value<string>();
                    if (!string.IsNullOrWhiteSpace(err))
                        return err;
                }
            }
            catch { }
            return $"服务器返回错误（HTTP {statusCode}）";
        }

        public async Task<List<PublicRoomDto>> ListPublicRoomsAsync(string query, bool noPwdOnly, CancellationToken ct = default)
        {
            var qs = new List<string>();
            if (!string.IsNullOrWhiteSpace(query))
                qs.Add("q=" + Uri.EscapeDataString(query.Trim()));
            if (noPwdOnly)
                qs.Add("noPwd=1");
            string path = "/api/v1/rooms/public" + (qs.Count > 0 ? "?" + string.Join("&", qs) : string.Empty);

            using (HttpRequestMessage req = CreateRequest(HttpMethod.Get, path))
            using (HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException(ExtractErrorMessage(text, (int)resp.StatusCode));

                var root = JObject.Parse(text);
                var rooms = root["rooms"]?.ToObject<List<PublicRoomDto>>();
                return rooms ?? new List<PublicRoomDto>();
            }
        }

        public async Task<CreateRoomResponse> CreateRoomAsync(CreateRoomRequest input, CancellationToken ct = default)
        {
            using (HttpRequestMessage req = CreateRequest(HttpMethod.Post, "/api/v1/rooms", input))
            using (HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException(ExtractErrorMessage(text, (int)resp.StatusCode));

                return JsonConvert.DeserializeObject<CreateRoomResponse>(text);
            }
        }

        public async Task<RoomHeartbeatResponse> HeartbeatAsync(string code, RoomHeartbeatRequest input, CancellationToken ct = default)
        {
            using (HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/api/v1/rooms/{Uri.EscapeDataString(code)}/heartbeat", input))
            using (HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException(ExtractErrorMessage(text, (int)resp.StatusCode));

                return JsonConvert.DeserializeObject<RoomHeartbeatResponse>(text);
            }
        }

        public async Task<JoinedRoomDto> JoinRoomAsync(string code, string clientUid, string password, CancellationToken ct = default)
        {
            var payload = new
            {
                clientUid = clientUid ?? string.Empty,
                password = password ?? string.Empty
            };
            using (HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/api/v1/rooms/{Uri.EscapeDataString(code)}/join", payload))
            using (HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException(ExtractErrorMessage(text, (int)resp.StatusCode));

                return JsonConvert.DeserializeObject<JoinedRoomDto>(text);
            }
        }

        public async Task LeaveRoomAsync(string code, string clientUid)
        {
            if (string.IsNullOrWhiteSpace(code))
                return;
            try
            {
                var payload = new { clientUid = clientUid ?? string.Empty };
                using (HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/api/v1/rooms/{Uri.EscapeDataString(code)}/leave", payload))
                using (await Client.SendAsync(req).ConfigureAwait(false))
                {
                }
            }
            catch { }
        }

        public async Task CloseRoomAsync(string code, string hostToken)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(hostToken))
                return;
            try
            {
                using (HttpRequestMessage req = CreateRequest(HttpMethod.Delete, $"/api/v1/rooms/{Uri.EscapeDataString(code)}"))
                {
                    req.Headers.TryAddWithoutValidation("X-Host-Token", hostToken);
                    using (await Client.SendAsync(req).ConfigureAwait(false))
                    {
                    }
                }
            }
            catch { }
        }

        public async Task ReportRoomAsync(string code, string reason, CancellationToken ct = default)
        {
            var payload = new { reason = reason ?? string.Empty };
            using (HttpRequestMessage req = CreateRequest(HttpMethod.Post, $"/api/v1/rooms/{Uri.EscapeDataString(code)}/report", payload))
            using (HttpResponseMessage resp = await Client.SendAsync(req, ct).ConfigureAwait(false))
            {
                string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException(ExtractErrorMessage(text, (int)resp.StatusCode));
            }
        }
    }
}
