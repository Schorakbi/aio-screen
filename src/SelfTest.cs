using System.Drawing.Imaging;
using System.Text;
using AioScreen.Sensors;

namespace AioScreen;

/// <summary>
/// "AioScreen.exe --selftest [folder]": reads every sensor, finds the AIO screen and renders sample frames to PNG,
/// without opening any window or touching the mouse.
/// </summary>
internal static class SelfTest
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var report = new StringBuilder();
        var settings = AppSettings.Load();

        using var hub = new SensorHub();
        hub.Update();
        Thread.Sleep(1100);
        hub.Update();

        report.AppendLine("Screens:");
        foreach (var sc in Screen.AllScreens) report.AppendLine($"  {sc.DeviceName} {sc.Bounds} primary={sc.Primary}");
        var aio = DisplayLocator.Find(settings.DisplayMatch);
        report.AppendLine("AIO screen: " + (aio == null ? "NOT FOUND" : $"{aio.DeviceName} {aio.Bounds}"));
        report.AppendLine("NVIDIA (NVML): " + (hub.Gpu.Ok ? "OK, " + hub.Gpu.Name : "FAILED, " + hub.Gpu.Error));
        report.AppendLine("Performance counters: " + (hub.PdhOk ? "OK" : "FAILED"));
        if (aio != null)
        {
            var otherScreens = Screen.AllScreens.Where(s => s.Bounds != aio.Bounds).ToArray();
            var others = otherScreens.Select(s => s.Bounds).ToArray();
            report.AppendLine("Cursor lock decisions on this layout:");
            foreach (var sc in otherScreens)
            {
                var b = sc.Bounds;
                int midY = b.Top + b.Height / 2, midX = b.Left + b.Width / 2;
                (string, Point, Point)[] moves =
                {
                    ("right edge, middle", new Point(b.Right - 1, midY), new Point(b.Right + 3, midY)),
                    ("right edge, top", new Point(b.Right - 1, b.Top + 1), new Point(b.Right + 3, b.Top + 1)),
                    ("left edge, middle", new Point(b.Left, midY), new Point(b.Left - 4, midY)),
                    ("top edge, middle", new Point(midX, b.Top), new Point(midX, b.Top - 4)),
                };
                foreach (var (name, from, to) in moves)
                    report.AppendLine($"  {sc.DeviceName} {name}: {CursorGuard.Decide(aio.Bounds, others, from, to)}");
            }
        }

        bool fs = Fullscreen.Check(out var why);
        report.AppendLine($"Fullscreen app in front now: {fs} ({why})");
        report.AppendLine("Values:");
        foreach (var m in MetricCatalog.All)
        {
            var r = hub.Get(m.Id, settings);
            report.AppendLine($"  {m.Id,-10} {r.Value} {r.Unit}  fraction={(r.Fraction is double f ? f.ToString("0.00") : "-")}  available={r.Available}");
        }

        var renderer = new Renderer();
        void Render(string file, AppSettings s)
        {
            using var bmp = new Bitmap(480, 480);
            var area = new Rectangle(0, 0, 480, 480);
            using (var g = Graphics.FromImage(bmp))
            {
                renderer.Draw(g, area, s, s.Metrics.Select(id => hub.Get(id, s)).ToList(), null);
                if (s.Layout == ScreenLayout.Custom) renderer.DrawCustom(g, area, s, 0, id => hub.Get(id, s), _ => null);
                if (s.RoundScreen) Renderer.MaskRound(g, area); // preview of what the round screen shows
            }
            bmp.Save(Path.Combine(folder, file), ImageFormat.Png);
        }

        var full = new Rectangle(0, 0, 480, 480);
        var solo = settings.Clone();
        solo.Layout = ScreenLayout.Ring;
        solo.RoundScreen = true;
        solo.Metrics = new() { "GpuTemp" };
        Render("solo.png", solo);
        solo.Metrics = new() { "Clock" };
        Render("solo_clock.png", solo);
        solo.Metrics = new() { "UpsStatus", "UpsLoad", "UpsBattery", "UpsRuntime", "UpsInput" };
        Render("ups.png", solo);
        foreach (var style in Enum.GetValues<SoloStyle>())
        {
            solo.SoloStyle = style;
            solo.Metrics = new() { "Ram" };
            Render($"style_{style.ToString().ToLowerInvariant()}.png", solo);
        }
        solo.SoloStyle = SoloStyle.Arc;

        // Carousel, halfway through each transition (GPU temp -> CPU usage).
        var car = settings.Clone();
        car.Layout = ScreenLayout.Carousel;
        car.Metrics = new() { "GpuTemp", "CpuUsage", "Ram" };
        Bitmap Page(string id)
        {
            var b = new Bitmap(480, 480, PixelFormat.Format32bppPArgb);
            using var pg = Graphics.FromImage(b);
            pg.Clear(Color.Transparent);
            renderer.BeginFrame(pg);
            renderer.DrawSoloLayer(pg, full, car, hub.Get(id, car));
            return b;
        }
        foreach (var kind in Enum.GetValues<TransitionKind>().Where(k => k is not (TransitionKind.Random or TransitionKind.None)))
        {
            using var from = Page("GpuTemp");
            using var to = Page("CpuUsage");
            using var bmp = new Bitmap(480, 480);
            using (var g = Graphics.FromImage(bmp))
            {
                renderer.BeginFrame(g);
                renderer.DrawBackground(g, full, car, null, 0);
                Renderer.Composite(g, full, from, to, kind, 0.5);
                Renderer.DrawDots(g, full, car.Metrics.Count, 1, Renderer.ParseColor(car.AccentColor, Color.DeepSkyBlue));
                Renderer.MaskRound(g, full);
            }
            bmp.Save(Path.Combine(folder, $"carousel_{kind.ToString().ToLowerInvariant()}.png"), ImageFormat.Png);
        }

        // Built-in backgrounds behind the Ring layout, a few seconds into their animation.
        foreach (var bg in Enum.GetValues<BackgroundKind>().Where(b => b is not (BackgroundKind.Solid or BackgroundKind.Image)))
        {
            var withBg = settings.Clone();
            withBg.Layout = ScreenLayout.Ring;
            withBg.RoundScreen = true;
            withBg.Background = bg;
            withBg.Metrics = new() { "GpuTemp", "Clock", "CpuUsage", "GpuUsage", "Ram" };
            var painterRenderer = new Renderer();
            using var bmp = new Bitmap(480, 480);
            using (var g = Graphics.FromImage(bmp))
            {
                // A few frames so moving backgrounds (stars) have built up, then the final frame.
                for (double t = 0; t <= 4; t += 0.05)
                    painterRenderer.DrawBackground(g, full, withBg, null, t);
                painterRenderer.Draw(g, full, withBg, withBg.Metrics.Select(id => hub.Get(id, withBg)).ToList(), null, 4);
                Renderer.MaskRound(g, full);
            }
            bmp.Save(Path.Combine(folder, $"bg_{bg.ToString().ToLowerInvariant()}.png"), ImageFormat.Png);

            // Cost of the background alone: 300 frames at 480x480 (= 10 s at 30 fps).
            using var frame = new Bitmap(480, 480, PixelFormat.Format32bppPArgb);
            using var fg = Graphics.FromImage(frame);
            var timer = new Renderer();
            timer.BeginFrame(fg);
            timer.DrawBackground(fg, full, withBg, null, 0); // warm-up (builds caches)
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < 300; f++) timer.DrawBackground(fg, full, withBg, null, 5 + f / 30.0);
            report.AppendLine($"Background {bg}: {sw.Elapsed.TotalMilliseconds / 300:0.00} ms per frame = {sw.Elapsed.TotalMilliseconds / 300 * 30 / 10:0.0}% of one core at 30 fps");
        }

        var ring = settings.Clone();
        ring.Layout = ScreenLayout.Ring;
        ring.RoundScreen = true;
        ring.Metrics = new() { "GpuTemp", "Clock", "CpuUsage", "GpuUsage", "Ram" };
        Render("ring.png", ring);

        // Custom layout: every preset, plus a text box and a box in each value style.
        var custom = settings.Clone();
        custom.Layout = ScreenLayout.Custom;
        custom.RoundScreen = true;
        for (int i = 0; i < Presets.Names.Length; i++)
        {
            custom.CustomPages = new() { Presets.Build(i, custom.Metrics) };
            Render($"custom_{i}.png", custom);
        }
        custom.CustomPages = new() { new()
        {
            new() { Kind = BoxKind.Text, Text = "MY PC", X = 120, Y = 40, W = 240, H = 44, Color = "#4FC3F7" },
            new() { Metric = "GpuTemp", Style = BoxStyle.ThinRing, X = 40, Y = 100, W = 190, H = 190 },
            new() { Metric = "CpuUsage", Style = BoxStyle.Fill, X = 250, Y = 100, W = 190, H = 190, Color = "#AB47BC" },
            new() { Metric = "Ram", Style = BoxStyle.Card, X = 80, Y = 300, W = 150, H = 110 },
            new() { Metric = "GpuUsage", Style = BoxStyle.Bar, X = 250, Y = 300, W = 150, H = 110 },
        } };
        Render("custom_styles.png", custom);

        Render("current.png", settings);
        var focus = settings.Clone();
        focus.Layout = ScreenLayout.Focus;
        focus.RoundScreen = true;
        focus.Metrics = new() { "GpuTemp", "CpuUsage", "GpuUsage", "Ram", "Clock" };
        Render("focus.png", focus);
        var grid = settings.Clone();
        grid.Layout = ScreenLayout.Grid;
        grid.RoundScreen = true;
        grid.Metrics = new() { "Clock", "CpuUsage", "CpuClock", "Ram", "GpuTemp", "GpuUsage", "GpuVram", "GpuPower", "NetDown" };
        Render("grid.png", grid);

        File.WriteAllText(Path.Combine(folder, "report.txt"), report.ToString());
        return 0;
    }

    /// <summary>
    /// "AioScreen.exe --framebench": times each step of one screen frame with the current settings, the way the screen
    /// does it (background, cached value layer, copy into an off-screen window through WinForms' double buffer).
    /// </summary>
    public static int FrameBench()
    {
        const int n = 600;
        var s = AppSettings.Load();
        using var hub = new SensorHub();
        hub.Update();
        var area = new Rectangle(0, 0, 480, 480);
        var report = new StringBuilder($"Settings: layout {s.Layout}, background {s.Background}, {s.AnimationFps} fps, {n} frames per test\n");
        double Time(string name, Action<int> step, int count = n)
        {
            step(0); // warm-up (caches)
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 1; i <= count; i++) step(i);
            double ms = sw.Elapsed.TotalMilliseconds / count;
            report.AppendLine($"{name,-52} {ms,7:0.000} ms   = {ms * s.AnimationFps / 10:0.00}% of one core at {s.AnimationFps} fps");
            return ms;
        }
        double T(int i) => 5 + i / (double)s.AnimationFps;

        using var frame = new Bitmap(480, 480, PixelFormat.Format32bppPArgb);
        using var fg = Graphics.FromImage(frame);
        using var layer = new Bitmap(480, 480, PixelFormat.Format32bppPArgb);
        var renderer = new Renderer { Smooth = s.SmoothAnimations };
        renderer.BeginFrame(fg);

        // The value layer (redrawn once per refresh, 1 s by default).
        double values = Time("Value layer (text, gauges): drawn once per refresh", _ =>
        {
            using var lg = Graphics.FromImage(layer);
            lg.Clear(Color.Transparent);
            renderer.BeginFrame(lg);
            if (s.Layout == ScreenLayout.Custom) renderer.DrawCustom(lg, area, s, 0, id => hub.Get(id, s), _ => null);
            else renderer.DrawForeground(lg, area, s, s.Metrics.Select(id => hub.Get(id, s)).ToList());
        }, 100);

        var bgOnly = new Renderer();
        double background = Time("Background (solid fill + animated background)", i => bgOnly.DrawBackground(fg, area, s, null, T(i)));
        var still = new Renderer();
        Time("  of which: everything except the nebula turning (time frozen)", _ => still.DrawBackground(fg, area, s, null, 5.0));
        double fill = Time("  of which: solid background-color fill", _ => { using var b = new SolidBrush(Color.Black); fg.FillRectangle(b, area); });
        double blitOpaque = Time("  of which: copy of a ready 480x480 image (opaque)", _ =>
        {
            var c = fg.CompositingMode; fg.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
            fg.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            fg.DrawImage(layer, 0, 0, 480, 480); fg.CompositingMode = c;
        });
        double layerBlit = Time("Value layer pasted on top (transparent blend)", _ => fg.DrawImage(layer, 0, 0, 480, 480));

        // The real path to the screen: WinForms double buffer, then copy into a window (kept off screen).
        double present = 0;
        using (var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), Size = new Size(480, 480), FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false })
        {
            form.Show();
            Application.DoEvents();
            using var wg = form.CreateGraphics();
            using var buffer = BufferedGraphicsManager.Current.Allocate(wg, area);
            present = Time("Window: our frame into the double buffer + copy to the window", _ =>
            {
                buffer.Graphics.DrawImageUnscaled(frame, 0, 0);
                buffer.Render(wg);
            });
            form.Close();
        }

        // Work the screen does besides drawing.
        report.AppendLine();
        double sensors = Time("Sensors read (CPU, RAM, GPU, network, disk, CPU temp)", _ => hub.Update(), 60);
        Time("  network: list adapters + read their counters", _ => { foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) if (ni.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up) { long rx = ni.GetIPStatistics().BytesReceived; GC.KeepAlive(rx); } }, 60);
        Time("  GPU (NVIDIA NVML)", _ => hub.Gpu.Update(), 60);
        double game = Time("Game check (window in front)", _ => Fullscreen.Check(out string _), 200);
        double locate = Time("Find the AIO screen + screen list", _ => { DisplayLocator.Find(s.DisplayMatch); _ = Screen.AllScreens.Length; }, 100);
        report.AppendLine($"Per second: sensors x1 + game check x2 + screen search x1/3 = {(sensors + 2 * game + locate / 3) / 10:0.00}% of one core");
        report.AppendLine();

        double perFrame = background + layerBlit + present;
        report.AppendLine();
        report.AppendLine($"Per animation frame: background + layer + window = {perFrame:0.000} ms = {perFrame * s.AnimationFps / 10:0.00}% of one core");
        report.AppendLine($"Per second for the values: {values:0.000} ms = {values / 10:0.00}% of one core");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "aioscreen-framebench.txt"), report.ToString());
        return 0;
    }

    /// <summary>
    /// "AioScreen.exe --aio-wake [send]": checks the frame encoding against published captures (in memory only),
    /// then, with "send", asks the AIO for its status and switches it to the PC's display. Report in %TEMP%.
    /// </summary>
    public static int AioWake(bool send)
    {
        var r = new StringBuilder();
        // Brightness frames captured from MSI Center (stel-b tests): framed here to check the encoder, never sent.
        foreach (var (v, len, ck) in new[] { (0, 88, 0x2E), (50, 89, 0x65), (100, 91, 0x93) })
        {
            string body = "{\"value\":" + v + "}";
            var f = AioHid.Frame($"POST brightness 1\r\nSeqNumber=100\r\nContentType=json\r\nContentLength={body.Length}\r\n\r\n{body}");
            var raw = new List<byte>();
            for (int i = 1; i < f.Length - 1; i++) raw.Add(f[i] == 0x5B ? (f[++i] == 1 ? (byte)0x5A : (byte)0x5B) : f[i]);
            // "len" in the captures is the frame size on the wire (after escaping).
            r.AppendLine($"encoder check brightness {v}: wire size {f.Length} (expected {len}), checksum 0x{raw[^1]:X2} (expected 0x{ck:X2}), starts {f[0]:X2} {f[1]:X2} {f[2]:X2} {f[3]:X2} {(f.Length == len && raw[^1] == ck ? "OK" : "MISMATCH")}");
        }
        if (send) r.AppendLine("AIO: " + AioHid.Send(AioHid.Command.Conn, AioHid.Command.ExtendedDisplayOn));
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "aioscreen-aiowake.txt"), r.ToString());
        return 0;
    }
    /// <summary>"AioScreen.exe --memtest seconds": draws frames like the screen does (current settings, 30 fps) and reports memory.</summary>
    public static int MemTest(int seconds, bool collect = false)
    {
        var s = AppSettings.Load();
        using var hub = new SensorHub();
        var renderer = new Renderer { Smooth = s.SmoothAnimations };
        using var frame = new Bitmap(480, 480, PixelFormat.Format32bppPArgb);
        var area = new Rectangle(0, 0, 480, 480);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var lines = new StringBuilder();
        int n = 0;
        while (sw.Elapsed.TotalSeconds < seconds)
        {
            if (n % 30 == 0) hub.Update();
            using (var g = Graphics.FromImage(frame))
            {
                renderer.BeginFrame(g);
                renderer.DrawBackground(g, area, s, null, sw.Elapsed.TotalSeconds);
                if (s.Layout == ScreenLayout.Custom) renderer.DrawCustom(g, area, s, 0, id => hub.Get(id, s), _ => null);
                else renderer.DrawForeground(g, area, s, s.Metrics.Select(id => hub.Get(id, s)).ToList());
            }
            if (++n % 300 == 0)
            {
                var info = GC.GetGCMemoryInfo();
                using var p = System.Diagnostics.Process.GetCurrentProcess();
                lines.AppendLine($"{sw.Elapsed.TotalSeconds,5:0}s  private {p.PrivateMemorySize64 / 1048576.0,6:0.0} MB  GC heap {info.HeapSizeBytes / 1048576.0,6:0.0} MB  committed {info.TotalCommittedBytes / 1048576.0,6:0.0} MB  gen0 GCs {GC.CollectionCount(0)}  gen0 budget {info.GenerationInfo[0].SizeAfterBytes / 1048576.0:0.0} MB");
            }
            Thread.Sleep(33);
            if (collect && n % 150 == 0) GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: false);
        }
        var env = Environment.GetEnvironmentVariable("DOTNET_GCgen0size");
        lines.Insert(0, $"GCgen0size env: {env ?? "(none)"}, config: {AppContext.GetData("System.GC.Gen0Size") ?? "(none)"}\n");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "aioscreen-memtest.txt"), lines.ToString());
        return 0;
    }

    /// <summary>"AioScreen.exe --uitest folder": draws the settings window and the layout editor to PNG, off screen.</summary>
    public static int UiTest(string folder)
    {
        Directory.CreateDirectory(folder);
        void Shot(Form f, string file)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-30000, -30000); // never visible
            f.ShowInTaskbar = false;
            f.Show();
            for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(50); }
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
            bmp.Save(Path.Combine(folder, file), ImageFormat.Png);
            f.Close();
        }
        var s = AppSettings.Load();
        var ring = s.Clone();
        ring.Layout = ScreenLayout.Ring;
        using (var settings = new SettingsForm(ring, _ => { })) Shot(settings, "ui_settings_test.png");
        var custom = s.Clone();
        custom.Layout = ScreenLayout.Custom;
        using (var editor = new SettingsForm(custom, _ => { })) Shot(editor, "ui_editor_test.png");
        using (var look = new SettingsForm(s.Clone(), _ => { }))
        {
            static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => All(x).Prepend(x));
            foreach (var t in All(look).OfType<TabControl>()) t.SelectedIndex = 1;
            Shot(look, "ui_look_test.png");
        }
        return 0;
    }

    /// <summary>"AioScreen.exe --videotest file folder": plays a video for 4 s without a window and saves one frame.</summary>
    public static int VideoTest(string file, string folder)
    {
        Directory.CreateDirectory(folder);
        int frames = 0;
        using var player = new Video.VideoPlayer(file, 480);
        player.FrameReady += () => Interlocked.Increment(ref frames);
        // Let it start (opening, decoder warm-up), then measure 6 s of steady playback.
        Thread.Sleep(2000);
        int framesBefore = frames;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cpuStart = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
        while (sw.ElapsedMilliseconds < 6000 && player.Error == null) Thread.Sleep(50);
        var cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime - cpuStart;
        frames -= framesBefore;

        var report = new StringBuilder();
        report.AppendLine("File: " + file);
        report.AppendLine("Error: " + (player.Error ?? "none"));
        report.AppendLine($"Decoded frame size: {player.Width}x{player.Height}, stride {player.Stride}, decoded by: {player.Mode}");
        report.AppendLine($"Frames shown in {sw.Elapsed.TotalSeconds:0.0} s: {frames} ({frames / sw.Elapsed.TotalSeconds:0.0} fps)");
        report.AppendLine($"CPU used: {cpu.TotalMilliseconds:0} ms over {sw.Elapsed.TotalMilliseconds:0} ms on one core = {cpu.TotalMilliseconds / sw.Elapsed.TotalMilliseconds * 100:0.0}% of one core");

        var full = new Rectangle(0, 0, 480, 480);
        using (var bmp = new Bitmap(480, 480))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black);
                player.Draw(g, full);
                Renderer.MaskRound(g, full);
            }
            bmp.Save(Path.Combine(folder, "video_frame.png"), ImageFormat.Png);
        }
        File.WriteAllText(Path.Combine(folder, "video_report.txt"), report.ToString());
        return 0;
    }
}
