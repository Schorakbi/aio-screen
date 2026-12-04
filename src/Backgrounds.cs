using System.Drawing.Drawing2D;

namespace AioScreen;

public enum BackgroundKind { Solid, Image, Glow, Aurora, Starfield, Pulse, Waves, DeepSpace }

/// <summary>Built-in backgrounds, drawn in code (no image files). Animated ones take the time in seconds.</summary>
internal sealed class BackgroundPainter
{
    struct Star { public float X, Y, Z; }

    readonly Random _random = new(7);
    readonly Star[] _stars = new Star[150];
    double _lastTime = -1;

    public BackgroundPainter()
    {
        for (int i = 0; i < _stars.Length; i++) _stars[i] = NewStar(anyDepth: true);
    }

    public static bool IsAnimated(BackgroundKind kind) => kind >= BackgroundKind.Aurora;

    /// <summary>The background covers every pixel itself: no need to fill the background color under it.</summary>
    public static bool IsOpaque(BackgroundKind kind) => kind == BackgroundKind.DeepSpace;

    public void Draw(Graphics g, Rectangle area, BackgroundKind kind, Color accent, double time)
    {
        switch (kind)
        {
            case BackgroundKind.Glow: CachedGlow(g, area, accent); break;
            case BackgroundKind.Aurora: CachedAurora(g, area, accent, time); break;
            case BackgroundKind.Starfield: Starfield(g, area, time); break;
            case BackgroundKind.Pulse: Pulse(g, area, accent, time); break;
            case BackgroundKind.Waves: Waves(g, area, accent, time); break;
            case BackgroundKind.DeepSpace: DeepSpace(g, area, accent, time); break;
        }
    }

    // ---- frame cache: slow or static backgrounds are drawn into an image, then only copied ----------

    Bitmap? _cache;
    BackgroundKind _cacheKind;
    Color _cacheAccent;
    double _cacheTime = double.NaN;

    /// <summary>The cache image for this kind/size/color, or null if it must be redrawn first.</summary>
    Bitmap? ValidCache(BackgroundKind kind, Rectangle a, Color accent) =>
        _cache != null && _cacheKind == kind && _cache.Width == a.Width && _cache.Height == a.Height && _cacheAccent == accent ? _cache : null;

    Graphics StartCache(BackgroundKind kind, Rectangle a, Color accent, double time)
    {
        if (_cache == null || _cache.Width != a.Width || _cache.Height != a.Height)
        {
            _cache?.Dispose();
            _cache = new Bitmap(Math.Max(1, a.Width), Math.Max(1, a.Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        }
        _cacheKind = kind;
        _cacheAccent = accent;
        _cacheTime = time;
        var g = Graphics.FromImage(_cache);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        return g;
    }

    /// <param name="opaque">The cache covers everything: copy it without blending (faster).</param>
    void Blit(Graphics g, Rectangle a, bool opaque = false)
    {
        var mode = g.InterpolationMode;
        var compositing = g.CompositingMode;
        g.InterpolationMode = InterpolationMode.NearestNeighbor; // same size: a plain copy
        if (opaque) g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(_cache!, a.X, a.Y, a.Width, a.Height);
        g.CompositingMode = compositing;
        g.InterpolationMode = mode;
    }

    // Static: drawn once.
    void CachedGlow(Graphics g, Rectangle a, Color accent)
    {
        if (ValidCache(BackgroundKind.Glow, a, accent) == null)
        {
            using var cg = StartCache(BackgroundKind.Glow, a, accent, 0);
            Glow(cg, new Rectangle(Point.Empty, a.Size), accent);
        }
        Blit(g, a);
    }

    // Soft clouds have no fine detail: drawn at half size, enlarged, refreshed 15 times a second (they move ~1 px per refresh).
    void CachedAurora(Graphics g, Rectangle a, Color accent, double t)
    {
        if (ValidCache(BackgroundKind.Aurora, a, accent) == null || Math.Abs(t - _cacheTime) >= 1 / 15.0)
        {
            int w = Math.Max(1, a.Width / 2), h = Math.Max(1, a.Height / 2);
            using var small = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var sg = Graphics.FromImage(small))
            {
                sg.SmoothingMode = SmoothingMode.AntiAlias;
                sg.Clear(Color.Transparent);
                Aurora(sg, new Rectangle(0, 0, w, h), accent, t);
            }
            using var cg = StartCache(BackgroundKind.Aurora, a, accent, t);
            cg.InterpolationMode = InterpolationMode.Bilinear;
            cg.PixelOffsetMode = PixelOffsetMode.Half;
            cg.DrawImage(small, 0, 0, a.Width, a.Height);
        }
        Blit(g, a);
    }

    // A soft light in the middle of the screen, in the accent color.
    static void Glow(Graphics g, Rectangle a, Color accent)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(a);
        using var brush = new PathGradientBrush(path) { CenterColor = Color.FromArgb(85, accent), SurroundColors = new[] { Color.FromArgb(0, accent) } };
        g.FillEllipse(brush, a);
    }

    // Three large soft color clouds drifting slowly (accent color and two neighbouring hues).
    static void Aurora(Graphics g, Rectangle a, Color accent, double t)
    {
        Color[] colors = { accent, ShiftHue(accent, 55), ShiftHue(accent, -65) };
        for (int i = 0; i < colors.Length; i++)
        {
            double phase = i * 2.1;
            float cx = a.X + a.Width * (0.5f + 0.3f * (float)Math.Sin(t * 0.13 + phase));
            float cy = a.Y + a.Height * (0.5f + 0.3f * (float)Math.Cos(t * 0.11 + phase * 1.3));
            float r = a.Width * (0.5f + 0.08f * (float)Math.Sin(t * 0.21 + phase));
            using var path = new GraphicsPath();
            path.AddEllipse(cx - r, cy - r, 2 * r, 2 * r);
            using var brush = new PathGradientBrush(path) { CenterColor = Color.FromArgb(110, colors[i]), SurroundColors = new[] { Color.FromArgb(0, colors[i]) } };
            g.FillEllipse(brush, cx - r, cy - r, 2 * r, 2 * r);
        }
    }

    // Flying through stars, from the center outward.
    void Starfield(Graphics g, Rectangle a, double t)
    {
        float dt = _lastTime < 0 ? 0 : (float)Math.Clamp(t - _lastTime, 0, 0.1);
        _lastTime = t;
        float cx = a.X + a.Width / 2f, cy = a.Y + a.Height / 2f, half = a.Width / 2f;
        float k = a.Width / 480f;
        using var brush = new SolidBrush(Color.White);
        for (int i = 0; i < _stars.Length; i++)
        {
            ref var s = ref _stars[i];
            s.Z -= dt * 0.22f;
            if (s.Z <= 0.04f) s = NewStar(anyDepth: false);
            float px = cx + s.X / s.Z * half * 0.5f;
            float py = cy + s.Y / s.Z * half * 0.5f;
            if (px < a.Left || px > a.Right || py < a.Top || py > a.Bottom)
            {
                s = NewStar(anyDepth: false);
                continue;
            }
            float size = Math.Max(1f, (1 - s.Z) * 4.5f * k);
            brush.Color = Color.FromArgb((int)Math.Clamp((1 - s.Z) * 255, 25, 255), 255, 255, 255);
            g.FillEllipse(brush, px - size / 2, py - size / 2, size, size);
        }
    }

    Star NewStar(bool anyDepth) => new()
    {
        X = (float)(_random.NextDouble() * 2 - 1),
        Y = (float)(_random.NextDouble() * 2 - 1),
        Z = anyDepth ? (float)(_random.NextDouble() * 0.95 + 0.05) : 1f,
    };

    // Rings slowly expanding from the center, like a heartbeat.
    static void Pulse(Graphics g, Rectangle a, Color accent, double t)
    {
        float cx = a.X + a.Width / 2f, cy = a.Y + a.Height / 2f, maxR = a.Width * 0.72f, k = a.Width / 480f;
        const double period = 3.2;
        for (int i = 0; i < 4; i++)
        {
            double p = (t / period + i / 4.0) % 1.0;
            float r = (float)(p * maxR);
            using var pen = new Pen(Color.FromArgb((int)(120 * (1 - p)), accent), (float)(2 + 7 * (1 - p)) * k);
            g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
        }
    }

    // Three layers of waves moving across the bottom half.
    static void Waves(Graphics g, Rectangle a, Color accent, double t)
    {
        for (int layer = 0; layer < 3; layer++)
        {
            float baseY = a.Y + a.Height * (0.6f + layer * 0.1f);
            float amp = a.Height * (0.035f - layer * 0.007f);
            float period = a.Width * (0.9f + layer * 0.35f);
            double speed = (0.55 + layer * 0.3) * (layer % 2 == 0 ? 1 : -1);
            var pts = new List<PointF>();
            for (float x = a.Left; x <= a.Right + 6; x += 6)
                pts.Add(new PointF(x, baseY + amp * (float)Math.Sin((x - a.Left) / period * 2 * Math.PI + t * speed)));
            pts.Add(new PointF(a.Right + 6, a.Bottom));
            pts.Add(new PointF(a.Left, a.Bottom));
            using var brush = new SolidBrush(Color.FromArgb(60 + layer * 30, ShiftHue(accent, layer * 18)));
            g.FillPolygon(brush, pts.ToArray());
        }
    }

    // ---- Deep space: a slowly turning nebula, twinkling stars, now and then a shooting star ------

    internal struct SpaceStar { public float X, Y, Size, Phase, Speed, Brightness; public bool Spikes; }

    Bitmap? _nebula;          // drawn once (per size and accent color), then only turned each frame
    int _nebulaSize;
    Color _nebulaAccent;
    SpaceStar[]? _near;
    double _shootStart = -1, _nextShoot = 4;
    PointF _shootFrom, _shootDir;

    void DeepSpace(Graphics g, Rectangle a, Color accent, double t)
    {
        float k = a.Width / 480f;
        float cx = a.X + a.Width / 2f, cy = a.Y + a.Height / 2f;
        EnsureNebula(a, accent);

        // The nebula and its far stars turn once every 6 minutes (1° a second). Turning the big image is the costly part,
        // so it is turned into the cache only every 0.2° (5 times a second: under a pixel at the edge), then copied.
        // The image is bigger than the screen so no corner ever shows.
        double angle = t * 1.0 % 360;
        if (ValidCache(BackgroundKind.DeepSpace, a, accent) == null || Math.Abs(angle - _cacheTime) >= 0.2)
        {
            using var cg = StartCache(BackgroundKind.DeepSpace, a, accent, angle);
            cg.InterpolationMode = InterpolationMode.Bilinear;
            cg.TranslateTransform(a.Width / 2f, a.Height / 2f);
            cg.RotateTransform((float)angle);
            cg.DrawImage(_nebula!, -_nebulaSize / 2f, -_nebulaSize / 2f, _nebulaSize, _nebulaSize);
        }
        Blit(g, a, opaque: true);

        // Near stars: fixed on screen, each twinkling at its own pace; the brightest have light spikes.
        using var brush = new SolidBrush(Color.White);
        using var spike = new Pen(Color.White, Math.Max(1f, 0.8f * k));
        foreach (var s in NearStars)
        {
            NearStar(s, a, k, t, out float x, out float y, out float r, out int alpha);
            brush.Color = Color.FromArgb(alpha, 235, 240, 255);
            g.FillEllipse(brush, x - r, y - r, 2 * r, 2 * r);
            if (s.Spikes)
            {
                float len = r * 4.5f;
                spike.Color = Color.FromArgb(alpha / 2, 220, 230, 255);
                g.DrawLine(spike, x - len, y, x + len, y);
                g.DrawLine(spike, x, y - len, x, y + len);
            }
        }

        ShootingStar(g, a, k, t);
    }

    internal SpaceStar[] NearStars => _near ??= MakeNearStars();

    internal static void NearStar(in SpaceStar s, Rectangle a, float k, double t, out float x, out float y, out float r, out int alpha)
    {
        float twinkle = 0.45f + 0.55f * (0.5f + 0.5f * (float)Math.Sin(t * s.Speed + s.Phase));
        alpha = (int)Math.Clamp(s.Brightness * twinkle * 255, 0, 255);
        x = a.X + s.X * a.Width;
        y = a.Y + s.Y * a.Height;
        r = s.Size * k * (0.75f + 0.25f * twinkle);
    }

    /// <summary>The Deep space nebula image (with its far stars), for the graphics card path.</summary>
    internal Bitmap DeepSpaceNebula(Rectangle a, Color accent, out int size)
    {
        EnsureNebula(a, accent);
        size = _nebulaSize;
        return _nebula!;
    }

    void EnsureNebula(Rectangle a, Color accent)
    {
        int size = (int)Math.Ceiling(a.Width * 1.45);
        if (_nebula != null && _nebulaSize == size && _nebulaAccent == accent) return;
        _nebula?.Dispose();
        _nebulaSize = size;
        _nebulaAccent = accent;
        _nebula = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var rnd = new Random(11);
        float c = size / 2f;
        using var g = Graphics.FromImage(_nebula);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(255, 3, 4, 10));

        void Cloud(float x, float y, float rx, float ry, float angle, Color color, int alpha)
        {
            using var path = new GraphicsPath();
            path.AddEllipse(-rx, -ry, 2 * rx, 2 * ry);
            using var brush = new PathGradientBrush(path) { CenterColor = Color.FromArgb(alpha, color), SurroundColors = new[] { Color.FromArgb(0, color) } };
            var st = g.Save();
            g.TranslateTransform(x, y);
            g.RotateTransform(angle);
            g.FillPath(brush, path);
            g.Restore(st);
        }

        // A faint Milky Way band across the middle.
        Cloud(c, c, size * 0.48f, size * 0.12f, -28, Color.FromArgb(200, 210, 255), 55);
        Cloud(c, c, size * 0.34f, size * 0.07f, -28, Color.FromArgb(255, 245, 230), 45);

        // Nebula clouds: the accent color, then toward purple and pink (and a little toward cyan), like real nebula photos.
        Color[] hues = { accent, ShiftHue(accent, 70), ShiftHue(accent, 120), ShiftHue(accent, -25) };
        for (int i = 0; i < 11; i++)
        {
            float dist = (float)((0.10 + rnd.NextDouble() * 0.22) * size); // around the middle, not on it: the numbers stay readable
            double ang = rnd.NextDouble() * Math.PI * 2;
            float rx = size * (0.10f + (float)rnd.NextDouble() * 0.16f);
            float ry = rx * (0.45f + (float)rnd.NextDouble() * 0.5f);
            var hue = hues[i % hues.Length];
            Cloud(c + dist * (float)Math.Cos(ang), c + dist * (float)Math.Sin(ang), rx, ry, (float)(rnd.NextDouble() * 180), hue, i % hues.Length == 3 ? 35 : 55 + rnd.Next(35));
        }
        // Dark dust lanes give the clouds some depth.
        for (int i = 0; i < 5; i++)
        {
            float dist = (float)(rnd.NextDouble() * 0.22 * size);
            double ang = rnd.NextDouble() * Math.PI * 2;
            float rx = size * (0.06f + (float)rnd.NextDouble() * 0.08f);
            Cloud(c + dist * (float)Math.Cos(ang), c + dist * (float)Math.Sin(ang), rx, rx * 0.35f, (float)(rnd.NextDouble() * 180), Color.Black, 120);
        }

        // Far stars, baked in: they turn with the nebula.
        using var star = new SolidBrush(Color.White);
        float k = a.Width / 480f;
        for (int i = 0; i < 420; i++)
        {
            float x = (float)rnd.NextDouble() * size, y = (float)rnd.NextDouble() * size;
            float r = (float)(0.35 + rnd.NextDouble() * rnd.NextDouble() * 1.1) * k;
            int alpha = 60 + rnd.Next(150);
            star.Color = rnd.Next(6) == 0 ? Color.FromArgb(alpha, 255, 220, 190) : Color.FromArgb(alpha, 220, 230, 255);
            g.FillEllipse(star, x - r, y - r, 2 * r, 2 * r);
        }
    }

    static SpaceStar[] MakeNearStars()
    {
        var rnd = new Random(23);
        var stars = new SpaceStar[70];
        for (int i = 0; i < stars.Length; i++)
        {
            bool bright = i < 7;
            stars[i] = new SpaceStar
            {
                X = (float)rnd.NextDouble(),
                Y = (float)rnd.NextDouble(),
                Size = bright ? 1.9f + (float)rnd.NextDouble() : 0.7f + (float)rnd.NextDouble() * 0.9f,
                Phase = (float)(rnd.NextDouble() * Math.PI * 2),
                Speed = 0.8f + (float)rnd.NextDouble() * 2.6f,
                Brightness = bright ? 1f : 0.45f + (float)rnd.NextDouble() * 0.45f,
                Spikes = bright,
            };
        }
        return stars;
    }

    // Every 7 to 12 seconds a short bright streak crosses part of the screen.
    void ShootingStar(Graphics g, Rectangle a, float k, double t)
    {
        if (!ShootingStarAt(a, t, out var tail, out var headAt, out int alpha)) return;
        using var tailBrush = new LinearGradientBrush(tail, new PointF(headAt.X + 0.01f, headAt.Y + 0.01f), Color.FromArgb(0, 255, 255, 255), Color.FromArgb(alpha, 255, 255, 255));
        using var pen = new Pen(tailBrush, 2.2f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, tail, headAt);
        using var head = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        float r = 2.2f * k;
        g.FillEllipse(head, headAt.X - r, headAt.Y - r, 2 * r, 2 * r);
    }

    /// <summary>Where the shooting star is at time <paramref name="t"/>: false when none is visible.</summary>
    internal bool ShootingStarAt(Rectangle a, double t, out PointF tail, out PointF head, out int alpha)
    {
        const double duration = 0.9;
        tail = head = default;
        alpha = 0;
        if (_shootStart < 0 && t >= _nextShoot)
        {
            _shootStart = t;
            double ang = Math.PI * (0.15 + _random.NextDouble() * 0.25) + (_random.Next(2) == 0 ? 0 : Math.PI * 0.5);
            _shootDir = new PointF((float)Math.Cos(ang), (float)Math.Sin(ang));
            _shootFrom = new PointF(a.X + a.Width * (0.2f + (float)_random.NextDouble() * 0.6f), a.Y + a.Height * (0.15f + (float)_random.NextDouble() * 0.35f));
            if (_shootDir.X > 0 == _shootFrom.X > a.X + a.Width / 2f) _shootDir = new PointF(-_shootDir.X, _shootDir.Y); // head toward the middle
        }
        if (_shootStart < 0) return false;
        double p = (t - _shootStart) / duration;
        if (p >= 1 || p < 0)
        {
            _shootStart = -1;
            _nextShoot = t + 7 + _random.NextDouble() * 5;
            return false;
        }
        float travel = a.Width * 0.45f, length = a.Width * 0.16f;
        float hx = _shootFrom.X + _shootDir.X * travel * (float)p, hy = _shootFrom.Y + _shootDir.Y * travel * (float)p;
        head = new PointF(hx, hy);
        tail = new PointF(hx - _shootDir.X * length, hy - _shootDir.Y * length);
        alpha = (int)(255 * Math.Sin(p * Math.PI)); // fades in and out
        return alpha >= 4;
    }

    static Color ShiftHue(Color c, float degrees)
    {
        float h = (c.GetHue() + degrees + 360) % 360, s = c.GetSaturation(), l = c.GetBrightness();
        float q = l < 0.5f ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        float Channel(float t)
        {
            t = (t % 1 + 1) % 1;
            if (t < 1 / 6f) return p + (q - p) * 6 * t;
            if (t < 0.5f) return q;
            if (t < 2 / 3f) return p + (q - p) * (2 / 3f - t) * 6;
            return p;
        }
        float hn = h / 360f;
        return Color.FromArgb(c.A, (int)(Channel(hn + 1 / 3f) * 255), (int)(Channel(hn) * 255), (int)(Channel(hn - 1 / 3f) * 255));
    }
}
