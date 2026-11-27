namespace AioScreen;

/// <summary>Detects whether a fullscreen app (usually a game) is in front.</summary>
internal static class Fullscreen
{
    const int QUNS_RUNNING_D3D_FULL_SCREEN = 3; // exclusive fullscreen game
    const int QUNS_PRESENTATION_MODE = 4;
    const int GWL_STYLE = -16;
    const int WS_CAPTION = 0x00C00000;

    public static bool ForegroundIsFullscreen() => Check(out _);

    /// <summary>Same check, with the reason (used by the self-test and the log).</summary>
    public static bool Check(out string reason)
    {
        if (Native.SHQueryUserNotificationState(out int state) == 0 &&
            state is QUNS_RUNNING_D3D_FULL_SCREEN or QUNS_PRESENTATION_MODE)
        {
            reason = $"Windows reports exclusive fullscreen (state {state})";
            return true;
        }

        var fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == Native.GetDesktopWindow() || fg == Native.GetShellWindow())
        {
            reason = "desktop in front";
            return false;
        }
        var cls = Native.ClassName(fg);
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            reason = "desktop or taskbar in front";
            return false;
        }

        // Untitled windows covering the screen are Windows overlays (Alt+Tab, Start, snapping), not games.
        if (Native.GetWindowTextLength(fg) == 0)
        {
            reason = $"untitled overlay ({cls})";
            return false;
        }

        // A normal maximized window (with a title bar) is not a game, even if it happens to cover the screen.
        bool hasCaption = (Native.GetWindowLong(fg, GWL_STYLE) & WS_CAPTION) == WS_CAPTION;
        if (Native.IsZoomed(fg) && hasCaption)
        {
            reason = $"maximized window \"{Native.WindowTitle(fg)}\"";
            return false;
        }

        if (!Native.GetWindowRect(fg, out var wr))
        {
            reason = "no window rectangle";
            return false;
        }
        var mon = Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(mon, ref mi))
        {
            reason = "no monitor info";
            return false;
        }

        // Borderless-windowed games: the foreground window covers its whole monitor.
        var m = mi.rcMonitor;
        bool covers = wr.Left <= m.Left && wr.Top <= m.Top && wr.Right >= m.Right && wr.Bottom >= m.Bottom;
        reason = covers ? $"\"{Native.WindowTitle(fg)}\" covers its whole monitor" : $"normal window \"{Native.WindowTitle(fg)}\"";
        return covers;
    }
}
