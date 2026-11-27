namespace AioScreen;

/// <summary>
/// Moves normal app windows that open on the AIO screen back to the main screen
/// (the AIO window is always on top there, so they would be hidden behind it).
/// Never activates the windows it moves, so it cannot steal focus.
/// </summary>
internal sealed class WindowRescuer
{
    readonly uint _myPid = (uint)Environment.ProcessId;
    readonly HashSet<IntPtr> _failed = new();
    readonly List<IntPtr> _found = new();
    readonly Native.EnumWindowsProc _callback;
    Rectangle _area;

    public WindowRescuer()
    {
        _callback = OnWindow;
    }

    public void Run(Rectangle aio, Rectangle target)
    {
        if (aio.IsEmpty || target.IsEmpty) return;
        _area = aio;
        _found.Clear();
        Native.EnumWindows(_callback, IntPtr.Zero);
        foreach (var h in _found) Move(h, target);
        if (_failed.Count > 200) _failed.Clear();
    }

    bool OnWindow(IntPtr h, IntPtr _)
    {
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
        Native.GetWindowThreadProcessId(h, out var pid);
        if (pid == _myPid) return true;
        if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return true; // dialogs follow their owner
        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return true;
        if (Native.GetWindowTextLength(h) == 0) return true;
        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
        if (!Native.GetWindowRect(h, out var r)) return true;
        var rc = r.ToRectangle();
        if (rc.Width < 50 || rc.Height < 50) return true;
        var center = new Point(rc.X + rc.Width / 2, rc.Y + rc.Height / 2);
        if (_area.Contains(center) && !_failed.Contains(h)) _found.Add(h);
        return true;
    }

    void Move(IntPtr h, Rectangle target)
    {
        if (Native.IsZoomed(h)) Native.ShowWindow(h, Native.SW_SHOWNOACTIVATE); // un-maximize without focusing it
        if (!Native.GetWindowRect(h, out var r)) return;
        var rc = r.ToRectangle();
        int w = Math.Min(rc.Width, target.Width);
        int hgt = Math.Min(rc.Height, target.Height);
        int x = target.X + (target.Width - w) / 2;
        int y = target.Y + (target.Height - hgt) / 2;
        string title = Native.WindowTitle(h);
        if (Native.SetWindowPos(h, IntPtr.Zero, x, y, w, hgt, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE))
        {
            Log.Write($"Moved a window off the AIO screen: \"{title}\"");
        }
        else
        {
            // Usually a window running as administrator; Windows does not let a normal app move it.
            _failed.Add(h);
            Log.Write($"Could not move \"{title}\" off the AIO screen (it may be running as administrator).");
        }
    }
}
