using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

/// <summary>A device as `usbipd state` tells it on the laptop.</summary>
/// <param name="Id">Maker and product number, or null when it names none.</param>
/// <param name="BusId">Null while it is not plugged in.</param>
/// <param name="Shared">The number of its sharing entry, or null when it is not shared.</param>
/// <param name="Client">The address that is using it now, or null.</param>
public sealed record UsbipdDevice(string? Id, string? BusId, string? Shared, string? Client, string Name);

/// <summary>A usbipd rule that shares devices by itself when somebody asks for them ("AutoBind").</summary>
/// <param name="Id">The product it is for, or null for any.</param>
/// <param name="BusId">The place it is for, or null for any.</param>
public sealed record UsbipPolicy(string Guid, bool Allow, string? Id, string? BusId)
{
    /// <summary>Lets this product be lent wherever it is plugged in.</summary>
    public bool Follows(string device) => Allow && Id == device && BusId is null;

    /// <summary>Would lend something that is not one of these.</summary>
    public bool Lends(IEnumerable<string> notOnly) => Allow && (Id is null || !notOnly.Contains(Id));
}

public static class UsbipdState
{
    /// <summary>What the device looks like on the laptop while another PC has it.</summary>
    public const string StandIn = "80ee/cafe";

    public static IReadOnlyList<UsbipdDevice> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Devices", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new FormatException("usbipd state");
        return list.EnumerateArray().Select(d => new UsbipdDevice(
            UsbId.FromInstance(Text(d, "InstanceId") ?? ""), Text(d, "BusId"), Text(d, "PersistedGuid"),
            Text(d, "ClientIPAddress"), Text(d, "Description") ?? "")).ToList();
    }

    static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text ? text : null;
}

/// <summary>A device the desktop has, as `usbip port` tells it.</summary>
public sealed record UsbipImport(int Port, string Host, string BusId, string? Id, string Name)
{
    /// <summary>The same connection, whatever name it is shown under.</summary>
    public bool Is(UsbipImport? other) => other is not null && Port == other.Port && Host == other.Host && BusId == other.BusId;
}

/// <summary>A device another PC offers, as `usbip list -r` tells it.</summary>
public sealed record UsbipOffer(string BusId, string Id, string Name);

/// <summary>What usbip-win2's usbip.exe prints. Lines that are not known are passed over.</summary>
public static partial class UsbipOutput
{
    [GeneratedRegex(@"^Port\s+(\d+):")] private static partial Regex PortLine();
    [GeneratedRegex(@"^(.*)\(([0-9a-fA-F]{4}):([0-9a-fA-F]{4})\)$")] private static partial Regex Product();
    [GeneratedRegex(@"^->\s*usbip://(.+):\d+/(\S+)$")] private static partial Regex Remote();
    [GeneratedRegex(@"^(\d+-\d+(?:\.\d+)*)\s*:\s*(.*)\(([0-9a-fA-F]{4}):([0-9a-fA-F]{4})\)$")] private static partial Regex Offer();
    [GeneratedRegex(@"^\d+-\d+(?:\.\d+)*$")] private static partial Regex Bus();

    public static bool IsBusId(string? text) => text is not null && Bus().IsMatch(text) && !text.Contains('\n');

    static string Id(string vendor, string product) => UsbId.Format(Convert.ToInt32(vendor, 16), Convert.ToInt32(product, 16));

    public static IReadOnlyList<UsbipImport> Ports(string output)
    {
        var found = new List<UsbipImport>();
        int? port = null;
        string? id = null;
        var name = "";
        foreach (var line in output.Split('\n').Select(l => l.Trim()))
        {
            if (PortLine().Match(line) is { Success: true } p)
            {
                port = int.TryParse(p.Groups[1].Value, out var number) ? number : null;
                id = null;
                name = "";
            }
            else if (port is null) continue;
            else if (Remote().Match(line) is { Success: true } r)
            {
                found.Add(new(port.Value, r.Groups[1].Value.Trim('[', ']'), r.Groups[2].Value, id, name));
                port = null;
            }
            else if (Product().Match(line) is { Success: true } d)
            {
                id = Id(d.Groups[2].Value, d.Groups[3].Value);
                name = d.Groups[1].Value.Trim();
            }
        }
        return found;
    }

    public static IReadOnlyList<UsbipOffer> Offers(string output) => output.Split('\n')
        .Select(l => Offer().Match(l.Trim())).Where(m => m.Success)
        .Select(m => new UsbipOffer(m.Groups[1].Value, Id(m.Groups[3].Value, m.Groups[4].Value), m.Groups[2].Value.Trim())).ToList();

    /// <summary>What `attach --terse` answers: the port and nothing else.</summary>
    public static int? AttachedPort(string output) =>
        int.TryParse(output.Trim(), out var port) && port is > 0 and < 256 ? port : null;
}

/// <summary>The commands given to usbip.exe on the desktop.</summary>
public static class UsbipCommand
{
    public static string[] Port => ["port"];
    public static string[] List(string host) => ["list", "-r", host];
    // --once: it is the launcher that connects again. Without it usbip would wait 30 seconds before it tried.
    public static string[] Attach(string host, string busId) =>
        ["attach", "-r", host, "-b", busId, "--once", "--receive-mode", "low-latency", "--terse"];
    public static string[] Detach(int port) => ["detach", "-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture)];
}

public static class Tailnet
{
    /// <summary>One address out of the ranges Tailscale gives its devices, written the usual way.</summary>
    public static bool IsAddress(string? text)
    {
        if (!IPAddress.TryParse(text, out var address) || address.ToString() != text) return false;
        var b = address.GetAddressBytes();
        return b.Length == 4 ? b[0] == 100 && (b[1] & 0xC0) == 64
            : b[0] == 0xfd && b[1] == 0x7a && b[2] == 0x11 && b[3] == 0x5c && b[4] == 0xa1 && b[5] == 0xe0;
    }
}

public enum UsbipFirewall { Allowed, Missing, Blocked, TooWide, OpenRange, Off, Unknown }

/// <summary>A Windows firewall rule, as far as usbipd is concerned. No program means any program.</summary>
public sealed record UsbipRule(
    string Name, string? Program, bool Inbound, bool Allow, bool Enabled, int Protocol, string LocalPorts, string Remote, int Profiles)
{
    /// <summary>Tells one rule from the others of the same name, to find it again when it is put back.</summary>
    public string Key => string.Join('|', Name, Allow ? "allow" : "block", LocalPorts, Remote);
}

/// <summary>The laptop's port is to be open to one address only: usbipd itself asks nobody for a password.</summary>
public static class UsbipRules
{
    static bool About(UsbipRule r, string program)
    {
        if (!r.Inbound || r.Protocol is not (6 or 256)) return false;
        var ports = r.LocalPorts.Split(',').Select(p => p.Trim()).ToList();
        if (r.Program is null) return ports.Contains("3240");   // rules for every port and program are not about usbipd
        return string.Equals(r.Program, program, StringComparison.OrdinalIgnoreCase)
            && (r.LocalPorts is "" or "*" || Covers(ports));
    }

    static bool Covers(IEnumerable<string> ports) => ports.Any(p => p.Split('-') is var range && int.TryParse(range[0], out var from)
        && from <= UsbipTransport.UsbipPort
        && UsbipTransport.UsbipPort <= (range.Length > 1 && int.TryParse(range[1], out var to) ? to : from));

    /// <summary>Windows writes a single address back with a mask.</summary>
    static bool OnlyFrom(string remote, string host) => remote.Length > 0 && remote.Split(',').Select(a => a.Trim())
        .All(a => a == host || a == host + "/32" || a == host + "/128" || a == host + "/255.255.255.255" || a == $"{host}-{host}");

    /// <summary>Rules that block the port, or that open it to more than the paired desktop.</summary>
    public static bool Conflicts(UsbipRule rule, string program, string host) =>
        rule.Enabled && About(rule, program) && (!rule.Allow || !OnlyFrom(rule.Remote, host));

    /// <summary>A rule as usbipd-win's installer makes it, on or off: it lets more than single addresses in to usbipd.</summary>
    public static bool Opened(UsbipRule rule, string program) => rule is { Allow: true, Program: not null } && About(rule, program)
        && !(rule.Remote.Length > 0 && rule.Remote.Split(',').All(a => IsOne(a.Trim())));

    static bool IsOne(string remote) => remote.Split('/') is var parts && IPAddress.TryParse(parts[0], out _)
        && (parts.Length == 1 || parts[1] is "32" or "128" or "255.255.255.255");

    public static UsbipFirewall State(IEnumerable<UsbipRule> rules, string program, string host, int activeProfiles)
    {
        var mine = rules.Where(r => r.Enabled && (r.Profiles & activeProfiles) != 0 && About(r, program)).ToList();
        if (mine.Any(r => !r.Allow)) return UsbipFirewall.Blocked;
        if (mine.Any(r => !OnlyFrom(r.Remote, host))) return UsbipFirewall.TooWide;
        // A range opened for every program is there for something else, so it is told and never switched off.
        if (rules.Any(r => r is { Enabled: true, Inbound: true, Allow: true, Program: null, Protocol: 6 or 256 } && (r.Profiles & activeProfiles) != 0
            && Covers(r.LocalPorts.Split(',').Select(p => p.Trim())) && !OnlyFrom(r.Remote, host))) return UsbipFirewall.OpenRange;
        return mine.Count > 0 ? UsbipFirewall.Allowed : UsbipFirewall.Missing;
    }
}
