using System.Text.RegularExpressions;

namespace RemoteLauncher.Core;

/// <summary>A kind of device the user chose to lend. Only its maker and product numbers and a name to show are kept.</summary>
/// <param name="Tablet">A pen tablet, which is what the pressure advice is for.</param>
public sealed record UsbPick(string Id, string Name, bool Tablet = false)
{
    /// <summary>More than anybody plugs in, and few enough to be looked through.</summary>
    public const int Most = 8;

    /// <summary>Up to 0.14 there was one tablet. It becomes the first of the list, once.</summary>
    public static List<UsbPick> TakeOver(UsbPick? tablet, IEnumerable<UsbPick>? list)
    {
        var all = (list ?? []).Where(p => p is not null && UsbId.Valid(p.Id)).DistinctBy(p => p.Id).Take(Most).ToList();
        if (all.Count == 0 && tablet is not null && UsbId.Valid(tablet.Id)) all.Add(tablet with { Tablet = true });
        return all;
    }
}

/// <summary>The "USB 연결" switch and the chosen devices, read again whenever they matter.</summary>
public sealed record UsbUse(bool On, IReadOnlyList<UsbPick> Picks);

/// <summary>How well a device can be lent. From <see cref="KeyboardOnly"/> on it cannot be chosen.</summary>
public enum UsbFit { Fine, Unsure, Maybe, Storage, KeyboardOnly, Hub, Bluetooth, Network }

public sealed record UsbDevice(string Id, string Name, UsbFit Fit = UsbFit.Fine, bool Keyboard = false, bool Mouse = false, bool Tablet = false)
{
    public bool Blocked => Fit >= UsbFit.KeyboardOnly;

    /// <summary>What to know before choosing it, or null.</summary>
    public string? Warning => Fit switch
    {
        UsbFit.Unsure => "어떤 장치인지 알 수 없어 안 될 수도 있습니다.",
        UsbFit.Maybe => "카메라, 소리, 지문 인식처럼 끊김에 민감한 기능이 있어 안 될 수도 있습니다.",
        UsbFit.Storage => "저장장치입니다. 원격이 끝나거나 회선이 끊기면 뽑힌 것과 같아서 파일이 손상될 수 있습니다.",
        UsbFit.KeyboardOnly => "키보드나 마우스로만 쓰이는 장치는 고를 수 없습니다. 원격 화면에서 이미 그대로 쓸 수 있습니다.",
        UsbFit.Hub => "USB 허브는 고를 수 없습니다. 허브에 꽂은 장치를 고르세요.",
        UsbFit.Bluetooth => "블루투스 어댑터는 고를 수 없습니다. 노트북의 블루투스 장치가 모두 끊깁니다.",
        UsbFit.Network => "네트워크 어댑터는 고를 수 없습니다. 노트북의 인터넷과 원격이 끊길 수 있습니다.",
        _ => null,
    };
}

/// <summary>What a device is, from what Windows wrote down about it. Something unknown may be chosen, with a warning.</summary>
public static partial class UsbKinds
{
    /// <summary>Wacom, Huion, UC-Logic, XP-Pen, Veikk. Some of their tablets show only a maker's own interface.</summary>
    static readonly string[] TabletMakers = ["56a", "256c", "5543", "28bd", "2feb"];

    public static bool TabletMaker(string? id) => id is not null && TabletMakers.Contains(id.Split('/')[0]);

    [GeneratedRegex(@"^USB\\Class_([0-9A-F]{2})&SubClass_([0-9A-F]{2})&Prot_([0-9A-F]{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex Interface();

    [GeneratedRegex(@"^HID_DEVICE_UP:([0-9A-F]{4})_U:([0-9A-F]{4})$", RegexOptions.IgnoreCase)]
    private static partial Regex Collection();

    /// <param name="compatible">The compatible ids of the device and its interfaces.</param>
    /// <param name="kinds">Windows' setup classes and driver services for them.</param>
    /// <param name="hid">The hardware ids of its HID parts, which tell a pen from a mouse.</param>
    public static (UsbFit Fit, bool Keyboard, bool Mouse, bool Tablet) Judge(
        string id, IEnumerable<string> compatible, IEnumerable<string> kinds, IEnumerable<string> hid)
    {
        var parts = compatible.Select(c => Interface().Match(c)).Where(m => m.Success)
            .Select(m => $"{m.Groups[1].Value}/{m.Groups[2].Value}/{m.Groups[3].Value}".ToUpperInvariant()).ToHashSet();
        var kind = kinds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var uses = hid.Select(h => Collection().Match(h)).Where(m => m.Success)
            .Select(m => $"{m.Groups[1].Value}/{m.Groups[2].Value}".ToUpperInvariant()).ToHashSet();
        bool Class(string code) => parts.Any(p => p.StartsWith(code, StringComparison.Ordinal));
        bool Kind(params string[] names) => names.Any(kind.Contains);

        var keyboard = parts.Contains("03/01/01") || uses.Contains("0001/0006") || uses.Contains("0001/0007");
        var mouse = parts.Contains("03/01/02") || uses.Contains("0001/0002");
        // A digitizer or a pen; a touch screen (0004) is neither.
        var tablet = uses.Contains("000D/0001") || uses.Contains("000D/0002") || TabletMaker(id);

        UsbFit Fit()
        {
            if (Class("09/") || Kind("USBHUB3", "usbhub")) return UsbFit.Hub;
            if (parts.Contains("E0/01/01") || Kind("Bluetooth", "BTHUSB")) return UsbFit.Bluetooth;
            if (Kind("Net") || parts.Contains("E0/01/03") || parts.Contains("EF/04/01") || Class("02/06/") || Class("02/0D/") || Class("02/0E/")) return UsbFit.Network;
            if (Class("08/") || Kind("USBSTOR", "UASPStor")) return UsbFit.Storage;
            if (tablet) return UsbFit.Fine;
            if (Class("01/") || Class("0E/") || Kind("Biometric", "Camera", "Image", "MEDIA")) return UsbFit.Maybe;
            var onlyHid = parts.Count > 0 && parts.All(p => p.StartsWith("03/", StringComparison.Ordinal));
            if (!onlyHid) return UsbFit.Unsure;
            // Media and power keys (000C, 0001/0080) belong to keyboards and mice. A maker's own part may be anything.
            var plain = uses.Count > 0
                ? uses.All(u => u is "0001/0001" or "0001/0002" or "0001/0006" or "0001/0007" or "0001/0080" || u.StartsWith("000C/", StringComparison.Ordinal))
                : parts.All(p => p is "03/01/01" or "03/01/02");
            if (keyboard || mouse) return plain ? UsbFit.KeyboardOnly : UsbFit.Unsure;
            return uses.Count > 0 ? UsbFit.Fine : UsbFit.Unsure;
        }
        return (Fit(), keyboard, mouse, tablet);
    }
}

public static partial class UsbId
{
    /// <summary>The form it is kept and compared in: hexadecimal without leading zeros.</summary>
    public static string Format(int vendor, int product) => $"{vendor:x}/{product:x}";

    [GeneratedRegex("^[0-9a-f]{1,4}/[0-9a-f]{1,4}$")]
    private static partial Regex Form();

    /// <summary>The only thing the administrator side accepts.</summary>
    public static bool Valid(string? id) => id is not null && Form().IsMatch(id) && !id.Contains('\n');

    /// <summary>As usbipd writes it: 056a:0374.</summary>
    public static string ToHardware(string id)
    {
        if (!Valid(id)) throw new FormatException("device id");
        var parts = id.Split('/');
        return $"{parts[0].PadLeft(4, '0')}:{parts[1].PadLeft(4, '0')}";
    }

    [GeneratedRegex("^([0-9a-fA-F]{4}):([0-9a-fA-F]{4})$")]
    private static partial Regex Hardware();

    public static string? FromHardware(string? text) => text is not null && Hardware().Match(text) is { Success: true } m
        ? Format(Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : null;

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex Instance();

    /// <summary>From a Windows device instance id, or null when it names no product (a root hub).</summary>
    public static string? FromInstance(string instance) => Instance().Match(instance) is { Success: true } m
        ? Format(Convert.ToInt32(m.Groups[1].Value, 16), Convert.ToInt32(m.Groups[2].Value, 16)) : null;
}
