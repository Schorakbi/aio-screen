using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace AioScreen.Sensors;

/// <summary>
/// A 96-byte shared memory block: the admin helper writes the CPU temperatures, the screen (not admin) reads them.
/// Ordinary users may only read it, so nothing can be sent back to the helper through it.
/// Layout: 0 magic, 4 status, 8 last update (UTC ticks), 16 Tctl, 24 CCD count, 32.. CCD temperatures (max 8).
/// </summary>
internal static class CpuTempShare
{
    public const string Name = @"Local\AioScreen.CpuTemp";
    public const string ExitEventName = @"Local\AioScreen.SensorsExit";
    const int Size = 96;
    const int Magic = 0x41494F54; // "AIOT"

    // SYSTEM and admins: full; signed-in users: read only. Medium label so the normal (non-admin) screen can open it.
    const string ShareSddl = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;AU)S:(ML;;NW;;;ME)";
    // Signed-in users may set the event (so "AioScreen.exe --exit" can stop the helper for updates), nothing more.
    const string EventSddl = "D:(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x00100002;;;AU)S:(ML;;NW;;;ME)";

    // ---- writer (helper, admin) -----------------------------------------------------------------

    public sealed class Writer : IDisposable
    {
        readonly IntPtr _mapping, _view;

        public Writer()
        {
            _mapping = WithSecurity(ShareSddl, (ref SECURITY_ATTRIBUTES sa) => CreateFileMapping(new IntPtr(-1), ref sa, 0x04 /*PAGE_READWRITE*/, 0, Size, Name));
            if (_mapping == IntPtr.Zero) throw new InvalidOperationException("Shared memory could not be created: " + Marshal.GetLastWin32Error());
            _view = MapViewOfFile(_mapping, 0x0002 /*FILE_MAP_WRITE*/, 0, 0, Size);
            if (_view == IntPtr.Zero) throw new InvalidOperationException("Shared memory could not be mapped: " + Marshal.GetLastWin32Error());
            Marshal.WriteInt32(_view, 0, Magic);
        }

        public void Write(AmdTemp.Status status, double? tctl, IReadOnlyList<double> ccds)
        {
            Marshal.WriteInt32(_view, 4, (int)status);
            Marshal.WriteInt64(_view, 16, BitConverter.DoubleToInt64Bits(tctl ?? double.NaN));
            int n = Math.Min(ccds.Count, 8);
            for (int i = 0; i < n; i++) Marshal.WriteInt64(_view, 32 + i * 8, BitConverter.DoubleToInt64Bits(ccds[i]));
            Marshal.WriteInt32(_view, 24, n);
            Marshal.WriteInt64(_view, 8, DateTime.UtcNow.Ticks); // last: marks the block as fresh
        }

        public void Dispose()
        {
            UnmapViewOfFile(_view);
            CloseHandle(_mapping);
        }
    }

    /// <summary>The helper's stop signal, settable by the signed-in user.</summary>
    public static EventWaitHandle CreateExitEvent()
    {
        var h = WithSecurity(EventSddl, (ref SECURITY_ATTRIBUTES sa) => CreateEvent(ref sa, false, false, ExitEventName));
        if (h == IntPtr.Zero) throw new InvalidOperationException("Stop signal could not be created: " + Marshal.GetLastWin32Error());
        return new EventWaitHandle(false, EventResetMode.AutoReset) { SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(h, true) };
    }

    // ---- reader (screen) ------------------------------------------------------------------------

    public sealed class Reader : IDisposable
    {
        MemoryMappedFile? _file;
        MemoryMappedViewAccessor? _view;
        long _nextTry;

        public double? Tctl { get; private set; }
        public double? CcdMax { get; private set; }
        public AmdTemp.Status? Status { get; private set; }

        /// <summary>Reads the latest values. Older than 5 s (helper stopped) counts as missing.</summary>
        public void Update()
        {
            Tctl = CcdMax = null;
            Status = null;
            if (_view == null)
            {
                if (Environment.TickCount64 < _nextTry) return;
                _nextTry = Environment.TickCount64 + 5000;
                try
                {
                    _file = MemoryMappedFile.OpenExisting(Name, MemoryMappedFileRights.Read);
                    _view = _file.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
                }
                catch
                {
                    Close();
                    return;
                }
            }
            if (_view.ReadInt32(0) != Magic) return;
            var age = DateTime.UtcNow - new DateTime(_view.ReadInt64(8), DateTimeKind.Utc);
            if (age > TimeSpan.FromSeconds(5) || age < TimeSpan.FromSeconds(-5))
            {
                Close(); // the helper may have restarted with a new block
                return;
            }
            Status = (AmdTemp.Status)_view.ReadInt32(4);
            double t = _view.ReadDouble(16);
            Tctl = double.IsNaN(t) ? null : t;
            int n = Math.Clamp(_view.ReadInt32(24), 0, 8);
            for (int i = 0; i < n; i++)
            {
                double c = _view.ReadDouble(32 + i * 8);
                if (CcdMax is not double m || c > m) CcdMax = c;
            }
        }

        void Close()
        {
            _view?.Dispose();
            _file?.Dispose();
            _view = null;
            _file = null;
        }

        public void Dispose() => Close();
    }

    // ---- native ---------------------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public int bInheritHandle; }

    delegate IntPtr Create(ref SECURITY_ATTRIBUTES sa);

    static IntPtr WithSecurity(string sddl, Create create)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var sd, IntPtr.Zero))
            throw new InvalidOperationException("Bad security descriptor: " + Marshal.GetLastWin32Error());
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
            return create(ref sa);
        }
        finally
        {
            LocalFree(sd);
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, int revision, out IntPtr sd, IntPtr size);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileMapping(IntPtr file, ref SECURITY_ATTRIBUTES sa, uint protect, uint maxHigh, uint maxLow, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offHigh, uint offLow, nuint bytes);
    [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(IntPtr view);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateEvent(ref SECURITY_ATTRIBUTES sa, bool manualReset, bool initialState, string name);
}
