using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AioScreen.Sensors;

/// <summary>
/// NVIDIA GPU values through NVML (nvml.dll), NVIDIA's official monitoring library that ships with the driver.
/// No extra driver or admin rights needed.
/// </summary>
internal sealed class Nvml : IDisposable
{
    static Nvml()
    {
        NativeLibrary.SetDllImportResolver(typeof(Nvml).Assembly, Resolve);
    }

    static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!name.StartsWith("nvml", StringComparison.OrdinalIgnoreCase)) return IntPtr.Zero;
        string[] candidates =
        {
            Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll",
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path) && NativeLibrary.TryLoad(path, out var handle)) return handle;
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlShutdown();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll", CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization util);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory mem);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);

    const int NVML_SUCCESS = 0;
    const int NVML_TEMPERATURE_GPU = 0;
    const int NVML_CLOCK_GRAPHICS = 0;

    IntPtr _device;
    public bool Ok { get; private set; }
    public string? Error { get; private set; }
    public string? Name { get; private set; }

    public uint? TempC { get; private set; }
    public uint? UtilPct { get; private set; }
    public uint? ClockMhz { get; private set; }
    public uint? FanPct { get; private set; }
    public double? PowerW { get; private set; }
    public ulong? MemUsed { get; private set; }
    public ulong? MemTotal { get; private set; }

    public Nvml()
    {
        try
        {
            int r = nvmlInit_v2();
            if (r != NVML_SUCCESS) { Error = $"nvmlInit returned {r}"; return; }
            r = nvmlDeviceGetHandleByIndex_v2(0, out _device);
            if (r != NVML_SUCCESS) { Error = $"no NVIDIA GPU ({r})"; nvmlShutdown(); return; }
            var sb = new StringBuilder(96);
            if (nvmlDeviceGetName(_device, sb, (uint)sb.Capacity) == NVML_SUCCESS) Name = sb.ToString();
            Ok = true;
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
    }

    public void Update()
    {
        if (!Ok) return;
        try
        {
            TempC = nvmlDeviceGetTemperature(_device, NVML_TEMPERATURE_GPU, out var t) == NVML_SUCCESS ? t : null;
            UtilPct = nvmlDeviceGetUtilizationRates(_device, out var u) == NVML_SUCCESS ? u.Gpu : null;
            ClockMhz = nvmlDeviceGetClockInfo(_device, NVML_CLOCK_GRAPHICS, out var c) == NVML_SUCCESS ? c : null;
            FanPct = nvmlDeviceGetFanSpeed(_device, out var f) == NVML_SUCCESS ? f : null;
            PowerW = nvmlDeviceGetPowerUsage(_device, out var p) == NVML_SUCCESS ? p / 1000.0 : null;
            if (nvmlDeviceGetMemoryInfo(_device, out var m) == NVML_SUCCESS)
            {
                MemUsed = m.Used;
                MemTotal = m.Total;
            }
            else
            {
                MemUsed = MemTotal = null;
            }
        }
        catch (Exception e)
        {
            Error = e.Message;
            Ok = false;
        }
    }

    public void Dispose()
    {
        if (!Ok) return;
        try { nvmlShutdown(); } catch { /* ignore */ }
        Ok = false;
    }
}
