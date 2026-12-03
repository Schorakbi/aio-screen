using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AioScreen;

/// <summary>
/// The P13's small USB control channel (HID, interface 1 of USB 33C3:0E02), opened in shared mode with the normal
/// Windows HID driver. After a power cut the panel shows its own looping MSI logo until the PC sends
/// "extendedDisplay on"; MSI Center sent it at every start and "off" at shutdown (the logo then shows while the PC is off).
///
/// Only these commands can be built here: conn (read status), extendedDisplay and realtimeDisplay (on/off), and
/// brightness, clamped to 5-100 % (the device remembers it, and 0 would switch the backlight off for good).
/// The device also understands firmware upgrade, file transfer to its flash and reboot: those are deliberately
/// not expressible in this code.
///
/// Protocol as documented by github.com/stel-b/p13-lightweight-aio-display (MIT) and github.com/PolybiusPro/MSI-P13-Control:
/// 1025-byte output report, report ID 0, then 5A | len (u16 BE) | message | checksum | 5A, with 5A/5B escaped as 5B 01/5B 02.
/// </summary>
internal static class AioHid
{
    public enum Command { Conn, ExtendedDisplayOn, ExtendedDisplayOff, RealtimeDisplayOn }

    const int ReportLength = 1025;
    const byte Flag = 0x5A, Escape = 0x5B;

    static string Message(Command c) => c switch
    {
        Command.Conn => "POST conn 1\r\nSeqNumber=100\r\nContentType=json",
        Command.ExtendedDisplayOn => Post("extendedDisplay", 110, "{\"enable\":true}"),
        Command.ExtendedDisplayOff => Post("extendedDisplay", 110, "{\"enable\":false}"),
        Command.RealtimeDisplayOn => Post("realtimeDisplay", 112, "{\"enable\":true}"),
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };

    static string Post(string name, int seq, string body) =>
        $"POST {name} 1\r\nSeqNumber={seq}\r\nContentType=json\r\nContentLength={body.Length}\r\n\r\n{body}";

    /// <summary>5A | escape(len, message, checksum) | 5A.</summary>
    public static byte[] Frame(string message)
    {
        var m = Encoding.ASCII.GetBytes(message);
        int len = m.Length + 5;
        var inner = new List<byte>(m.Length + 3) { (byte)(len >> 8), (byte)len };
        inner.AddRange(m);
        byte sum = 0;
        foreach (var b in inner) sum += b;
        inner.Add(sum);
        var frame = new List<byte>(inner.Count + 8) { Flag };
        foreach (var b in inner)
        {
            if (b == Flag) { frame.Add(Escape); frame.Add(0x01); }
            else if (b == Escape) { frame.Add(Escape); frame.Add(0x02); }
            else frame.Add(b);
        }
        frame.Add(Flag);
        return frame.ToArray();
    }

    /// <summary>The text inside a received frame, or null.</summary>
    static string? Unframe(byte[] report, int count)
    {
        int start = Array.IndexOf(report, Flag, 1, Math.Max(0, count - 1)); // byte 0 is the report ID
        if (start < 0) return null;
        var inner = new List<byte>();
        for (int i = start + 1; i < count; i++)
        {
            byte b = report[i];
            if (b == Flag) break;
            if (b == Escape && i + 1 < count) { inner.Add(report[++i] == 0x01 ? Flag : Escape); continue; }
            inner.Add(b);
        }
        if (inner.Count < 3) return null;
        return Encoding.ASCII.GetString(inner.ToArray(), 2, inner.Count - 3); // drop length (2) and checksum (1)
    }

    public const int MinBrightness = 5;

    /// <summary>Sets the panel backlight, clamped to 5-100 %.</summary>
    public static string SetBrightness(int percent)
    {
        int v = Math.Clamp(percent, MinBrightness, 100);
        return SendMessages(new[] { ($"Brightness {v}%", Post("brightness", 100, "{\"value\":" + v + "}")) });
    }

    /// <summary>Sends the commands in order. Returns a short report of what happened (for the log).</summary>
    public static string Send(params Command[] commands) =>
        SendMessages(commands.Select(c => (c.ToString(), Message(c))), commands);

    static string SendMessages(IEnumerable<(string label, string message)> messages, Command[]? commands = null)
    {
        string? path = FindPath();
        if (path == null) return "AIO control channel not found";
        using var handle = CreateFile(path, 0xC0000000 /*GENERIC_READ|WRITE*/, 3 /*share read+write*/, IntPtr.Zero, 3 /*OPEN_EXISTING*/, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero);
        if (handle.IsInvalid) return $"AIO control channel could not be opened (error {Marshal.GetLastWin32Error()})";
        if (!LooksLikeP13(handle)) return "AIO control channel: unexpected report size, nothing sent";

        using var stream = new FileStream(handle, FileAccess.ReadWrite, ReportLength, isAsync: true);
        var log = new StringBuilder();
        int index = 0;
        foreach (var (label, message) in messages)
        {
            Command? c = commands != null && index < commands.Length ? commands[index] : null;
            index++;
            HidD_FlushQueue(handle);
            string? answer = null;
            for (int attempt = 0; attempt < 2 && answer == null; attempt++)
            {
                var report = new byte[ReportLength];
                var frame = Frame(message);
                Array.Copy(frame, 0, report, 1, frame.Length);
                if (!WithTimeout(stream.WriteAsync(report, 0, report.Length), 1000))
                {
                    log.Append($"{label}: write timed out; ");
                    break;
                }
                answer = ReadAnswer(stream, 1000);
            }
            log.Append($"{label}: {Summarize(c, answer)}; ");
        }
        return log.ToString().TrimEnd(' ', ';');
    }

    /// <summary>The status line, plus only the display state for "conn" (its answer also carries the serial number).</summary>
    static string Summarize(Command? c, string? answer)
    {
        if (answer == null) return "no answer";
        string status = answer.Split("\r\n")[0].Trim();
        if (c != Command.Conn) return status;
        var ext = System.Text.RegularExpressions.Regex.Match(answer, "\"extendedDisplay\":(\\d+)");
        var fw = System.Text.RegularExpressions.Regex.Match(answer, "\"firmware\":\"([^\"]*)\"");
        return $"{status}, extendedDisplay was {(ext.Success ? ext.Groups[1].Value : "?")}" + (fw.Success ? $", firmware {fw.Groups[1].Value}" : "");
    }

    static string? ReadAnswer(FileStream stream, int timeoutMs)
    {
        var buf = new byte[ReportLength];
        var read = stream.ReadAsync(buf, 0, buf.Length);
        if (!WithTimeout(read, timeoutMs)) return null; // the pending read is cancelled when the handle closes
        return Unframe(buf, read.Result);
    }

    static bool WithTimeout(Task t, int ms)
    {
        try { return t.Wait(ms); }
        catch { return false; }
    }

    static bool LooksLikeP13(SafeFileHandle h)
    {
        if (!HidD_GetPreparsedData(h, out var data)) return false;
        try
        {
            if (HidP_GetCaps(data, out var caps) != 0x110000 /*HIDP_STATUS_SUCCESS*/) return false;
            return caps.InputReportByteLength == ReportLength && caps.OutputReportByteLength == ReportLength;
        }
        finally
        {
            HidD_FreePreparsedData(data);
        }
    }

    static string? FindPath()
    {
        var guid = new Guid("4d1e55b2-f16f-11cf-88cb-001111000030"); // GUID_DEVINTERFACE_HID
        if (CM_Get_Device_Interface_List_SizeW(out int size, ref guid, null, 0) != 0 || size <= 1) return null;
        var buffer = new char[size];
        if (CM_Get_Device_Interface_ListW(ref guid, null, buffer, size, 0) != 0) return null;
        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(p => p.ToUpperInvariant().Contains("#VID_33C3&PID_0E02&MI_01#"));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out HIDP_CAPS caps);
    [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle h);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out int size, ref Guid guid, string? deviceId, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? deviceId, char[] buffer, int size, int flags);
}
