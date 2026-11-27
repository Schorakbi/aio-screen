using System.Runtime.InteropServices;

namespace AioScreen;

/// <summary>Finds the AIO screen among the monitors Windows knows about.</summary>
internal static class DisplayLocator
{
    /// <summary>
    /// Looks for the monitor whose ID contains <paramref name="match"/> (the P13 reports "AIC010E").
    /// Falls back to any non-primary 480x480 screen.
    /// </summary>
    public static Screen? Find(string match)
    {
        var screens = Screen.AllScreens;
        var device = DeviceNameForMonitor(match);
        if (device != null)
        {
            var byId = screens.FirstOrDefault(s => string.Equals(s.DeviceName, device, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
        }
        return screens.FirstOrDefault(s => !s.Primary && s.Bounds.Width == 480 && s.Bounds.Height == 480);
    }

    static string? DeviceNameForMonitor(string match)
    {
        if (string.IsNullOrWhiteSpace(match)) return null;
        int size = Marshal.SizeOf<Native.DISPLAY_DEVICE>();
        var adapter = new Native.DISPLAY_DEVICE { cb = size };
        for (uint i = 0; Native.EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            var monitor = new Native.DISPLAY_DEVICE { cb = size };
            for (uint j = 0; Native.EnumDisplayDevices(adapter.DeviceName, j, ref monitor, 0); j++)
            {
                if (monitor.DeviceID?.Contains(match, StringComparison.OrdinalIgnoreCase) == true) return adapter.DeviceName;
                monitor = new Native.DISPLAY_DEVICE { cb = size };
            }
            adapter = new Native.DISPLAY_DEVICE { cb = size };
        }
        return null;
    }
}
