using Microsoft.Win32;
using AioScreen.Sensors;

namespace AioScreen;

/// <summary>
/// The screen process ("AioScreen.exe --background"): the screen window, the cursor lock and the timers.
/// No icon, no menu, no settings window: those belong to the settings app (EditorApp).
/// </summary>
internal sealed class ScreenApp : ApplicationContext
{
    AppSettings _settings = AppSettings.Load();
    readonly SensorHub _hub = new();
    readonly ScreenForm _screen;
    readonly CursorGuard _guard = new();
    readonly WindowRescuer _rescuer = new();
    readonly System.Windows.Forms.Timer _locateTimer = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _watchTimer = new() { Interval = 500 };
    readonly RegisteredWaitHandle[] _waits;
    Rectangle _aio;
    bool _hidden;
    bool _wasFullscreen;
    int _fullscreenVotes;
    int _returnLogTicks;
    int _watchTicks;
    long _nextHelperStart;

    public ScreenApp(EventWaitHandle exitEvent, EventWaitHandle reloadEvent, EventWaitHandle toggleEvent)
    {
        if (!_hub.Gpu.Ok) Log.Write("NVIDIA values unavailable: " + _hub.Gpu.Error);
        if (!_hub.PdhOk) Log.Write("Windows performance counters unavailable.");

        _screen = new ScreenForm(_hub, _settings);
        _ = _screen.Handle; // create the window now, show it once the AIO screen is found

        _waits = new[]
        {
            // "AioScreen.exe --exit" or "Stop the screen" in the tray menu.
            OnEvent(exitEvent, () => { Log.Write("Exit requested"); ExitThread(); }, once: true),
            // The settings app saved new settings.
            OnEvent(reloadEvent, () => ApplySettings(AppSettings.Load())),
            // "Hide / show the screen" in the tray menu.
            OnEvent(toggleEvent, ToggleHidden),
        };

        _locateTimer.Tick += (_, _) => Locate();
        _watchTimer.Tick += (_, _) => Watch();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        Locate();
        _screen.Start();
        _locateTimer.Start();
        _watchTimer.Start();
    }

    RegisteredWaitHandle OnEvent(EventWaitHandle ev, Action action, bool once = false) =>
        ThreadPool.RegisterWaitForSingleObject(ev, (_, _) =>
        {
            var screen = _screen;
            if (screen is { IsHandleCreated: true }) screen.BeginInvoke(action);
        }, null, Timeout.Infinite, executeOnlyOnce: once);

    void Locate()
    {
        var screen = DisplayLocator.Find(_settings.DisplayMatch);
        var bounds = screen?.Bounds ?? Rectangle.Empty;
        var others = Screen.AllScreens.Where(s => s.Bounds != bounds).Select(s => s.Bounds).ToArray();
        _guard.SetLayout(bounds, others); // refreshed every time: other screens can move too
        if (bounds != _aio)
        {
            _aio = bounds;
            Log.Write(bounds.IsEmpty ? "AIO screen not found (unplugged or turned off?)" : $"AIO screen found: {screen!.DeviceName} {bounds}");
        }

        if (_aio.IsEmpty || _hidden) _screen.Hide();
        else _screen.PlaceOn(_aio);
    }

    void Watch()
    {
        // Change state only after two identical readings in a row (1 s), so a brief blip never flips the cursor lock.
        bool now = Fullscreen.Check(out var reason);
        if (now != _wasFullscreen)
        {
            if (++_fullscreenVotes >= 2)
            {
                _wasFullscreen = now;
                _fullscreenVotes = 0;
                Log.Write(now ? "Fullscreen app in front: " + reason : "No fullscreen app in front: " + reason);
            }
        }
        else
        {
            _fullscreenVotes = 0;
        }
        bool fullscreen = _wasFullscreen;
        _screen.SetGaming(fullscreen);

        bool guardOn = _settings.CursorGuard && !_aio.IsEmpty && !(_settings.PauseGuardInFullscreen && fullscreen);
        _guard.SetEnabled(guardOn);
        if (++_returnLogTicks % 120 == 0) // once a minute
        {
            int n = _guard.TakeReturnCount();
            if (n > 0) Log.Write($"Cursor put back off the AIO screen {n} time(s) in the last minute");
        }

        // CPU temperature helper wanted but silent (after an update, or killed): start it through its task, at most once a minute.
        if (_settings.CpuTempHelper && !_hub.CpuTempFresh && Environment.TickCount64 > _nextHelperStart)
        {
            _nextHelperStart = Environment.TickCount64 + 60_000;
            SensorsHelper.StartTask();
        }

        // Every ~1.5 s, never while a game is in front.
        if (_settings.RescueWindows && !fullscreen && !_aio.IsEmpty && ++_watchTicks % 3 == 0)
        {
            var main = Screen.PrimaryScreen;
            if (main != null) _rescuer.Run(_aio, main.WorkingArea);
        }
    }

    void ApplySettings(AppSettings s)
    {
        _settings = s;
        _screen.ApplySettings(s);
        Locate();
        Watch();
        Log.Write("Settings applied");
    }

    void ToggleHidden()
    {
        _hidden = !_hidden;
        Log.Write(_hidden ? "Screen hidden" : "Screen shown");
        Locate();
    }

    void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_screen.IsHandleCreated) _screen.BeginInvoke(Locate);
    }

    void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume && _screen.IsHandleCreated) _screen.BeginInvoke(Locate);
    }

    protected override void ExitThreadCore()
    {
        foreach (var w in _waits) w.Unregister(null);
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _locateTimer.Dispose();
        _watchTimer.Dispose();
        _guard.Dispose();
        _screen.Close();
        _screen.Dispose();
        _hub.Dispose();
        base.ExitThreadCore();
    }
}
