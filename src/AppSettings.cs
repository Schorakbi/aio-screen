using System.Text.Json;
using System.Text.Json.Serialization;

namespace AioScreen;

public enum ScreenLayout { Focus, Grid, Ring, Carousel, Media, Custom }

/// <summary>What a box of the Custom layout holds.</summary>
public enum BoxKind { Value, Text, Image }

/// <summary>How a value box of the Custom layout is drawn.</summary>
public enum BoxStyle { LabelAndNumber, NumberOnly, Arc, ThinRing, Fill, Bar, Card, Stacked }

/// <summary>One box of the Custom layout. Position and size are in 480x480 screen pixels.</summary>
public sealed class CustomBox
{
    public BoxKind Kind { get; set; } = BoxKind.Value;
    public string Metric { get; set; } = "GpuTemp";
    public BoxStyle Style { get; set; } = BoxStyle.LabelAndNumber;
    /// <summary>Gauge color (value boxes) or text color (text boxes). Null = the accent color (white for text).</summary>
    public string? Color { get; set; }
    public string Text { get; set; } = "";
    public string? ImagePath { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float W { get; set; } = 160;
    public float H { get; set; } = 100;

    public RectangleF Bounds
    {
        get => new(X, Y, W, H);
        set { X = value.X; Y = value.Y; W = value.Width; H = value.Height; }
    }

    public CustomBox Copy() => (CustomBox)MemberwiseClone();
}

public enum TransitionKind { Slide, SlideUp, Fade, Zoom, Flip, Circle, Spin, Random, None }

/// <summary>What is shown on top of a video/GIF/image in Media mode.</summary>
public enum MediaOverlay { None, Clock, FirstValue }

/// <summary>How a value is drawn when it has the whole screen (carousel pages, single value).</summary>
public enum SoloStyle { Arc, ThinRing, Bar, Fill, NumberOnly, Stacked }

/// <summary>A value the screen can show.</summary>
public sealed record MetricInfo(string Id, string Name);

public static class MetricCatalog
{
    public static readonly MetricInfo[] All =
    {
        new("Clock", "Clock"),
        new("Date", "Date"),
        new("CpuUsage", "CPU usage"),
        new("CpuTemp", "CPU temperature (PawnIO)"),
        new("CpuCcd", "CPU hottest chiplet (PawnIO)"),
        new("CpuClock", "CPU clock"),
        new("Ram", "RAM usage"),
        new("GpuTemp", "GPU temperature"),
        new("GpuUsage", "GPU usage"),
        new("GpuClock", "GPU clock"),
        new("GpuVram", "GPU memory (VRAM)"),
        new("GpuPower", "GPU power"),
        new("GpuFan", "GPU fan"),
        new("NetDown", "Network download"),
        new("NetUp", "Network upload"),
        new("DiskRead", "Disk read"),
        new("DiskWrite", "Disk write"),
        new("UpsStatus", "UPS status (UPS Guard)"),
        new("UpsLoad", "UPS load (UPS Guard)"),
        new("UpsBattery", "UPS battery (UPS Guard)"),
        new("UpsRuntime", "UPS runtime left (UPS Guard)"),
        new("UpsInput", "UPS wall voltage (UPS Guard)"),
    };

    public static string NameOf(string id) => All.FirstOrDefault(m => m.Id == id)?.Name ?? id;
}

/// <summary>User settings, stored as JSON in %APPDATA%\AioScreen\settings.json.</summary>
public sealed class AppSettings
{
    public List<string> Metrics { get; set; } = new() { "GpuTemp", "CpuUsage", "GpuUsage", "Ram", "Clock" };
    public ScreenLayout Layout { get; set; } = ScreenLayout.Ring;
    /// <summary>The P13 screen is round: its corners are not visible.</summary>
    public bool RoundScreen { get; set; } = true;
    /// <summary>Carousel: seconds each value stays on screen.</summary>
    public int CarouselSeconds { get; set; } = 6;
    public TransitionKind Transition { get; set; } = TransitionKind.Slide;
    public SoloStyle SoloStyle { get; set; } = SoloStyle.Arc;
    public BackgroundKind Background { get; set; } = BackgroundKind.Solid;
    /// <summary>Frames per second for animated backgrounds.</summary>
    public int AnimationFps { get; set; } = 30;
    /// <summary>Draw the Deep space background with the graphics card (Direct2D) instead of the CPU.</summary>
    public bool GpuDrawing { get; set; }
    /// <summary>Freeze animated backgrounds, GIFs and videos while a fullscreen game is in front (saves CPU/GPU).</summary>
    public bool PauseAnimationsWhileGaming { get; set; } = true;
    /// <summary>Media mode: a video, GIF or image file shown instead of the values.</summary>
    public string? MediaPath { get; set; }
    public MediaOverlay MediaOverlay { get; set; } = MediaOverlay.None;
    /// <summary>Rings and bars glide to their new value instead of jumping.</summary>
    public bool SmoothAnimations { get; set; } = true;
    public int RefreshMs { get; set; } = 1000;
    public string AccentColor { get; set; } = "#4FC3F7";
    public string BackgroundColor { get; set; } = "#0B0F14";
    public string? BackgroundImage { get; set; }
    public int BackgroundDimPercent { get; set; } = 45;
    public bool Fahrenheit { get; set; }
    public bool Clock24h { get; set; } = true;
    public bool CursorGuard { get; set; } = true;
    public bool PauseGuardInFullscreen { get; set; } = true;
    public bool RescueWindows { get; set; } = true;
    /// <summary>Pages of the Custom layout; each is a list of boxes drawn in order (later ones on top).
    /// With several pages the screen changes page every CarouselSeconds, with the carousel transition.</summary>
    public List<List<CustomBox>> CustomPages { get; set; } = new();
    /// <summary>Position dots at the bottom when the Custom layout has several pages.</summary>
    public bool CustomDots { get; set; } = true;
    /// <summary>Old single-page layout (before pages existed): read once, moved to CustomPages, never written again.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<CustomBox>? CustomBoxes { get; set; }
    /// <summary>Icon in the notification area (the screen keeps working without it).</summary>
    public bool ShowTrayIcon { get; set; } = true;
    /// <summary>Closing the settings window also stops the screen (otherwise the screen keeps running).</summary>
    public bool CloseStopsScreen { get; set; }
    /// <summary>CPU temperature through the PawnIO driver, read by the small admin helper (scheduled task at sign-in).</summary>
    public bool CpuTempHelper { get; set; }
    /// <summary>Off: nothing of AIO Screen runs (screen, cursor lock, CPU temperature); the AIO is a normal Windows screen.</summary>
    public bool ScreenOn { get; set; } = true;
    /// <summary>AIO panel backlight in %, 5-100 (sent over the cooler's USB control channel; the panel remembers it).</summary>
    public int Brightness { get; set; } = 100;
    public bool NightDim { get; set; }
    public int NightBrightness { get; set; } = 30;
    public string NightFrom { get; set; } = "23:00";
    public string NightTo { get; set; } = "08:00";

    /// <summary>The brightness the panel should have right now (night dimming included).</summary>
    public int TargetBrightness(DateTime now)
    {
        int day = Math.Clamp(Brightness, AioHid.MinBrightness, 100);
        if (!NightDim || !TimeSpan.TryParse(NightFrom, out var from) || !TimeSpan.TryParse(NightTo, out var to)) return day;
        var t = now.TimeOfDay;
        bool night = from <= to ? t >= from && t < to : t >= from || t < to;
        return night ? Math.Clamp(NightBrightness, AioHid.MinBrightness, 100) : day;
    }
    /// <summary>Text that identifies the AIO screen's monitor ID (the P13 reports AIC010E).</summary>
    public string DisplayMatch { get; set; } = "AIC010E";

    /// <summary>The values the screen actually shows with this layout (to skip reading the others).</summary>
    public IEnumerable<string> UsedMetrics() => Layout switch
    {
        ScreenLayout.Custom => CustomPages.SelectMany(p => p).Where(b => b.Kind == BoxKind.Value).Select(b => b.Metric),
        ScreenLayout.Media => MediaOverlay == MediaOverlay.FirstValue ? Metrics.Take(1) : Enumerable.Empty<string>(),
        _ => Metrics,
    };

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AioScreen");
    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var text = File.ReadAllText(FilePath);
                var s = JsonSerializer.Deserialize<AppSettings>(text, Json);
                if (s != null)
                {
                    // Settings saved before background styles existed: a chosen image meant "image background".
                    if (!text.Contains("\"Background\"") && s.BackgroundImage != null) s.Background = BackgroundKind.Image;
                    if (s.CustomBoxes is { Count: > 0 } && s.CustomPages.Count == 0) s.CustomPages.Add(s.CustomBoxes);
                    s.CustomBoxes = null;
                    s.CustomPages.RemoveAll(p => p == null);
                    s.Metrics = s.Metrics.Where(id => MetricCatalog.All.Any(m => m.Id == id)).Distinct().ToList();
                    return s;
                }
            }
        }
        catch (Exception e)
        {
            Log.Write("Settings could not be read, using defaults: " + e.Message);
        }
        return new AppSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    public AppSettings Clone() =>
        JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(this, Json), Json)!;
}
