using System.Diagnostics;
using System.Globalization;

namespace AioScreen;

internal static class Program
{
    static Mutex? _mutex;
    static int _crashing;

    [STAThread]
    static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        // "AioScreen.exe --exit": ask the running screen and settings window to close cleanly (used for updates).
        if (args.Contains("--exit"))
        {
            Ipc.Signal(Ipc.EditorExit);
            Ipc.Signal(Ipc.TrayExit);
            Ipc.Signal(Ipc.ScreenExit);
            Ipc.Signal(Sensors.CpuTempShare.ExitEventName);
            return 0;
        }

        int vt = Array.IndexOf(args, "--videotest");
        if (vt >= 0 && vt + 2 < args.Length) return SelfTest.VideoTest(args[vt + 1], args[vt + 2]);

        // Long-running modes: the GC sizes its young generation from the CPU cache (128 MB on X3D chips) and would let
        // garbage pile up for many minutes. A 4 MB young generation keeps memory flat (measured with --memtest).
        // It can only be set through the environment (the runtimeconfig setting is ignored), so restart once with it.
        if ((args.Contains("--background") || args.Contains("--tray") || args.Contains("--sensors"))
            && Environment.GetEnvironmentVariable("DOTNET_GCgen0size") == null)
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["DOTNET_GCgen0size"] = "0x400000";
            try
            {
                Process.Start(psi);
                return 0;
            }
            catch (Exception e)
            {
                Log.Write("Restart with the small GC setting failed, running as is: " + e.Message);
            }
        }

        if (args.Contains("--sensors")) return SensorsHelper.Run();
        if (args.Contains("--install-sensors")) return SensorsHelper.Install();
        if (args.Contains("--remove-sensors")) return SensorsHelper.Remove();

        if (args.Contains("--framebench")) return SelfTest.FrameBench();
        if (args.Contains("--uninstall")) return Installer.Uninstall();
        if (args.Contains("--install")) return Installer.Install(openSettings: false, fresh: false) ? 0 : 1;
        int ss = Array.IndexOf(args, "--set-startup");
        if (ss >= 0 && ss + 1 < args.Length)
        {
            Startup.Set(args[ss + 1] == "on", AppSettings.Load().ShowTrayIcon);
            return 0;
        }
        if (args.Contains("--aio-wake")) return SelfTest.AioWake(send: args.Contains("send"));

        int mt = Array.IndexOf(args, "--memtest");
        if (mt >= 0 && mt + 1 < args.Length) return SelfTest.MemTest(int.Parse(args[mt + 1]));

        int ui = Array.IndexOf(args, "--uitest");
        if (ui >= 0 && ui + 1 < args.Length) return SelfTest.UiTest(args[ui + 1]);

        int st = Array.IndexOf(args, "--selftest");
        if (st >= 0)
        {
            string folder = st + 1 < args.Length ? args[st + 1] : Path.Combine(AppContext.BaseDirectory, "selftest");
            return SelfTest.Run(folder);
        }

        if (args.Contains("--background") || args.Contains("--restarted")) return RunScreen(args);
        if (args.Contains("--tray")) return RunTray();
        if (!args.Contains("--edit") && Installer.Offer()) return 0;
        return RunEditor();
    }

    static void CatchUiErrors(string what)
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Log.Write(what + " error: " + e.Exception);
            MessageBox.Show($"Something went wrong in the {what.ToLowerInvariant()}:\n" + e.Exception.Message, "AIO Screen", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
    }

    // ---- the tray icon (tiny process of its own) --------------------------------------------------

    static int RunTray()
    {
        using var mutex = new Mutex(true, @"Local\AioScreen.Tray", out bool owned);
        if (!owned) return 0;
        var s = AppSettings.Load();
        if (s.ScreenOn && !Ipc.ScreenRunning) Ipc.StartScreen();
        Startup.Upgrade(s.ShowTrayIcon);
        if (!s.ShowTrayIcon) return 0; // started with Windows while the icon is switched off: the screen is all that's needed

        CatchUiErrors("Tray icon");
        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.TrayExit);
        Application.Run(new TrayApp(exitEvent));
        return 0;
    }

    // ---- the settings window (its own process, gone from memory once closed) ---------------------

    static int RunEditor()
    {
        using var mutex = new Mutex(true, @"Local\AioScreen.Editor", out bool owned);
        if (!owned)
        {
            Ipc.Signal(Ipc.EditorShow); // already open: bring it to the front
            return 0;
        }
        var settings = AppSettings.Load();
        if (settings.ScreenOn && !Ipc.ScreenRunning) Ipc.StartScreen();
        if (settings.ShowTrayIcon && !Ipc.TrayRunning) Ipc.StartTray();
        Startup.Upgrade(settings.ShowTrayIcon);

        CatchUiErrors("Settings window");
        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.EditorExit);
        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.EditorShow);
        var form = new SettingsForm(settings, applied =>
        {
            // Settings are saved by then: the screen reloads them (or is started if it was stopped), the tray icon follows.
            Ipc.ApplyScreenOn(applied.ScreenOn);
            if (applied.ShowTrayIcon) { if (!Ipc.TrayRunning) Ipc.StartTray(); }
            else Ipc.Signal(Ipc.TrayExit);
        });
        var exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, (_, _) =>
        {
            if (form.IsHandleCreated) form.BeginInvoke(form.Close);
        }, null, Timeout.Infinite, executeOnlyOnce: true);
        var showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) =>
        {
            if (!form.IsHandleCreated) return;
            form.BeginInvoke(() =>
            {
                if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
                form.Activate();
            });
        }, null, Timeout.Infinite, executeOnlyOnce: false);

        Application.Run(form);
        exitWait.Unregister(null);
        showWait.Unregister(null);

        // Without a tray icon, closing this window is leaving the app.
        var now = AppSettings.Load();
        if (!now.ShowTrayIcon && now.CloseStopsScreen) Ipc.Signal(Ipc.ScreenExit);
        return 0;
    }

    // ---- the screen (always running, no window of its own) ---------------------------------------

    static int RunScreen(string[] args)
    {
        // Switched off: the AIO is a normal Windows screen. Only make sure the panel shows the PC, not its MSI logo.
        if (!AppSettings.Load().ScreenOn)
        {
            try { Log.Write("AIO screen is switched off, panel set to show Windows: " + AioHid.Send(AioHid.Command.ExtendedDisplayOn) + "; " + AioHid.SetBrightness(AppSettings.Load().TargetBrightness(DateTime.Now))); }
            catch (Exception e) { Log.Write("AIO panel could not be switched to the PC display: " + e.Message); }
            return 0;
        }

        // One copy at a time. After a crash the new copy waits for the old one to exit.
        _mutex = new Mutex(true, @"Local\AioScreen.SingleInstance", out bool owned);
        if (!owned)
        {
            if (!args.Contains("--restarted")) return 0;
            try { owned = _mutex.WaitOne(TimeSpan.FromSeconds(10)); }
            catch (AbandonedMutexException) { owned = true; }
            if (!owned) return 0;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);

        Log.Write("Started" + (args.Contains("--restarted") ? " again after a crash" : ""));
        using var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.ScreenExit);
        using var reloadEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.ScreenReload);
        using var toggleEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Ipc.ScreenToggle);
        Application.Run(new ScreenApp(exitEvent, reloadEvent, toggleEvent));
        Log.Write("Exited");
        try { _mutex.ReleaseMutex(); } catch { /* already released */ }
        return 0;
    }

    // Log the error and start a fresh copy, at most 3 times in 10 minutes so a broken setup cannot loop forever.
    static void Crash(Exception? ex)
    {
        if (Interlocked.Exchange(ref _crashing, 1) == 1) return;
        Log.Write("CRASH: " + ex);
        try
        {
            if (MayRestart())
            {
                try { _mutex?.ReleaseMutex(); } catch { /* not owned by this thread */ }
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--restarted") { UseShellExecute = false });
            }
            else
            {
                Log.Write("Crashed 3 times in 10 minutes; not restarting.");
            }
        }
        catch (Exception e)
        {
            Log.Write("Restart failed: " + e.Message);
        }
        Environment.Exit(1);
    }

    static bool MayRestart()
    {
        var file = Path.Combine(Log.Folder, "restarts.txt");
        var now = DateTime.UtcNow;
        var recent = (File.Exists(file) ? File.ReadAllLines(file) : Array.Empty<string>())
            .Select(l => DateTime.TryParse(l, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTime.MinValue)
            .Where(d => now - d < TimeSpan.FromMinutes(10))
            .ToList();
        if (recent.Count >= 3) return false;
        recent.Add(now);
        Directory.CreateDirectory(Log.Folder);
        File.WriteAllLines(file, recent.Select(d => d.ToString("o", CultureInfo.InvariantCulture)));
        return true;
    }
}
