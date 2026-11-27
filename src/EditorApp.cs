using System.Diagnostics;

namespace AioScreen;

/// <summary>
/// The tray icon ("AioScreen.exe --tray"): a tiny process with only the icon and its menu.
/// The settings window is a separate process ("--edit") that ends completely when closed, so none of its memory
/// (sensor libraries, preview images) stays behind. The screen is a third process and keeps running either way.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    readonly NotifyIcon _tray;
    readonly Control _invoker = new();
    readonly RegisteredWaitHandle _exitWait;

    public TrayApp(EventWaitHandle exitEvent)
    {
        _invoker.CreateControl(); // lets the event callback run on this (UI) thread

        var menu = new ContextMenuStrip();
        menu.Items.Add("Settings…", null, (_, _) => Ipc.StartEditor());
        menu.Items.Add("Hide / show the screen", null, (_, _) => Ipc.Signal(Ipc.ScreenToggle));
        menu.Items.Add("Open log", null, (_, _) => OpenLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Stop the screen", null, (_, _) => Ipc.Signal(Ipc.ScreenExit));
        menu.Items.Add("Exit (the screen keeps running)", null, (_, _) => ExitThread());
        _tray = new NotifyIcon { Icon = Icons.App(), Text = "AIO Screen", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Ipc.StartEditor();

        // "--exit" (updates), or the tray icon was switched off in the settings.
        _exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => _invoker.BeginInvoke(ExitThread), null, Timeout.Infinite, true);
    }

    static void OpenLog()
    {
        try { Process.Start(new ProcessStartInfo(Log.FilePath) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write("Could not open the log: " + e.Message); }
    }

    protected override void ExitThreadCore()
    {
        _exitWait.Unregister(null);
        _tray.Visible = false;
        _tray.Dispose();
        _invoker.Dispose();
        var s = AppSettings.Load();
        if (s.CloseStopsScreen && s.ShowTrayIcon) Ipc.Signal(Ipc.ScreenExit); // "Exit" from the tray means the whole app
        base.ExitThreadCore();
    }
}

internal static class Icons
{
    /// <summary>The app icon, drawn in code (blue circle with a white arc).</summary>
    public static Icon App()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(Color.FromArgb(79, 195, 247));
            g.FillEllipse(fill, 1, 1, 30, 30);
            using var pen = new Pen(Color.White, 3.5f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            g.DrawArc(pen, 8, 8, 16, 16, 135, 200);
        }
        var handle = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(handle).Clone();
        Native.DestroyIcon(handle);
        return icon;
    }
}
