using System.Text.Json;
using System.Xml.Linq;

namespace RemoteLauncher.Core;

public sealed record TailscalePeer(string HostName, string Os, bool Online, bool Active, string CurAddr, string Relay, string Ip, DateTimeOffset? KeyExpiry = null, string DnsName = "")
{
    /// <summary>The name Tailscale resolves. It differs from the computer's own name when that was taken ("-1").</summary>
    public string Name => DnsName.Split('.')[0] is { Length: > 0 } first ? first : HostName;
}

public sealed record TailscaleStatus(string BackendState, IReadOnlyList<TailscalePeer> Peers, DateTimeOffset? KeyExpiry = null)
{
    /// <summary>Parses `tailscale status --json`.</summary>
    public static TailscaleStatus Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var peers = new List<TailscalePeer>();
        if (root.TryGetProperty("Peer", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in map.EnumerateObject().Select(x => x.Value))
            {
                var ip = p.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array && ips.GetArrayLength() > 0
                    ? ips[0].GetString() ?? "" : "";
                peers.Add(new TailscalePeer(Text(p, "HostName"), Text(p, "OS"), Flag(p, "Online"),
                    Flag(p, "Active"), Text(p, "CurAddr"), Text(p, "Relay"), ip, Time(p, "KeyExpiry"), Text(p, "DNSName")));
            }
        }
        var expiry = root.TryGetProperty("Self", out var self) && self.ValueKind == JsonValueKind.Object ? Time(self, "KeyExpiry") : null;
        return new TailscaleStatus(root.GetProperty("BackendState").GetString() ?? "", peers, expiry);
    }

    static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Absent when key expiry is switched off for the device.</summary>
    static DateTimeOffset? Time(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.TryGetDateTimeOffset(out var time) ? time : null;

    static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

public sealed record SunshineInfo(string HostName, bool Busy)
{
    /// <summary>Parses the XML of Sunshine's /serverinfo page.</summary>
    public static SunshineInfo Parse(string xml)
    {
        var root = XDocument.Parse(xml.Trim()).Root ?? throw new FormatException("빈 응답");
        var state = (string?)root.Element("state") ?? throw new FormatException("state 항목이 없습니다.");
        return new SunshineInfo((string?)root.Element("hostname") ?? "", state.EndsWith("_BUSY", StringComparison.Ordinal));
    }
}
