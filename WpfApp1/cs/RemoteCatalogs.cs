using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace userdata
{
    internal sealed class TunnelPresetCatalog
    {
        public int SchemaVersion { get; set; }
        public List<TunnelPreset> Presets { get; set; }

        public static TunnelPresetCatalog Parse(string text, bool legacy = false)
        {
            var catalog = JsonConvert.DeserializeObject<TunnelPresetCatalog>(text);
            if (catalog?.Presets == null || (!legacy && catalog.SchemaVersion != 1))
                return null;

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var preset in catalog.Presets)
            {
                if (preset == null || string.IsNullOrWhiteSpace(preset.Name) || !names.Add(preset.Name) ||
                    preset.Tunnel == null || preset.Tunnel.Count == 0)
                    return null;

                foreach (var tunnel in preset.Tunnel)
                {
                    if (tunnel == null || tunnel.SPort < 1 || tunnel.SPort > 65535 ||
                        tunnel.CPort < 0 || tunnel.CPort > 65535)
                        return null;
                    if (tunnel.CPort == 0)
                        tunnel.CPort = tunnel.SPort;
                    tunnel.Type = tunnel.Type?.ToLowerInvariant();
                    if (tunnel.Type != "tcp" && tunnel.Type != "udp")
                        return null;
                }
            }

            catalog.SchemaVersion = 1;
            return catalog;
        }
    }

    internal sealed class TunnelPreset
    {
        public string Name { get; set; }
        public string Note { get; set; }
        public List<PresetTunnel> Tunnel { get; set; }
    }

    internal sealed class PresetTunnel
    {
        public int SPort { get; set; }
        public int CPort { get; set; }
        public string Type { get; set; }
    }

    internal sealed class NodeCatalog
    {
        public int SchemaVersion { get; set; }
        public string DefaultNodeId { get; set; }
        public List<OpenP2pNode> Nodes { get; set; }

        public static NodeCatalog Parse(string text, bool legacy = false)
        {
            NodeCatalog catalog;
            if (legacy)
            {
                var old = JsonConvert.DeserializeObject<LegacyNodes>(text)?.Servers;
                if (old == null || old.Any(node => node == null || string.IsNullOrWhiteSpace(node.ServerHost)))
                    return null;

                var nodes = old.Select(node => new OpenP2pNode
                {
                    Id = HostId(node.ServerHost),
                    Name = node.ServerName,
                    Host = node.ServerHost,
                    Token = node.Token,
                    Core = node.ServerName == "主节点" ? OpenP2pNode.CurrentCore : OpenP2pNode.LegacyCore
                }).ToList();
                catalog = new NodeCatalog
                {
                    SchemaVersion = 1,
                    Nodes = nodes,
                    DefaultNodeId = (nodes.FirstOrDefault(node => !node.UsesLegacyCore) ?? nodes.FirstOrDefault())?.Id
                };
            }
            else
            {
                catalog = JsonConvert.DeserializeObject<NodeCatalog>(text);
            }

            if (catalog?.Nodes == null || catalog.SchemaVersion != 1)
                return null;

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in catalog.Nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.Id) || !Regex.IsMatch(node.Id, @"\A[a-z0-9][a-z0-9_.-]{0,252}\z") ||
                    !ids.Add(node.Id) || string.IsNullOrWhiteSpace(node.Name) || !IsHost(node.Host) ||
                    (node.Core != OpenP2pNode.CurrentCore && node.Core != OpenP2pNode.LegacyCore))
                    return null;
            }

            bool hasValidDefault = catalog.Nodes.Count == 0
                ? string.IsNullOrEmpty(catalog.DefaultNodeId)
                : ids.Contains(catalog.DefaultNodeId);
            return hasValidDefault ? catalog : null;
        }

        // Prefer a known selection even when hosts, display names, or ordering change.
        // A missing preferred ID is not permission to pick a different server.
        public OpenP2pNode Select(string preferredId, string configuredHost, bool allowDefault = true)
        {
            if (!string.IsNullOrEmpty(preferredId))
                return Nodes.FirstOrDefault(node => node.Id == preferredId);

            var configured = Nodes.FirstOrDefault(node => HostId(node.Host) == HostId(configuredHost));
            return configured ?? (allowDefault ? Nodes.FirstOrDefault(node => node.Id == DefaultNodeId) : null);
        }

        private static bool IsHost(string host)
        {
            var kind = Uri.CheckHostName(host);
            return kind == UriHostNameType.Dns || kind == UriHostNameType.IPv4;
        }

        private static string HostId(string host) => host?.TrimEnd('.').ToLowerInvariant();

        private sealed class LegacyNodes
        {
            public List<LegacyNode> Servers { get; set; }
        }

        private sealed class LegacyNode
        {
            public string ServerHost { get; set; }
            public string ServerName { get; set; }

            [JsonProperty(Required = Required.Always)]
            [JsonConverter(typeof(NodeTokenConverter))]
            public ulong Token { get; set; }
        }
    }

    internal sealed class OpenP2pNode
    {
        public const string CurrentCore = "current";
        public const string LegacyCore = "legacy";
        public const string FastP2pCore = "fastp2p";
        public const string CurrentExecutable = "openp2p.exe";
        public const string LegacyExecutable = "openp2p21.exe";

        public string Id { get; set; }
        public string Name { get; set; }
        public string Host { get; set; }

        [JsonProperty(Required = Required.Always)]
        [JsonConverter(typeof(NodeTokenConverter))]
        public ulong Token { get; set; }

        public string Core { get; set; }

        [JsonIgnore]
        public bool UsesLegacyCore => Core == LegacyCore;

        [JsonIgnore]
        public bool UsesFastP2pCore => Core == FastP2pCore;
    }

    internal sealed class NodeTokenConverter : JsonConverter
    {
        public override bool CanConvert(Type objectType) => objectType == typeof(ulong);

        public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
        {
            if ((reader.TokenType == JsonToken.String || reader.TokenType == JsonToken.Integer) &&
                ulong.TryParse(Convert.ToString(reader.Value, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out ulong token))
                return token;

            throw new JsonSerializationException("Node token must be an unsigned 64-bit integer.");
        }

        public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            => writer.WriteValue(Convert.ToString(value, CultureInfo.InvariantCulture));
    }
}
