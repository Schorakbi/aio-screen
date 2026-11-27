using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AioScreen.Sensors;

/// <summary>
/// AMD Ryzen (Zen 1 to Zen 5) temperatures through the PawnIO driver and its official, signed AMDFamily17 module.
/// Only two kinds of read are made: the Tctl register and the per-chiplet (CCD) registers. Needs admin rights
/// (PawnIO only lets administrators in), so this runs in the small helper process, never in the screen.
/// Register addresses and formulas are the ones LibreHardwareMonitor uses (Amd17Cpu.cs).
/// </summary>
internal sealed class AmdTemp : IDisposable
{
    const uint TctlRegister = 0x00059800;       // THM_TCON_CUR_TMP
    const uint CcdBaseZen4Zen5 = 0x00059B08;    // CCD1 temperature, family 19h model 61h and family 1Ah model 44h
    const uint RangeSelect = 0x80000;
    const uint TjSelect = 0x30000;

    public enum Status { Ok = 0, PawnIoMissing = 1, ModuleRefused = 2, UnsupportedCpu = 3, ReadFailed = 4, NotAdmin = 5 }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int OpenFn(out IntPtr handle);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int LoadFn(IntPtr handle, byte[] blob, nuint size);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int ExecuteFn(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] input, nuint inSize, [Out] ulong[] output, nuint outSize, out nuint written);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate int CloseFn(IntPtr handle);

    readonly IntPtr _library;
    readonly IntPtr _handle;
    readonly ExecuteFn _execute;
    readonly CloseFn _close;
    readonly bool _hasCcdRegisters;
    readonly Mutex _pciLock;

    AmdTemp(IntPtr library, IntPtr handle, ExecuteFn execute, CloseFn close, bool hasCcdRegisters)
    {
        _library = library;
        _handle = handle;
        _execute = execute;
        _close = close;
        _hasCcdRegisters = hasCcdRegisters;
        // Other monitoring tools (HWiNFO, LibreHardwareMonitor...) take this lock around the same index/data registers.
        _pciLock = new Mutex(false, @"Global\Access_PCI");
    }

    /// <summary>Opens PawnIO and loads the AMD module. Null (with the reason) if it can't.</summary>
    public static AmdTemp? Open(out Status status)
    {
        var (vendor, family, model) = CpuId();
        if (vendor != "AuthenticAMD" || family < 0x17 || family > 0x1A)
        {
            status = Status.UnsupportedCpu;
            return null;
        }

        string? dll = FindLibrary();
        if (dll == null || !NativeLibrary.TryLoad(dll, out var library))
        {
            status = Status.PawnIoMissing;
            return null;
        }

        var open = Export<OpenFn>(library, "pawnio_open");
        var load = Export<LoadFn>(library, "pawnio_load");
        var execute = Export<ExecuteFn>(library, "pawnio_execute");
        var close = Export<CloseFn>(library, "pawnio_close");
        if (open == null || load == null || execute == null || close == null || open(out var handle) < 0)
        {
            NativeLibrary.Free(library);
            status = Status.PawnIoMissing;
            return null;
        }

        var module = ReadModule();
        if (module == null || load(handle, module, (nuint)module.Length) < 0)
        {
            close(handle);
            NativeLibrary.Free(library);
            status = Status.ModuleRefused;
            return null;
        }

        status = Status.Ok;
        return new AmdTemp(library, handle, execute, close, (family == 0x19 && model == 0x61) || (family == 0x1A && model == 0x44));
    }

    /// <summary>CPU temperature as Ryzen Master and HWiNFO show it (Tctl).</summary>
    public double ReadTctl()
    {
        uint raw = ReadSmn(TctlRegister);
        bool offset = (raw & RangeSelect) != 0 || (raw & TjSelect) == TjSelect;
        double celsius = (raw >> 21) * 0.125;
        return offset ? celsius - 49 : celsius;
    }

    /// <summary>Temperature of each active chiplet (2 on a 9950X3D). Empty where the CPU has no such registers.</summary>
    public List<double> ReadCcds()
    {
        var list = new List<double>();
        if (!_hasCcdRegisters) return list;
        for (uint i = 0; i < 8; i++)
        {
            uint raw = ReadSmn(CcdBaseZen4Zen5 + i * 4) & 0xFFF;
            if (raw == 0) continue;
            double celsius = raw * 0.125 - 305;
            if (celsius < 125) list.Add(celsius);
        }
        return list;
    }

    uint ReadSmn(uint address)
    {
        bool locked = false;
        try
        {
            try { locked = _pciLock.WaitOne(50); }
            catch (AbandonedMutexException) { locked = true; }
            var output = new ulong[1];
            int hr = _execute(_handle, "ioctl_read_smn", new ulong[] { address }, 1, output, 1, out _);
            if (hr < 0) throw new InvalidOperationException($"PawnIO read failed (0x{hr:X8})");
            return (uint)output[0];
        }
        finally
        {
            if (locked) _pciLock.ReleaseMutex();
        }
    }

    static (string vendor, int family, int model) CpuId()
    {
        // "AMD64 Family 26 Model 68 Stepping 0" (family 1Ah, model 44h = Ryzen 9000).
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        var vendor = key?.GetValue("VendorIdentifier") as string ?? "";
        var parts = (key?.GetValue("Identifier") as string ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int After(string word)
        {
            int i = Array.IndexOf(parts, word);
            return i >= 0 && i + 1 < parts.Length && int.TryParse(parts[i + 1], out var v) ? v : -1;
        }
        return (vendor, After("Family"), After("Model"));
    }

    static string? FindLibrary()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
        var folder = key?.GetValue("InstallLocation") as string
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO");
        var path = Path.Combine(folder, "PawnIOLib.dll");
        return File.Exists(path) ? path : null;
    }

    static byte[]? ReadModule()
    {
        using var stream = typeof(AmdTemp).Assembly.GetManifestResourceStream("AioScreen.AMDFamily17.bin");
        if (stream == null) return null;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    static T? Export<T>(IntPtr library, string name) where T : Delegate =>
        NativeLibrary.TryGetExport(library, name, out var fn) ? Marshal.GetDelegateForFunctionPointer<T>(fn) : null;

    public void Dispose()
    {
        _close(_handle);
        NativeLibrary.Free(_library);
        _pciLock.Dispose();
    }
}
