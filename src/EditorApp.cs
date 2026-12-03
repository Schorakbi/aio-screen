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
        var onOff = new ToolStripMenuItem("Turn the AIO screen off", null, (_, _) => ToggleScreen());
        menu.Items.Add(onOff);
        menu.Opening += (_, _) => onOff.Text = AppSettings.Load().ScreenOn ? "Turn the AIO screen off" : "Turn the AIO screen on";
        menu.Items.Add("Exit (the screen keeps running)", null, (_, _) => ExitThread());
        _tray = new NotifyIcon { Icon = Icons.App(small: true), Text = "AIO Screen", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Ipc.StartEditor();

        // "--exit" (updates), or the tray icon was switched off in the settings.
        _exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) => _invoker.BeginInvoke(ExitThread), null, Timeout.Infinite, true);
    }

    static void ToggleScreen()
    {
        var s = AppSettings.Load();
        s.ScreenOn = !s.ScreenOn;
        s.Save();
        Log.Write(s.ScreenOn ? "AIO screen switched on (tray)" : "AIO screen switched off (tray)");
        Ipc.ApplyScreenOn(s.ScreenOn);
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
    /// <summary>The app logo (assets\AioScreen.ico), at the size Windows uses for small icons (tray) or the full set (windows).</summary>
    public static Icon App(bool small = false)
    {
        using var stream = typeof(Icons).Assembly.GetManifestResourceStream("AioScreen.AppIcon.ico")!;
        return small ? new Icon(stream, SystemInformation.SmallIconSize) : new Icon(stream);
    }
}