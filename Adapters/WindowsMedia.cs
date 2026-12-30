using RemoteLauncher.Core;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RemoteLauncher.Adapters;

/// <summary>Read-only questions about this PC's screen, video decoder and network.
/// GUIDs and method order are from d3d11.h and netlistmgr.h of the Windows SDK.</summary>
public static class WindowsMedia
{
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);

    /// <summary>The main screen in real pixels, not scaled ones.</summary>
    public static (int Width, int Height) ScreenSize()
    {
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return (0, 0);
        try { return (GetDeviceCaps(dc, 118), GetDeviceCaps(dc, 117)); }
        finally { _ = ReleaseDC(IntPtr.Zero, dc); }
    }

    /// <summary>The monitor a window is on: real pixels whatever the scaling, and its refresh rate.</summary>
    public static DisplayMode DisplayOf(nint window)
    {
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        var mode = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info) || !EnumDisplaySettings(info.Device, -1, ref mode)) return default;
        return new(mode.Width, mode.Height, mode.Hertz);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfoEx
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    // DEVMODEW: only the size of the picture and its rate are read.
    [StructLayout(LayoutKind.Explicit, CharSet = CharSet.Unicode, Size = 220)]
    struct DevMode
    {
        [FieldOffset(68)] public short Size;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int Hertz;
    }

    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(nint monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")] static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);

    /// <summary>Refresh rate of the main screen, 0 when unknown.</summary>
    public static int RefreshRate()
    {
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return 0;
        try { return GetDeviceCaps(dc, 116); }
        finally { _ = ReleaseDC(IntPtr.Zero, dc); }
    }

    /// <summary>Name and driver version of each display adapter, from Windows' device class list.</summary>
    public static IReadOnlyList<(string Name, string Driver)> Graphics()
    {
        var found = new List<(string, string)>();
        try
        {
            using var all = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            foreach (var name in all?.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)) ?? [])
            {
                using var key = all!.OpenSubKey(name);
                if (key?.GetValue("DriverDesc") is string adapter)
                    found.Add((adapter, key.GetValue("DriverVersion") as string ?? "확인 불가"));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return found.Distinct().ToList();
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels,
        uint levelCount, uint sdkVersion, out IntPtr device, out int level, out IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint ProfileCount(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ProfileAt(IntPtr self, uint index, out Guid profile);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CheckFormat(IntPtr self, ref Guid profile, int format, out int supported);

    static readonly Guid VideoDevice = new("10EC4D5B-975A-4689-B9E4-D0AAC30FE333");
    static readonly Guid Av1Profile0 = new("b8be4ccb-cf53-46ba-8d59-d6b8a6da5d2a");

    static T Method<T>(IntPtr self, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size));

    /// <summary>Whether the graphics adapter decodes 8-bit AV1 itself. Null when it could not be asked.</summary>
    public static bool? CanDecodeAv1()
    {
        const int Hardware = 1, VideoSupport = 0x800, SdkVersion = 7, Nv12 = 103;
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, video = IntPtr.Zero;
        try
        {
            if (D3D11CreateDevice(IntPtr.Zero, Hardware, IntPtr.Zero, VideoSupport, IntPtr.Zero, 0, SdkVersion,
                    out device, out _, out context) < 0) return null;
            var id = VideoDevice;
            if (Marshal.QueryInterface(device, in id, out video) < 0) return null;
            var count = Method<ProfileCount>(video, 11)(video);
            for (uint i = 0; i < count; i++)
            {
                if (Method<ProfileAt>(video, 12)(video, i, out var profile) < 0 || profile != Av1Profile0) continue;
                return Method<CheckFormat>(video, 13)(video, ref profile, Nv12, out var supported) >= 0 && supported != 0;
            }
            return false;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException) { return null; }
        finally
        {
            foreach (var pointer in new[] { video, context, device })
                if (pointer != IntPtr.Zero) Marshal.Release(pointer);
        }
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    interface INetwork
    {
        void GetName();
        void SetName();
        void GetDescription();
        void SetDescription();
        Guid GetNetworkId();
    }

    /// <summary>Tells one set of networks from another without naming them: a hash of Windows' network numbers.
    /// Null when Windows does not say.</summary>
    public static string? NetworkKey()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (type is null) return null;
            dynamic manager = Activator.CreateInstance(type)!;
            var ids = new SortedSet<string>(StringComparer.Ordinal);
            foreach (dynamic connection in (System.Collections.IEnumerable)manager.GetNetworkConnections())
            {
                object network = connection.GetNetwork();
                ids.Add(((INetwork)network).GetNetworkId().ToString("N"));
            }
            return ids.Count == 0 ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join(",", ids))))[..16];
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
    }
}
