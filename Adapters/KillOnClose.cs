using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RemoteLauncher.Adapters;

/// <summary>A Windows job that ends its processes when the launcher's handle to it closes, which Windows does
/// even when the launcher is killed.</summary>
static class KillOnClose
{
    const int ExtendedLimitInformation = 9;
    const uint LimitKillOnJobClose = 0x2000;

    static readonly IntPtr Job = Create();

    static IntPtr Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        var limits = new Extended { Basic = new Basic { LimitFlags = LimitKillOnJobClose } };
        if (job != IntPtr.Zero) SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<Extended>());
        return job;
    }

    /// <summary>Best effort: without it the helper is still stopped by the launcher as long as that runs.</summary>
    public static void Add(Process process)
    {
        try
        {
            if (Job != IntPtr.Zero) AssignProcessToJobObject(Job, process.Handle);
        }
        catch (InvalidOperationException) { }   // it has ended already
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Basic
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Counters
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Extended
    {
        public Basic Basic;
        public Counters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateJobObjectW(IntPtr security, string? name);

    [DllImport("kernel32.dll")]
    static extern bool SetInformationJobObject(IntPtr job, int kind, ref Extended data, int size);

    [DllImport("kernel32.dll")]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
}
