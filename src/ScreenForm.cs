using System.Diagnostics;
using System.Drawing.Imaging;
using AioScreen.Sensors;
using AioScreen.Video;

namespace AioScreen;

/// <summary>
/// The borderless 480x480 window shown on the AIO screen.
/// It never takes keyboard focus, never shows in the taskbar or Alt+Tab, and stays on top of that screen.
///
/// Drawing cost is kept low: values are redrawn once per refresh; when the background moves, the values are
/// drawn once into a cached layer and only the background is redrawn each frame. Animation timers run only
/// while something moves, and everything freezes while a fullscreen game is in front (optional).
/// </summary>
internal sealed class ScreenForm : Form
{
    const int TransitionMs = 600;
    static readonly TransitionKind[] RandomTransitions =
        { TransitionKind.Slide, TransitionKind.SlideUp, TransitionKind.Fade, TransitionKind.Zoom, TransitionKind.Flip, TransitionKind.Circle, TransitionKind.Spin };
    static readonly string[] VideoExtensions = { ".mp4", ".m4v", ".mov", ".wmv", ".avi", ".mkv", ".webm" };

    readonly SensorHub _hub;
    readonly Renderer _renderer = new();
    readonly System.Windows.Forms.Timer _timer = new();                    // sensor refresh
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 16 };   // transitions and gliding gauges
    readonly System.Windows.Forms.Timer _carousel = new();                 // next carousel page
    readonly System.Windows.Forms.Timer _frames = new();                   // animated background
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Random _random = new();
    readonly LoadedImage _backgroundImage = new();
    readonly LoadedImage _mediaImage = new();
    readonly Dictionary<string, LoadedImage> _boxImages = new(StringComparer.OrdinalIgnoreCase);
    AppSettings _settings;
    VideoPlayer? _video;

    bool _gaming;
    double _frozenTime;

    int _page;
    Bitmap? _fromPage, _toPage;
    long _transitionStart;
    bool _inTransition;
    TransitionKind _currentTransition;

    Bitmap? _layer;
    bool _layerDirty = true;

    GpuScreen? _gpu;          // graphics card drawing (Deep space), null when the CPU draws
    bool _gpuFailed;          // it failed once: the CPU draws until the app restarts
    Bitmap? _transitionLayer; // graphics card path: the two pages of a transition, blended by the CPU

    public ScreenForm(SensorHub hub, AppSettings settings)
    {
        _hub = hub;
        _settings = settings;
        Text = "AIO Screen";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.Black;
        AutoScaleMode = AutoScaleMode.None;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        _timer.Tick += (_, _) => Tick();
        _anim.Tick += (_, _) => AnimationTick();
        _carousel.Tick += (_, _) => NextPage();
        _frames.Tick += (_, _) => { if (Visible) Invalidate(); };
        ApplySettings(settings);
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Hovering a taskbar thumbnail ("Peek") hides every other window on every screen, this one too:
        // stay visible on the AIO, like the taskbar itself.
        int on = 1;
        int hr = Native.DwmSetWindowAttribute(Handle, Native.DWMWA_EXCLUDED_FROM_PEEK, ref on, sizeof(int));
        if (hr != 0) Log.Write($"Could not exclude the screen from Peek (0x{hr:X8})");
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        // Clicking the AIO screen must never steal focus from a game.
        if (m.Msg == Native.WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)Native.MA_NOACTIVATE;
            return;
        }
        // The AIO screen is 100% scale and the main screen 150%: ignore Windows' resize suggestion, we set the size ourselves.
        if (m.Msg == Native.WM_DPICHANGED)
        {
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == Native.WM_PAINT && GpuWanted)
        {
            Native.ValidateRect(Handle, IntPtr.Zero);
            PaintGpu();
            return;
        }
        base.WndProc(ref m);
    }

    // ---- settings and state ---------------------------------------------------------------------

    /// <summary>Pages that take turns on screen: carousel values, or custom pages. 0 for other layouts.</summary>
    int PageCount => _settings.Layout switch
    {
        ScreenLayout.Carousel => _settings.Metrics.Count,
        ScreenLayout.Custom => _settings.CustomPages.Count,
        _ => 0,
    };

    bool ShowDots => _settings.Layout == ScreenLayout.Carousel || _settings.CustomDots;

    bool PausedForGame => _gaming && _settings.PauseAnimationsWhileGaming;
    double Now => PausedForGame ? _frozenTime : _clock.Elapsed.TotalSeconds;

    bool BackgroundMoves =>
        _settings.Layout != ScreenLayout.Media &&
        (BackgroundPainter.IsAnimated(_settings.Background) ||
         (_settings.Background == BackgroundKind.Image && _backgroundImage.Animated));

    bool GpuWanted => !_gpuFailed && _settings.GpuDrawing && _settings.Layout != ScreenLayout.Media && _settings.Background == BackgroundKind.DeepSpace;

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        if (!GpuWanted) StopGpu();
        _hub.WantNetwork = settings.UsedMetrics().Any(id => id is "NetDown" or "NetUp");
        _timer.Interval = Math.Clamp(settings.RefreshMs, 250, 10000);
        _renderer.Smooth = settings.SmoothAnimations && !PausedForGame;
        EndTransition();
        _page = 0;
        _carousel.Interval = Math.Clamp(settings.CarouselSeconds, 2, 120) * 1000;
        _carousel.Enabled = PageCount > 1;
        _frames.Interval = 1000 / Math.Clamp(settings.AnimationFps, 5, 60);
        _backgroundImage.Load(settings.Background == BackgroundKind.Image ? settings.BackgroundImage : null, OnImageFrame);
        SetupMedia();
        SetupBoxImages();
        UpdateFrameTimer();
        _layerDirty = true;
        Invalidate();
    }

    /// <summary>Loads the pictures used by image boxes of the Custom layout, unloads the ones no longer used.</summary>
    void SetupBoxImages()
    {
        var wanted = _settings.Layout == ScreenLayout.Custom
            ? _settings.CustomPages.SelectMany(p => p).Where(b => b.Kind == BoxKind.Image && !string.IsNullOrWhiteSpace(b.ImagePath)).Select(b => b.ImagePath!).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>();
        foreach (var path in _boxImages.Keys.Where(p => !wanted.Contains(p)).ToList())
        {
            _boxImages[path].Dispose();
            _boxImages.Remove(path);
        }
        foreach (var path in wanted.Where(p => !_boxImages.ContainsKey(p)))
        {
            var img = new LoadedImage();
            img.Load(path, OnBoxImageFrame);
            _boxImages[path] = img;
        }
    }

    Image? BoxImage(string path)
    {
        if (!_boxImages.TryGetValue(path, out var img)) return null;
        if (!PausedForGame) img.UpdateFrame();
        return img.Image;
    }

    void OnBoxImageFrame(object? sender, EventArgs e)
    {
        if (PausedForGame) return;
        if (IsHandleCreated && !IsDisposed && Visible) BeginInvoke(() => { _layerDirty = true; Invalidate(); });
    }

    void SetupMedia()
    {
        string? path = _settings.Layout == ScreenLayout.Media ? _settings.MediaPath : null;
        bool isVideo = path != null && VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());
        if (_video != null && (!isVideo || _video.FilePath != path))
        {
            _video.FrameReady -= OnVideoFrame;
            _video.Dispose();
            _video = null;
        }
        if (isVideo && _video == null && File.Exists(path))
        {
            _video = new VideoPlayer(path!, 480);
            _video.FrameReady += OnVideoFrame;
        }
        if (_video != null) _video.Paused = PausedForGame;
        _mediaImage.Load(path != null && !isVideo ? path : null, OnImageFrame);
    }

    /// <summary>Called by the tray app when a fullscreen game comes to the front or leaves it.</summary>
    public void SetGaming(bool gaming)
    {
        if (gaming == _gaming) return;
        _frozenTime = _clock.Elapsed.TotalSeconds;
        _gaming = gaming;
        if (_video != null) _video.Paused = PausedForGame;
        // During a game gauges jump to their value instead of gliding (gliding draws extra frames).
        _renderer.Smooth = _settings.SmoothAnimations && !PausedForGame;
        if (PausedForGame) EndTransition();
        UpdateFrameTimer();
        Invalidate();
    }

    void UpdateFrameTimer()
    {
        _frames.Enabled = _settings.Layout != ScreenLayout.Media
            && BackgroundPainter.IsAnimated(_settings.Background)
            && !PausedForGame;
    }

    public void Start()
    {
        _hub.Update();
        _timer.Start();
    }

    public void PlaceOn(Rectangle bounds)
    {
        if (Bounds != bounds) Bounds = bounds;
        if (!Visible) Show();
    }

    void Tick()
    {
        long perfStart = Perf.Now;
        try
        {
            _hub.Update();
        }
        catch (Exception e)
        {
            Log.Write("Sensor update failed: " + e.Message);
        }
        finally
        {
            Perf.Add(ref Perf.SensorTicks, perfStart);
        }
        _layerDirty = true;
        if (Visible) Invalidate();
    }

    void AnimationTick()
    {
        if (!Visible)
        {
            EndTransition();
            _anim.Stop();
            return;
        }
        // With an animated background, the background timer already draws frames at the chosen speed: transitions and
        // gliding gauges simply ride on those frames instead of adding their own (the two timers together gave ~43 fps).
        if (!_frames.Enabled) Invalidate();
        if (!_inTransition && !_renderer.IsEasing) _anim.Stop();
    }

    void OnImageFrame(object? sender, EventArgs e)
    {
        if (PausedForGame) return;
        if (IsHandleCreated && !IsDisposed && Visible) BeginInvoke(Invalidate);
    }

    void OnVideoFrame()
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (Visible) Invalidate(); });
    }

    // ---- carousel -------------------------------------------------------------------------------

    void NextPage()
    {
        int count = PageCount;
        if (count < 2 || !Visible) return; // pages keep changing during games too (CPU, then GPU...), only the animation pauses
        int current = Math.Min(_page, count - 1);
        int next = (current + 1) % count;

        _currentTransition = PausedForGame ? TransitionKind.None // during a game: switch at once, no animation
            : _settings.Transition == TransitionKind.Random ? RandomTransitions[_random.Next(RandomTransitions.Length)]
            : _settings.Transition;
        if (_currentTransition == TransitionKind.None)
        {
            _page = next;
            _layerDirty = true;
            Invalidate();
            return;
        }

        // Draw both pages once, then only blend them while the transition runs (cheap).
        EndTransition();
        _fromPage = RenderPage(current);
        _toPage = RenderPage(next);
        _page = next;
        _transitionStart = Environment.TickCount64;
        _inTransition = true;
        _anim.Start();
    }

    Bitmap RenderPage(int index)
    {
        var size = new Size(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height));
        var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        // Pages show the exact current value (no gliding), the live page glides afterwards.
        bool smooth = _renderer.Smooth;
        _renderer.Smooth = false;
        _renderer.BeginFrame(g);
        var area = new Rectangle(Point.Empty, size);
        if (_settings.Layout == ScreenLayout.Custom)
            _renderer.DrawCustom(g, area, _settings, index, id => _hub.Get(id, _settings), BoxImage);
        else
            _renderer.DrawSoloLayer(g, area, _settings, _hub.Get(_settings.Metrics[index], _settings));
        _renderer.Smooth = smooth;
        return bmp;
    }

    void EndTransition()
    {
        _inTransition = false;
        _fromPage?.Dispose();
        _toPage?.Dispose();
        _fromPage = _toPage = null;
    }

    // ---- painting -------------------------------------------------------------------------------

    protected override void OnPaint(PaintEventArgs e)
    {
        long perfStart = Perf.Now;
        try { PaintFrame(e); }
        finally { Perf.Add(ref Perf.PaintTicks, perfStart); Interlocked.Increment(ref Perf.Paints); }
    }

    bool _firstPaintLogged;

    /// <summary>Startup cost, logged once at the first frame: wall time since launch and CPU used.</summary>
    void LogStartup()
    {
        _firstPaintLogged = true;
        using var me = Process.GetCurrentProcess();
        long start = me.StartTime.ToUniversalTime().Ticks;
        long cpu = me.TotalProcessorTime.Ticks;
        Log.Write($"Startup: first frame {TimeSpan.FromTicks(DateTime.UtcNow.Ticks - start).TotalMilliseconds:0} ms after launch, CPU {TimeSpan.FromTicks(cpu).TotalMilliseconds:0} ms");
    }

    void PaintFrame(PaintEventArgs e)
    {
        if (!_firstPaintLogged) LogStartup();
        var g = e.Graphics;
        var area = ClientRectangle;
        _renderer.BeginFrame(g);

        if (_settings.Layout == ScreenLayout.Media)
        {
            PaintMedia(g, area);
            return;
        }

        _backgroundImage.UpdateFrame();
        _renderer.DrawBackground(g, area, _settings, _backgroundImage.Image, Now);

        int pages = PageCount;
        bool carousel = pages > 0;
        if (carousel && _page >= pages) _page = 0;

        bool drewTransition = false;
        if (carousel && _inTransition && _fromPage != null && _toPage != null)
        {
            double progress = (Environment.TickCount64 - _transitionStart) / (double)TransitionMs;
            if (progress >= 1)
            {
                EndTransition();
                _layerDirty = true;
            }
            else
            {
                Renderer.Composite(g, area, _fromPage, _toPage, _currentTransition, progress);
                if (ShowDots) Renderer.DrawDots(g, area, pages, _page, Renderer.ParseColor(_settings.AccentColor, Color.DeepSkyBlue));
                drewTransition = true;
            }
        }

        if (!drewTransition)
        {
            if (BackgroundMoves)
            {
                if (_layer == null || _layerDirty || _layer.Size != area.Size || _renderer.IsEasing) RebuildLayer(area.Size);
                g.DrawImage(_layer!, area);
            }
            else
            {
                DrawValues(g, area);
            }
        }

        // A gauge is still gliding to its value: keep drawing frames until it arrives.
        if (_renderer.IsEasing && !_anim.Enabled) _anim.Start();
    }

    void DrawValues(Graphics g, Rectangle area)
    {
        var ids = _settings.Metrics;
        if (_settings.Layout == ScreenLayout.Custom)
        {
            int page = Math.Min(_page, Math.Max(0, _settings.CustomPages.Count - 1));
            _renderer.DrawCustom(g, area, _settings, page, id => _hub.Get(id, _settings), BoxImage);
            if (ShowDots) Renderer.DrawDots(g, area, _settings.CustomPages.Count, page, Renderer.ParseColor(_settings.AccentColor, Color.DeepSkyBlue));
        }
        else if (_settings.Layout == ScreenLayout.Carousel && ids.Count > 0)
        {
            _renderer.DrawSoloLayer(g, area, _settings, _hub.Get(ids[_page], _settings));
            Renderer.DrawDots(g, area, ids.Count, _page, Renderer.ParseColor(_settings.AccentColor, Color.DeepSkyBlue));
        }
        else
        {
            _renderer.DrawForeground(g, area, _settings, ids.Select(id => _hub.Get(id, _settings)).ToList());
        }
    }

    void RebuildLayer(Size size)
    {
        if (_layer == null || _layer.Size != size)
        {
            _layer?.Dispose();
            _layer = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        }
        using var g = Graphics.FromImage(_layer);
        g.Clear(Color.Transparent);
        _renderer.BeginFrame(g);
        DrawValues(g, new Rectangle(Point.Empty, size));
        _layerDirty = false;
    }

    void StopGpu()
    {
        _gpu?.Dispose();
        _gpu = null;
        _transitionLayer?.Dispose();
        _transitionLayer = null;
    }

    /// <summary>
    /// Graphics card path: the CPU only draws the values (when they change) and the transitions; the background,
    /// its turning, the stars and the final picture are done by the GPU.
    /// </summary>
    void PaintGpu()
    {
        long perfStart = Perf.Now;
        try
        {
            if (!_firstPaintLogged) LogStartup();
            var area = new Rectangle(Point.Empty, new Size(Math.Max(1, ClientSize.Width), Math.Max(1, ClientSize.Height)));
            int pages = PageCount;
            if (pages > 0 && _page >= pages) _page = 0;

            Bitmap overlay;
            bool changed = false;
            if (pages > 0 && _inTransition && _fromPage != null && _toPage != null
                && (Environment.TickCount64 - _transitionStart) / (double)TransitionMs is double progress && progress < 1)
            {
                if (_transitionLayer == null || _transitionLayer.Size != area.Size)
                {
                    _transitionLayer?.Dispose();
                    _transitionLayer = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
                }
                using (var g = Graphics.FromImage(_transitionLayer))
                {
                    g.Clear(Color.Transparent);
                    Renderer.Composite(g, area, _fromPage, _toPage, _currentTransition, progress);
                    if (ShowDots) Renderer.DrawDots(g, area, pages, _page, Renderer.ParseColor(_settings.AccentColor, Color.DeepSkyBlue));
                }
                overlay = _transitionLayer;
                changed = true;
            }
            else
            {
                if (_inTransition)
                {
                    EndTransition();
                    _layerDirty = true;
                }
                if (_layer == null || _layerDirty || _layer.Size != area.Size || _renderer.IsEasing)
                {
                    RebuildLayer(area.Size);
                    changed = true;
                }
                overlay = _layer!;
            }

            _gpu ??= new GpuScreen();
            var accent = Renderer.ParseColor(_settings.AccentColor, Color.DeepSkyBlue);
            if (!_gpu.Render(Handle, area.Size, _renderer.Painter, accent, Now, overlay, changed))
            {
                Log.Write((_gpu.Error ?? "Graphics card drawing failed") + ": drawing with the CPU instead");
                _gpuFailed = true;
                StopGpu();
                _layerDirty = true;
                Invalidate();
                return;
            }
            if (_renderer.IsEasing && !_anim.Enabled) _anim.Start();
        }
        catch (Exception e)
        {
            Log.Write("Graphics card drawing failed: " + e.Message + ": drawing with the CPU instead");
            _gpuFailed = true;
            StopGpu();
            Invalidate();
        }
        finally
        {
            Perf.Add(ref Perf.PaintTicks, perfStart);
            Interlocked.Increment(ref Perf.Paints);
        }
    }

    void PaintMedia(Graphics g, Rectangle area)
    {
        g.Clear(Color.Black);
        bool drawn = false;
        if (_video != null)
        {
            drawn = _video.Draw(g, area);
            if (!drawn && _video.Error != null) Renderer.DrawMessage(g, area, _video.Error);
        }
        else if (_mediaImage.Image != null)
        {
            if (!PausedForGame) _mediaImage.UpdateFrame();
            Renderer.DrawCover(g, _mediaImage.Image, area);
            drawn = true;
        }
        else
        {
            Renderer.DrawMessage(g, area, string.IsNullOrWhiteSpace(_settings.MediaPath)
                ? "Choose a video, GIF or image\nin Settings"
                : "File not found:\n" + Path.GetFileName(_settings.MediaPath));
        }

        if (!drawn) return;
        Sensors.Reading? overlay = _settings.MediaOverlay switch
        {
            MediaOverlay.Clock => _hub.Get("Clock", _settings),
            MediaOverlay.FirstValue when _settings.Metrics.Count > 0 => _hub.Get(_settings.Metrics[0], _settings),
            _ => null,
        };
        if (overlay is Sensors.Reading rd) Renderer.DrawPill(g, area, rd);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _anim.Dispose();
            _carousel.Dispose();
            _frames.Dispose();
            EndTransition();
            _layer?.Dispose();
            StopGpu();
            _video?.Dispose();
            _backgroundImage.Dispose();
            _mediaImage.Dispose();
            foreach (var img in _boxImages.Values) img.Dispose();
            _boxImages.Clear();
        }
        base.Dispose(disposing);
    }
}
