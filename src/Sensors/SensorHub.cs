using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;

namespace AioScreen.Sensors;

/// <summary>One value ready to draw.</summary>
internal readonly record struct Reading(string Label, string Value, string Unit, double? Fraction, bool Available = true, bool LowIsBad = false);

/// <summary>Collects every value the screen can show. No driver or admin rights here: the CPU temperature comes from the helper.</summary>
internal sealed class SensorHub : IDisposable
{
    readonly Pdh _pdh = new();
    readonly IntPtr _cpuUtil, _cpuPerf, _cpuBase, _diskRead, _diskWrite;
    public readonly Nvml Gpu = new();
    readonly CpuTempShare.Reader _cpuTemp = new();
    readonly UpsShare _ups = new();
    public AmdTemp.Status? CpuTempStatus => _cpuTemp.Status;
    public bool CpuTempFresh => _cpuTemp.Status != null;

    long _rx, _tx, _netStamp;
    NetworkInterface[]? _nics;   // physical adapters, refreshed every 30 s or when Windows reports a network change
    long _nicsAt;

    /// <summary>
    /// False when no network value is on screen: listing the adapters is the costliest sensor read (~5 ms), so it is skipped.
    /// </summary>
    public bool WantNetwork { get; set; } = true;

    public bool PdhOk => _pdh.Ok;
    public double? CpuPct { get; private set; }
    public double? CpuMhz { get; private set; }
    public double? DiskReadBps { get; private set; }
    public double? DiskWriteBps { get; private set; }
    public double RamUsedGb { get; private set; }
    public double RamTotalGb { get; private set; }
    public double RamPct { get; private set; }
    public double NetDownBps { get; private set; }
    public double NetUpBps { get; private set; }

    static readonly string[] VirtualAdapterWords =
        { "wintun", "warp", "cloudflare", "hyper-v", "vethernet", "virtual", "wsl", "bluetooth", "loopback", "vpn", "tap-" };

    public SensorHub()
    {
        // "% Processor Utility" is what Task Manager shows for CPU usage.
        _cpuUtil = _pdh.Add(@"\Processor Information(_Total)\% Processor Utility");
        _cpuPerf = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
        _cpuBase = _pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
        _diskRead = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = _pdh.Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _pdh.Collect();
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        ReadNetwork();
    }

    void OnNetworkChanged(object? sender, EventArgs e) => Interlocked.Exchange(ref _nicsAt, 0);

    public void Update()
    {
        _pdh.Collect();
        var util = _pdh.Read(_cpuUtil);
        CpuPct = util is double u ? Math.Clamp(u, 0, 100) : null;
        var perf = _pdh.Read(_cpuPerf);
        var baseMhz = _pdh.Read(_cpuBase);
        CpuMhz = perf is double p && baseMhz is double b && b > 0 ? b * p / 100.0 : null;
        DiskReadBps = _pdh.Read(_diskRead);
        DiskWriteBps = _pdh.Read(_diskWrite);

        var mem = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref mem))
        {
            RamTotalGb = mem.ullTotalPhys / 1073741824.0;
            RamUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0;
            RamPct = RamTotalGb > 0 ? RamUsedGb / RamTotalGb * 100 : 0;
        }

        ReadNetwork();
        Gpu.Update();
        _cpuTemp.Update();
        _ups.Update();
    }

    void ReadNetwork()
    {
        if (!WantNetwork)
        {
            _netStamp = 0; // the next reading starts fresh instead of averaging over the pause
            return;
        }
        long rx = 0, tx = 0;
        try
        {
            if (_nics == null || Environment.TickCount64 - Interlocked.Read(ref _nicsAt) > 30_000)
            {
                _nics = NetworkInterface.GetAllNetworkInterfaces().Where(IsPhysical).ToArray();
                _nicsAt = Environment.TickCount64;
            }
            foreach (var n in _nics)
            {
                var st = n.GetIPStatistics();
                rx += st.BytesReceived;
                tx += st.BytesSent;
            }
        }
        catch
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        if (_netStamp != 0)
        {
            double dt = (now - _netStamp) / (double)Stopwatch.Frequency;
            if (dt > 0)
            {
                NetDownBps = Math.Max(0, (rx - _rx) / dt);
                NetUpBps = Math.Max(0, (tx - _tx) / dt);
            }
        }
        _rx = rx;
        _tx = tx;
        _netStamp = now;
    }

    // Count only real Wi-Fi/Ethernet adapters. VPN tunnels (Cloudflare WARP) carry the same traffic and would double it.
    static bool IsPhysical(NetworkInterface n)
    {
        if (n.OperationalStatus != OperationalStatus.Up) return false;
        if (n.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) return false;
        var text = (n.Description + " " + n.Name).ToLowerInvariant();
        if (VirtualAdapterWords.Any(text.Contains)) return false;
        return n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT;
    }

    public Reading Get(string id, AppSettings s)
    {
        var now = DateTime.Now;
        switch (id)
        {
            case "Clock":
                return s.Clock24h
                    ? new Reading("Time", now.ToString("HH:mm", CultureInfo.InvariantCulture), "", null)
                    : new Reading("Time", now.ToString("h:mm", CultureInfo.InvariantCulture), now.ToString("tt", CultureInfo.InvariantCulture), null);
            case "Date":
                return new Reading("Date", now.ToString("ddd d MMM", CultureInfo.InvariantCulture), "", null);
            case "CpuUsage":
                return Percent("CPU", CpuPct);
            case "CpuTemp":
                return _cpuTemp.Tctl is double tc ? Temperature("CPU temp", tc, s) : Missing("CPU temp");
            case "CpuCcd":
                return _cpuTemp.CcdMax is double cc ? Temperature("CPU chiplet", cc, s) : Missing("CPU chiplet");
            case "CpuClock":
                return CpuMhz is double mhz ? new Reading("CPU clock", (mhz / 1000).ToString("0.00", CultureInfo.InvariantCulture), "GHz", null) : Missing("CPU clock");
            case "Ram":
                return new Reading("RAM", RamUsedGb.ToString("0.0", CultureInfo.InvariantCulture), $"/ {RamTotalGb:0} GB", RamPct / 100);
            case "GpuTemp":
                return Gpu.TempC is uint t ? Temperature("GPU temp", t, s) : Missing("GPU temp");
            case "GpuUsage":
                return Percent("GPU", Gpu.UtilPct);
            case "GpuClock":
                return Gpu.ClockMhz is uint c ? new Reading("GPU clock", c.ToString(CultureInfo.InvariantCulture), "MHz", null) : Missing("GPU clock");
            case "GpuVram":
                return Gpu.MemUsed is ulong used && Gpu.MemTotal is ulong total && total > 0
                    ? new Reading("VRAM", (used / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture), $"/ {total / 1073741824.0:0} GB", (double)used / total)
                    : Missing("VRAM");
            case "GpuPower":
                return Gpu.PowerW is double w ? new Reading("GPU power", w.ToString("0", CultureInfo.InvariantCulture), "W", null) : Missing("GPU power");
            case "GpuFan":
                return Gpu.FanPct is uint f ? new Reading("GPU fan", f.ToString(CultureInfo.InvariantCulture), "%", f / 100.0) : Missing("GPU fan");
            case "NetDown":
                return Bits("Download", NetDownBps);
            case "NetUp":
                return Bits("Upload", NetUpBps);
            case "DiskRead":
                return DiskReadBps is double dr ? Bytes("Disk read", dr) : Missing("Disk read");
            case "UpsStatus":
                return !_ups.Connected ? Missing("UPS")
                    : new Reading("UPS", _ups.OnBattery ? "Battery" : _ups.Problem ? "Check" : "Mains", "", _ups.Capacity / 100, LowIsBad: true);
            case "UpsLoad":
                return _ups.Load is double l ? Percent("UPS load", l) : Missing("UPS load");
            case "UpsBattery":
                return _ups.Capacity is double c2
                    ? new Reading("UPS battery", c2.ToString("0", CultureInfo.InvariantCulture), "%", c2 / 100, LowIsBad: true)
                    : Missing("UPS battery");
            case "UpsRuntime":
                return _ups.Runtime is double rt ? new Reading("UPS runtime", rt.ToString("0", CultureInfo.InvariantCulture), "min", null) : Missing("UPS runtime");
            case "UpsInput":
                return _ups.InputV is double iv ? new Reading("Wall power", iv.ToString("0", CultureInfo.InvariantCulture), "V", null) : Missing("Wall power");
            case "DiskWrite":
                return DiskWriteBps is double dw ? Bytes("Disk write", dw) : Missing("Disk write");
            default:
                return Missing(id);
        }
    }

    static Reading Missing(string label) => new(label, "—", "", null, false);

    static Reading Percent(string label, double? pct) =>
        pct is double p ? new Reading(label, p.ToString("0", CultureInfo.InvariantCulture), "%", p / 100) : Missing(label);

    static Reading Temperature(string label, double celsius, AppSettings s)
    {
        double shown = s.Fahrenheit ? celsius * 9 / 5 + 32 : celsius;
        return new Reading(label, shown.ToString("0", CultureInfo.InvariantCulture), s.Fahrenheit ? "°F" : "°C", Math.Clamp(celsius / 100.0, 0, 1));
    }

    static Reading Bits(string label, double bytesPerSec)
    {
        double bits = bytesPerSec * 8;
        return bits < 1_000_000
            ? new Reading(label, (bits / 1000).ToString("0", CultureInfo.InvariantCulture), "kb/s", null)
            : new Reading(label, (bits / 1_000_000).ToString(bits < 100_000_000 ? "0.0" : "0", CultureInfo.InvariantCulture), "Mb/s", null);
    }

    static Reading Bytes(string label, double bytesPerSec)
    {
        if (bytesPerSec < 1_000_000) return new Reading(label, (bytesPerSec / 1000).ToString("0", CultureInfo.InvariantCulture), "KB/s", null);
        if (bytesPerSec < 1_000_000_000) return new Reading(label, (bytesPerSec / 1_000_000).ToString("0.0", CultureInfo.InvariantCulture), "MB/s", null);
        return new Reading(label, (bytesPerSec / 1_000_000_000).ToString("0.00", CultureInfo.InvariantCulture), "GB/s", null);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _pdh.Dispose();
        Gpu.Dispose();
        _cpuTemp.Dispose();
        _ups.Dispose();
    }
}
