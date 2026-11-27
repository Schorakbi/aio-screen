using System.Runtime.InteropServices;

namespace AioScreen.Sensors;

/// <summary>Windows performance counters (the same data Task Manager shows), read through pdh.dll.</summary>
internal sealed class Pdh : IDisposable
{
    [StructLayout(LayoutKind.Explicit)]
    struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double DoubleValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);

    const uint PDH_FMT_DOUBLE = 0x00000200;
    const uint PDH_FMT_NOCAP100 = 0x00008000;
    const uint PDH_CSTATUS_VALID_DATA = 0;
    const uint PDH_CSTATUS_NEW_DATA = 1;

    IntPtr _query;
    public bool Ok { get; private set; }

    public Pdh()
    {
        Ok = PdhOpenQuery(null, IntPtr.Zero, out _query) == 0;
    }

    /// <summary>Adds a counter by its English path; returns IntPtr.Zero if it does not exist.</summary>
    public IntPtr Add(string path)
    {
        if (!Ok) return IntPtr.Zero;
        return PdhAddEnglishCounter(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
    }

    public void Collect()
    {
        if (Ok) PdhCollectQueryData(_query);
    }

    public double? Read(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        if (PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, IntPtr.Zero, out var v) != 0) return null;
        if (v.CStatus != PDH_CSTATUS_VALID_DATA && v.CStatus != PDH_CSTATUS_NEW_DATA) return null;
        return v.DoubleValue;
    }

    public void Dispose()
    {
        if (Ok) PdhCloseQuery(_query);
        Ok = false;
    }
}
