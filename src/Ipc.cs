using System.Diagnostics;

namespace AioScreen;

/// <summary>
/// The screen and the settings window are two separate processes of the same exe:
///   AioScreen.exe --background   the screen only (sensors, drawing, cursor lock); started with Windows
///   AioScreen.exe --tray         the tray icon only (started with Windows when the icon is on; starts the screen if needed)
///   AioScreen.exe [--edit]       the settings window; ends when closed; starts the screen and tray icon if needed
///   AioScreen.exe --sensors      the CPU temperature helper (admin, scheduled task)
/// They talk through named events only.
/// </summary>
internal static class Ipc
{
    public const string ScreenExit = @"Local\AioScreen.Exit";
    public const string ScreenReload = @"Local\AioScreen.Reload";
    public const string ScreenToggle = @"Local\AioScreen.ToggleHidden";
    public const string EditorExit = @"Local\AioScreen.EditorExit";
    public const string EditorShow = @"Local\AioScreen.EditorShow";
    public const string TrayExit = @"Local\AioScreen.TrayExit";

    public static bool TrayRunning
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(TrayExit, out var ev)) return false;
            ev.Dispose();
            return true;
        }
    }

    public static void StartTray() => Start("--tray");

    /// <summary>Sets a named event. False if nobody is listening (that process is not running).</summary>
    public static bool Signal(string name)
    {
        if (!EventWaitHandle.TryOpenExisting(name, out var ev)) return false;
        using (ev) ev.Set();
        return true;
    }

    public static bool ScreenRunning
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(ScreenExit, out var ev)) return false;
            ev.Dispose();
            return true;
        }
    }

    public static void StartScreen() => Start("--background");

    /// <summary>Applies the On/Off switch: starts or reloads the screen when on, stops the screen and the CPU temperature helper when off.</summary>
    public static void ApplyScreenOn(bool on)
    {
        if (on)
        {
            if (!Signal(ScreenReload)) StartScreen();
        }
        else
        {
            Signal(ScreenExit);
            Signal(Sensors.CpuTempShare.ExitEventName);
        }
    }
    public static void StartEditor() => Start("--edit");

    static void Start(string arg)
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arg) { UseShellExecute = false }); }
        catch (Exception e) { Log.Write($"Could not start AioScreen {arg}: {e.Message}"); }
    }
}
