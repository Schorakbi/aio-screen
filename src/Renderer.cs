using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using AioScreen.Sensors;

namespace AioScreen;

/// <summary>Draws the AIO screen. Layouts are designed on 480x480 and scaled.</summary>
internal sealed class Renderer
{
    static readonly string ValueFamily = FontFamily.Families.Any(f => f.Name == "Bahnschrift") ? "Bahnschrift" : "Segoe UI";
    const string LabelFamily = "Segoe UI";

    static readonly Color Warm = ColorTranslator.FromHtml("#FFB74D");
    static readonly Color Hot = ColorTranslator.FromHtml("#EF5350");

    // ---- smooth gauges -------------------------------------------------------------------------

    readonly Dictionary<string, double> _shown = new();
    bool _easing;

    /// <summary>When true, rings and bars glide toward new values over a few frames.</summary>
    public bool Smooth { get; set; }

    /// <summary>True if the last frame still had a gauge moving toward its value (keep drawing frames).</summary>
    public bool IsEasing => _easing;

    double Ease(string key, double target)
    {
        target = Math.Clamp(target, 0, 1);
        if (!Smooth || !_shown.TryGetValue(key, out var v))
        {
            _shown[key] = target;
            return target;
        }
        v += (target - v) * 0.2;
        if (Math.Abs(target - v) < 0.002) v = target;
        else _easing = true;
        _shown[key] = v;
        return v;
    }

    // ---- frame ---------------------------------------------------------------------------------

    public void BeginFrame(Graphics g)
    {
        _easing = false;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.InterpolationMode = InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
    }

    readonly BackgroundPainter _painter = new();
    public BackgroundPainter Painter => _painter;

    /// <summary>Background color, then the chosen image/GIF or built-in background. <paramref name="time"/> drives animations.</summary>
    public void DrawBackground(Graphics g, Rectangle area, AppSettings s, Image? image, double time)
    {
        if (!BackgroundPainter.IsOpaque(s.Background)) // an opaque background covers it all anyway
        {
            using var bg = new SolidBrush(ParseColor(s.BackgroundColor, Color.Black));
            g.FillRectangle(bg, area);
        }
        if (s.Background == BackgroundKind.Image)
        {
            if (image == null) return;
            DrawCover(g, image, area);
            int alpha = Math.Clamp(s.BackgroundDimPercent, 0, 95) * 255 / 100;
            using var dim = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            g.FillRectangle(dim, area);
            return;
        }
        _painter.Draw(g, area, s.Background, ParseColor(s.AccentColor, Color.DeepSkyBlue), time);
    }

    /// <summary>A whole frame (background + values). Used by the self-test; the live screen draws the parts itself.</summary>
    public void Draw(Graphics g, Rectangle area, AppSettings s, IReadOnlyList<Reading> items, Image? background, double time = 0)
    {
        BeginFrame(g);
        DrawBackground(g, area, s, background, time);
        DrawForeground(g, area, s, items);
    }

    /// <summary>Everything except the background, for every layout except the animated part of the carousel.</summary>
    public void DrawForeground(Graphics g, Rectangle area, AppSettings s, IReadOnlyList<Reading> items)
    {
        var accent = ParseColor(s.AccentColor, Color.DeepSkyBlue);
        if (s.Layout is ScreenLayout.Media or ScreenLayout.Custom) return; // drawn by ScreenForm / DrawCustom

        if (items.Count == 0)
        {
            using var f = new Font(LabelFamily, 20, FontStyle.Regular, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("Choose what to show\nin Settings", f, Brushes.White, area, sf);
            return;
        }

        // One value (or the carousel's current one): it gets the whole screen.
        if (items.Count == 1 || s.Layout == ScreenLayout.Carousel)
        {
            DrawSoloLayer(g, area, s, items[0]);
            if (s.Layout == ScreenLayout.Carousel) DrawDots(g, area, items.Count, 0, accent);
            return;
        }

        if (s.Layout == ScreenLayout.Ring)
        {
            DrawRing(g, area, items, accent);
            return;
        }

        // On the round P13 screen the corners are hidden: fit square layouts inside the circle.
        var box = s.RoundScreen ? InscribedSquare(area) : area;
        if (s.Layout == ScreenLayout.Focus) DrawFocus(g, box, items, accent);
        else DrawGrid(g, box, items, accent);
    }

    // ---- full-screen single value (also each carousel page) -------------------------------------

    /// <summary>One value over the whole round screen, in the chosen style. No background.</summary>
    public void DrawSoloLayer(Graphics g, Rectangle area, AppSettings s, Reading rd) =>
        DrawSolo(g, area, s.SoloStyle, ParseColor(s.AccentColor, Color.DeepSkyBlue), rd);

    /// <summary>One value in a full-screen style, scaled into the square centered in <paramref name="area"/>.</summary>
    void DrawSolo(Graphics g, RectangleF area, SoloStyle style, Color accent, Reading rd, string? easeKey = null)
    {
        var (k, ox, oy) = Scale(area);
        RectangleF R(float x, float y, float w, float h) => new(ox + x * k, oy + y * k, w * k, h * k);
        double? frac = rd.Fraction is double t ? Ease(easeKey ?? rd.Label, t) : null;

        switch (style)
        {
            case SoloStyle.ThinRing:
            {
                // A fine full circle along the edge, filling clockwise from the top.
                float thin = 9 * k, edge = 10 * k;
                var circle = new RectangleF(ox + edge + thin / 2, oy + edge + thin / 2, 480 * k - 2 * edge - thin, 480 * k - 2 * edge - thin);
                using (var track = new Pen(Color.FromArgb(frac is null ? 90 : 40, frac is null ? accent : Color.White), thin))
                    g.DrawEllipse(track, circle);
                if (frac is double f && f > 0.002)
                {
                    using var bar = new Pen(Severity(rd, f, accent), thin) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawArc(bar, circle, -90, (float)(360 * f));
                }
                DrawLabelAndValue(g, R(40, 92, 400, 296), rd, labelScale: 0.13f);
                return;
            }
            case SoloStyle.Bar:
            {
                DrawLabelAndValue(g, R(40, 86, 400, 270), rd, labelScale: 0.14f);
                if (frac is double f)
                {
                    var track = R(110, 372, 260, 14);
                    using (var tp = Rounded(track, track.Height / 2))
                    using (var tb = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
                        g.FillPath(tb, tp);
                    float w = (float)(track.Width * f);
                    if (w >= track.Height)
                    {
                        using var fp = Rounded(new RectangleF(track.X, track.Y, w, track.Height), track.Height / 2);
                        using var fb = new SolidBrush(Severity(rd, f, accent));
                        g.FillPath(fb, fp);
                    }
                }
                return;
            }
            case SoloStyle.Fill:
            {
                // The circle fills with color from the bottom, like a liquid level.
                var circle = new RectangleF(ox + 6 * k, oy + 6 * k, 468 * k, 468 * k);
                if (frac is double f && f > 0.002)
                {
                    using var clip = new GraphicsPath();
                    clip.AddEllipse(circle);
                    var state = g.Save();
                    g.SetClip(clip, CombineMode.Intersect);
                    var color = Severity(rd, f, accent);
                    float level = circle.Bottom - (float)(f * circle.Height);
                    float amp = 7 * k, period = 160 * k;
                    using var liquid = new GraphicsPath();
                    var pts = new List<PointF>();
                    for (float x = circle.Left; x <= circle.Right + 4 * k; x += 4 * k)
                        pts.Add(new PointF(x, level + amp * (float)Math.Sin((x - circle.Left) / period * 2 * Math.PI)));
                    liquid.AddLines(pts.ToArray());
                    liquid.AddLine(circle.Right + 4 * k, circle.Bottom + 4 * k, circle.Left, circle.Bottom + 4 * k);
                    liquid.CloseFigure();
                    using (var fill = new SolidBrush(Color.FromArgb(105, color)))
                        g.FillPath(fill, liquid);
                    using (var surface = new Pen(Color.FromArgb(220, color), 3 * k))
                        g.DrawLines(surface, pts.ToArray());
                    g.Restore(state);
                }
                using (var edge = new Pen(Color.FromArgb(frac is null ? 90 : 45, frac is null ? accent : Color.White), 3 * k))
                    g.DrawEllipse(edge, circle);
                DrawLabelAndValue(g, R(40, 92, 400, 296), rd, labelScale: 0.13f);
                return;
            }
            case SoloStyle.Stacked:
                DrawStacked(g, R(40, 56, 400, 368), rd);
                return;
            case SoloStyle.NumberOnly:
                DrawLabelAndValue(g, R(28, 80, 424, 320), rd, labelScale: 0.12f);
                return;
        }

        // SoloStyle.Arc: thick 270° gauge along the edge.
        float inset = 14 * k, thick = 22 * k;
        var ring = new RectangleF(ox + inset + thick / 2, oy + inset + thick / 2, 480 * k - 2 * inset - thick, 480 * k - 2 * inset - thick);
        if (frac is double arcFrac)
        {
            using (var track = new Pen(Color.FromArgb(45, 255, 255, 255), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(track, ring, 135, 270);
            float sweep = (float)(270 * arcFrac);
            if (sweep > 0.5f)
            {
                using var bar = new Pen(Severity(rd, arcFrac, accent), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(bar, ring, 135, sweep);
            }
        }
        else
        {
            // Values without a range (clock, clock speeds, network...): a thin decorative circle.
            using var thin = new Pen(Color.FromArgb(90, accent), 3 * k);
            g.DrawEllipse(thin, ring);
        }

        DrawLabelAndValue(g, R(56, 100, 368, 256), rd, labelScale: 0.15f);
    }

    /// <summary>Carousel position dots at the bottom of the circle.</summary>
    public static void DrawDots(Graphics g, Rectangle area, int count, int active, Color accent)
    {
        if (count < 2) return;
        var (k, ox, oy) = Scale(area);
        float r = 4.5f * k, gap = 16 * k;
        float x0 = ox + 240 * k - (count - 1) * gap / 2;
        float cy = oy + 438 * k;
        using var on = new SolidBrush(accent);
        using var off = new SolidBrush(Color.FromArgb(80, 255, 255, 255));
        for (int i = 0; i < count; i++)
            g.FillEllipse(i == active ? on : off, x0 + i * gap - r, cy - r, 2 * r, 2 * r);
    }

    /// <summary>One frame of a carousel transition between two pre-drawn pages, <paramref name="progress"/> from 0 to 1.</summary>
    public static void Composite(Graphics g, Rectangle area, Bitmap from, Bitmap to, TransitionKind kind, double progress)
    {
        double p = Math.Clamp(progress, 0, 1);
        double e = p < 0.5 ? 4 * p * p * p : 1 - Math.Pow(-2 * p + 2, 3) / 2; // ease in-out
        float w = area.Width, h = area.Height;
        float ef = (float)e;
        switch (kind)
        {
            case TransitionKind.Slide:      // sideways, like swiping cards
                g.DrawImage(from, area.X - ef * w, area.Y, w, h);
                g.DrawImage(to, area.X + w - ef * w, area.Y, w, h);
                break;
            case TransitionKind.SlideUp:    // upward
                g.DrawImage(from, area.X, area.Y - ef * h, w, h);
                g.DrawImage(to, area.X, area.Y + h - ef * h, w, h);
                break;
            case TransitionKind.Fade:
                Transformed(g, from, area, 1 - e, 1, 1, 0);
                Transformed(g, to, area, e, 1, 1, 0);
                break;
            case TransitionKind.Zoom:
                Transformed(g, from, area, 1 - e, 1 + 0.15f * ef, 1 + 0.15f * ef, 0);
                Transformed(g, to, area, e, 0.85f + 0.15f * ef, 0.85f + 0.15f * ef, 0);
                break;
            case TransitionKind.Flip:       // turns like a card: the old page narrows, the new one widens
                if (e < 0.5) Transformed(g, from, area, 1, 1 - 2 * ef, 1, 0);
                else Transformed(g, to, area, 1, 2 * ef - 1, 1, 0);
                break;
            case TransitionKind.Circle:     // the new page grows from the center in a circle
            {
                float r = ef * (float)Math.Sqrt(w * w + h * h) / 2;
                using var clip = new GraphicsPath();
                clip.AddEllipse(area.X + w / 2 - r, area.Y + h / 2 - r, 2 * r, 2 * r);
                var state = g.Save();
                g.SetClip(clip, CombineMode.Exclude);   // old page only outside the circle
                g.DrawImage(from, area);
                g.Restore(state);
                state = g.Save();
                g.SetClip(clip, CombineMode.Intersect); // new page only inside it
                g.DrawImage(to, area);
                g.Restore(state);
                break;
            }
            case TransitionKind.Spin:       // the old page turns away and shrinks, the new one turns in
                Transformed(g, from, area, 1 - e, 1 - 0.3f * ef, 1 - 0.3f * ef, -120 * ef);
                Transformed(g, to, area, e, 0.7f + 0.3f * ef, 0.7f + 0.3f * ef, 120 * (1 - ef));
                break;
            default:
                g.DrawImage(to, area);
                break;
        }
    }

    /// <summary>Draws an image centered on <paramref name="area"/>, scaled, rotated and see-through.</summary>
    static void Transformed(Graphics g, Image img, Rectangle area, double alpha, float scaleX, float scaleY, float angle)
    {
        if (alpha <= 0.01 || scaleX <= 0.01f || scaleY <= 0.01f) return;
        var state = g.Save();
        g.TranslateTransform(area.X + area.Width / 2f, area.Y + area.Height / 2f);
        if (angle != 0) g.RotateTransform(angle);
        g.ScaleTransform(scaleX, scaleY);
        var dest = new Rectangle(-area.Width / 2, -area.Height / 2, area.Width, area.Height);
        if (alpha >= 0.99)
        {
            g.DrawImage(img, dest);
        }
        else
        {
            using var attrs = new ImageAttributes();
            attrs.SetColorMatrix(new ColorMatrix { Matrix33 = (float)alpha });
            g.DrawImage(img, dest, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, attrs);
        }
        g.Restore(state);
    }

    /// <summary>A small rounded label near the bottom of the circle (Media mode overlay).</summary>
    public static void DrawPill(Graphics g, Rectangle area, Reading rd)
    {
        var (k, ox, oy) = Scale(area);
        string text = (rd.Label == "Time" ? "" : rd.Label.ToUpperInvariant() + "  ") + rd.Value + (rd.Unit.Length > 0 ? " " + rd.Unit : "");
        using var font = new Font(LabelFamily, 24 * k, FontStyle.Bold, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        float w = Math.Min(size.Width + 30 * k, 300 * k), h = size.Height + 10 * k;
        var r = new RectangleF(ox + 240 * k - w / 2, oy + 425 * k - h, w, h);
        using (var path = Rounded(r, h / 2))
        using (var bg = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
            g.FillPath(bg, path);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(text, font, Brushes.White, r, sf);
    }

    public static void DrawMessage(Graphics g, Rectangle area, string text)
    {
        var (k, _, _) = Scale(area);
        using var f = new Font(LabelFamily, 20 * k, FontStyle.Regular, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, f, Brushes.White, RectangleF.Inflate(area, -60 * k, -60 * k), sf);
    }

    // ---- Custom: boxes placed by the user -------------------------------------------------------

    /// <summary>Maps a box from 480x480 design pixels into <paramref name="area"/>.</summary>
    public static RectangleF ToScreen(RectangleF box, Rectangle area)
    {
        var (k, ox, oy) = Scale(area);
        return new RectangleF(ox + box.X * k, oy + box.Y * k, box.Width * k, box.Height * k);
    }

    /// <summary>Maps a point of <paramref name="area"/> back to 480x480 design pixels.</summary>
    public static PointF ToDesign(PointF p, Rectangle area)
    {
        var (k, ox, oy) = Scale(area);
        return new PointF((p.X - ox) / k, (p.Y - oy) / k);
    }

    /// <summary>One page of the Custom layout: every box in order, later boxes on top. No background.</summary>
    public void DrawCustom(Graphics g, Rectangle area, AppSettings s, int page, Func<string, Reading> get, Func<string, Image?> image)
    {
        var boxes = page >= 0 && page < s.CustomPages.Count ? s.CustomPages[page] : null;
        if (boxes is not { Count: > 0 })
        {
            DrawMessage(g, area, "Empty page:\nadd boxes in the layout editor");
            return;
        }
        var accent = ParseColor(s.AccentColor, Color.DeepSkyBlue);
        for (int i = 0; i < boxes.Count; i++)
            DrawBox(g, area, boxes[i], page * 1000 + i, accent, get, image);
    }

    public void DrawBox(Graphics g, Rectangle area, CustomBox b, int index, Color accent, Func<string, Reading> get, Func<string, Image?> image)
    {
        var r = ToScreen(b.Bounds, area);
        if (r.Width < 2 || r.Height < 2) return;
        Color? color = b.Color is null ? null : ParseColor(b.Color, accent);
        switch (b.Kind)
        {
            case BoxKind.Text:
                DrawText(g, r, b.Text, color ?? Color.White);
                return;
            case BoxKind.Image:
                var img = b.ImagePath is null ? null : image(b.ImagePath);
                if (img != null) DrawContain(g, img, r);
                return;
        }

        var rd = get(b.Metric);
        var c = color ?? accent;
        string key = "box" + index; // each box glides on its own, even two boxes showing the same value
        switch (b.Style)
        {
            case BoxStyle.Arc: DrawSolo(g, r, SoloStyle.Arc, c, rd, key); break;
            case BoxStyle.ThinRing: DrawSolo(g, r, SoloStyle.ThinRing, c, rd, key); break;
            case BoxStyle.Fill: DrawSolo(g, r, SoloStyle.Fill, c, rd, key); break;
            case BoxStyle.Card: DrawTile(g, r, rd, c, key, card: true); break;
            case BoxStyle.Bar: DrawTile(g, r, rd, c, key, card: false); break;
            case BoxStyle.NumberOnly: DrawValue(g, r, rd.Value, rd.Unit, rd.Available); break;
            case BoxStyle.Stacked: DrawStacked(g, r, rd); break;
            default: DrawLabelAndValue(g, r, rd, labelScale: 0.22f); break;
        }
    }

    /// <summary>Free text, as big as fits the box (several lines allowed).</summary>
    static void DrawText(Graphics g, RectangleF r, string text, Color color)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        int lines = text.Split('\n').Length;
        float size = r.Height * 0.85f / lines;
        Font font = new(LabelFamily, Math.Max(6, size), FontStyle.Bold, GraphicsUnit.Pixel);
        for (int i = 0; i < 40 && size > 6; i++)
        {
            var m = g.MeasureString(text, font, new SizeF(r.Width, 100000), sf);
            bool oneLineEach = g.MeasureString(text, font, PointF.Empty, sf).Width <= r.Width * 1.001f;
            if (m.Height <= r.Height && oneLineEach) break;
            size *= 0.92f;
            font.Dispose();
            font = new Font(LabelFamily, Math.Max(6, size), FontStyle.Bold, GraphicsUnit.Pixel);
        }
        using var _ = font;
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, r, sf);
    }

    /// <summary>Draws an image as big as fits inside <paramref name="r"/>, keeping its proportions (nothing cut).</summary>
    public static void DrawContain(Graphics g, Image img, RectangleF r)
    {
        float scale = Math.Min(r.Width / img.Width, r.Height / img.Height);
        float w = img.Width * scale, h = img.Height * scale;
        g.DrawImage(img, r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h);
    }

    // ---- Ring: made for the round screen --------------------------------------------------------

    /// <summary>
    /// The first value as a ring around the edge with its number in the middle,
    /// the second value on top, up to three more in a row underneath.
    /// </summary>
    void DrawRing(Graphics g, Rectangle area, IReadOnlyList<Reading> items, Color accent)
    {
        var (k, ox, oy) = Scale(area);
        RectangleF R(float x, float y, float w, float h) => new(ox + x * k, oy + y * k, w * k, h * k);

        var hero = items[0];
        float inset = 14 * k, thick = 20 * k;
        var ring = new RectangleF(ox + inset + thick / 2, oy + inset + thick / 2, 480 * k - 2 * inset - thick, 480 * k - 2 * inset - thick);
        using (var track = new Pen(Color.FromArgb(45, 255, 255, 255), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(track, ring, 135, 270);
        if (hero.Fraction is double target)
        {
            double frac = Ease(hero.Label, target);
            float sweep = (float)(270 * frac);
            if (sweep > 0.5f)
            {
                using var bar = new Pen(Severity(hero, frac, accent), thick) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(bar, ring, 135, sweep);
            }
        }

        var rest = items.Skip(2).Take(3).ToList();
        DrawLabelAndValue(g, R(150, 66, 180, 66), items[1], labelScale: 0.2f);
        // With nothing underneath, the main value can use more room.
        DrawLabelAndValue(g, rest.Count == 0 ? R(80, 136, 320, 204) : R(95, 136, 290, 154), hero, labelScale: rest.Count == 0 ? 0.15f : 0.16f);
        if (rest.Count == 0) return;

        using (var line = new Pen(Color.FromArgb(45, 255, 255, 255), Math.Max(1, k)))
            g.DrawLine(line, ox + 140 * k, oy + 296 * k, ox + 340 * k, oy + 296 * k);
        var row = R(95, 304, 290, 72);
        float cw = row.Width / rest.Count;
        for (int i = 0; i < rest.Count; i++)
        {
            var cell = new RectangleF(row.X + i * cw, row.Y, cw, row.Height);
            DrawLabelAndValue(g, RectangleF.Inflate(cell, -4 * k, 0), rest[i], labelScale: 0.2f);
        }
    }

    // ---- Focus and Grid -------------------------------------------------------------------------

    // One big value with a ring gauge on top, the others in tiles underneath.
    void DrawFocus(Graphics g, Rectangle area, IReadOnlyList<Reading> items, Color accent)
    {
        const float pad = 14;
        var rest = items.Skip(1).Take(6).ToList();
        float topHeight = rest.Count == 0 ? area.Height - 2 * pad : area.Height * 0.62f;
        var top = new RectangleF(area.X + pad, area.Y + pad, area.Width - 2 * pad, topHeight - pad);
        DrawHero(g, top, items[0], accent);

        if (rest.Count == 0) return;
        var bottom = RectangleF.FromLTRB(area.X + pad, top.Bottom + pad, area.Right - pad, area.Bottom - pad);
        int rows = rest.Count <= 3 ? 1 : 2;
        int cols = (int)Math.Ceiling(rest.Count / (double)rows);
        LayoutTiles(g, bottom, rest, rows, cols, 10, accent);
    }

    void DrawGrid(Graphics g, Rectangle area, IReadOnlyList<Reading> items, Color accent)
    {
        const float pad = 14;
        int n = items.Count;
        int cols = n <= 1 ? 1 : n <= 4 ? 2 : 3;
        int rows = (int)Math.Ceiling(n / (double)cols);
        var inner = new RectangleF(area.X + pad, area.Y + pad, area.Width - 2 * pad, area.Height - 2 * pad);
        LayoutTiles(g, inner, items, rows, cols, 12, accent);
    }

    void LayoutTiles(Graphics g, RectangleF box, IReadOnlyList<Reading> items, int rows, int cols, float gap, Color accent)
    {
        float cellW = (box.Width - gap * (cols - 1)) / cols;
        float cellH = (box.Height - gap * (rows - 1)) / rows;
        for (int i = 0; i < items.Count; i++)
        {
            int row = i / cols;
            int col = i % cols;
            int inThisRow = Math.Min(cols, items.Count - row * cols);
            float rowOffset = (cols - inThisRow) * (cellW + gap) / 2; // center an incomplete last row
            var r = new RectangleF(box.X + rowOffset + col * (cellW + gap), box.Y + row * (cellH + gap), cellW, cellH);
            DrawTile(g, r, items[i], accent);
        }
    }

    void DrawHero(Graphics g, RectangleF r, Reading rd, Color accent)
    {
        float size = Math.Min(r.Width, r.Height);
        var ring = new RectangleF(r.X + (r.Width - size) / 2, r.Y + (r.Height - size) / 2, size, size);

        if (rd.Fraction is double target)
        {
            double frac = Ease(rd.Label, target);
            float thickness = size * 0.075f;
            var arc = RectangleF.Inflate(ring, -thickness / 2, -thickness / 2);
            using var track = new Pen(Color.FromArgb(45, 255, 255, 255), thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(track, arc, 135, 270);
            float sweep = (float)(270 * frac);
            if (sweep > 0.5f)
            {
                using var bar = new Pen(Severity(rd, frac, accent), thickness) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawArc(bar, arc, 135, sweep);
            }
            DrawLabelAndValue(g, RectangleF.Inflate(ring, -size * 0.2f, -size * 0.2f), rd, labelScale: 0.13f);
        }
        else
        {
            DrawLabelAndValue(g, RectangleF.Inflate(r, -8, -8), rd, labelScale: 0.1f);
        }
    }

    void DrawTile(Graphics g, RectangleF r, Reading rd, Color accent, string? easeKey = null, bool card = true)
    {
        if (card)
        {
            using var path = Rounded(r, Math.Min(r.Width, r.Height) * 0.12f);
            using var cardBrush = new SolidBrush(Color.FromArgb(38, 255, 255, 255));
            g.FillPath(cardBrush, path);
        }

        float p = Math.Max(8, Math.Min(r.Width, r.Height) * 0.09f);
        float barH = rd.Fraction is null ? 0 : Math.Max(5, r.Height * 0.055f);
        var content = RectangleF.FromLTRB(r.X + p, r.Y + p * 0.8f, r.Right - p, r.Bottom - p - (barH > 0 ? barH + p * 0.5f : 0));
        DrawLabelAndValue(g, content, rd, labelScale: 0.2f);

        if (rd.Fraction is double target)
        {
            double frac = Ease(easeKey ?? rd.Label, target);
            var track = new RectangleF(r.X + p, r.Bottom - p - barH, r.Width - 2 * p, barH);
            using (var tp = Rounded(track, barH / 2))
            using (var tb = new SolidBrush(Color.FromArgb(50, 255, 255, 255)))
                g.FillPath(tb, tp);
            float w = (float)(track.Width * frac);
            if (w >= barH)
            {
                using var fp = Rounded(new RectangleF(track.X, track.Y, w, barH), barH / 2);
                using var fb = new SolidBrush(Severity(rd, frac, accent));
                g.FillPath(fb, fp);
            }
        }
    }

    // ---- text -----------------------------------------------------------------------------------

    // Label on top (small, dimmed), value centered underneath, unit after the value.
    static void DrawLabelAndValue(Graphics g, RectangleF r, Reading rd, float labelScale)
    {
        float labelPx = Math.Clamp(r.Height * labelScale, 10, 44);
        string label = rd.Label.ToUpperInvariant();
        var labelFont = new Font(LabelFamily, labelPx, FontStyle.Bold, GraphicsUnit.Pixel);
        // Shrink long labels ("CPU CLOCK", "DOWNLOAD") until they fit instead of cutting them.
        while (labelPx > 9 && g.MeasureString(label, labelFont).Width > r.Width)
        {
            labelFont.Dispose();
            labelPx -= 1;
            labelFont = new Font(LabelFamily, labelPx, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        using var _ = labelFont;
        using var labelBrush = new SolidBrush(Color.FromArgb(195, 255, 255, 255));
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(label, labelFont, labelBrush, r, center);

        var valueBox = RectangleF.FromLTRB(r.X, r.Y + labelPx * 1.25f, r.Right, r.Bottom);
        DrawValue(g, valueBox, rd.Value, rd.Unit, rd.Available);
    }

    static void DrawValue(Graphics g, RectangleF box, string value, string unit, bool available)
    {
        if (box.Width < 4 || box.Height < 4) return;
        var fmt = StringFormat.GenericTypographic;
        float size = box.Height * 0.9f;
        SizeF vs = default, us = default;
        float gap = 0;
        Font? vf = null, uf = null;
        string template = value;
        for (int i = 0; i < 40; i++)
        {
            vf?.Dispose();
            uf?.Dispose();
            vf = new Font(ValueFamily, size, FontStyle.Regular, GraphicsUnit.Pixel);
            uf = new Font(LabelFamily, Math.Max(8, size * 0.34f), FontStyle.Regular, GraphicsUnit.Pixel);
            // Sized for the widest digits: 37 and 38 get the same size (only the number of digits matters).
            template = SizingTemplate(g, value, vf);
            vs = g.MeasureString(template, vf, PointF.Empty, fmt);
            us = unit.Length > 0 ? g.MeasureString(unit, uf, PointF.Empty, fmt) : SizeF.Empty;
            gap = unit.Length > 0 ? size * 0.08f : 0;
            if (vs.Width + gap + us.Width <= box.Width * 0.94f && vs.Height <= box.Height) break;
            size *= 0.9f;
            if (size < 8) break;
        }

        float y = box.Y + (box.Height - vs.Height) / 2;
        vs.Width = g.MeasureString(value, vf!, PointF.Empty, fmt).Width; // the real number, centered
        float total = vs.Width + gap + us.Width;
        float x = box.X + (box.Width - total) / 2;
        using var vb = new SolidBrush(available ? Color.White : Color.FromArgb(120, 255, 255, 255));
        g.DrawString(value, vf!, vb, x, y, fmt);
        if (unit.Length > 0)
        {
            using var ub = new SolidBrush(Color.FromArgb(185, 255, 255, 255));
            g.DrawString(unit, uf!, ub, x + vs.Width + gap, y + vs.Height - us.Height - vs.Height * 0.08f, fmt);
        }
        vf?.Dispose();
        uf?.Dispose();
    }

    static readonly Dictionary<string, char> WidestDigit = new();

    /// <summary>The value with every digit replaced by the font's widest digit, to size text that must not jump when digits change.</summary>
    static string SizingTemplate(Graphics g, string value, Font f)
    {
        string key = f.Name + "|" + f.Style;
        if (!WidestDigit.TryGetValue(key, out char widest))
        {
            float best = -1;
            for (char c = '0'; c <= '9'; c++)
            {
                float w = g.MeasureString(new string(c, 4), f, PointF.Empty, StringFormat.GenericTypographic).Width;
                if (w > best) { best = w; widest = c; }
            }
            WidestDigit[key] = widest;
        }
        var chars = value.ToCharArray();
        for (int i = 0; i < chars.Length; i++) if (char.IsDigit(chars[i])) chars[i] = widest;
        return new string(chars);
    }

    // ---- Stacked: like MSI EZ Display. "GPU" / "Temp" / spaced number / unit underneath ------------

    const string StackedValueFamily = "Segoe UI Semibold";

    /// <summary>Label on one or two lines ("GPU" then "Temp"), the number with spaced digits, the unit centered below.</summary>
    static void DrawStacked(Graphics g, RectangleF r, Reading rd)
    {
        if (r.Width < 8 || r.Height < 8) return;
        string label = rd.Label;
        int space = label.IndexOf(' ');
        string top = space > 0 ? label[..space] : label;
        string bottom = space > 0 ? char.ToUpperInvariant(label[space + 1]) + label[(space + 2)..] : "";

        float h = r.Height;
        float topH = h * 0.15f, bottomH = bottom.Length > 0 ? h * 0.115f : 0, valueH = h * 0.36f, unitH = rd.Unit.Length > 0 ? h * 0.12f : 0;
        float gap = h * 0.045f;
        float total = topH + bottomH + gap + valueH + (unitH > 0 ? gap + unitH : 0);
        float y = r.Y + (h - total) / 2;
        int alpha = rd.Available ? 255 : 120;

        DrawCentered(g, top, LabelFamily, new RectangleF(r.X, y, r.Width, topH), alpha);
        y += topH;
        if (bottomH > 0)
        {
            DrawCentered(g, bottom, LabelFamily, new RectangleF(r.X, y, r.Width, bottomH), alpha);
            y += bottomH;
        }
        y += gap;
        DrawSpaced(g, rd.Value, new RectangleF(r.X, y, r.Width, valueH), alpha);
        y += valueH + gap;
        if (unitH > 0) DrawCentered(g, rd.Unit, LabelFamily, new RectangleF(r.X, y, r.Width, unitH), alpha);
    }

    /// <summary>One line of text, as tall as the row allows (narrower if needed), centered.</summary>
    static void DrawCentered(Graphics g, string text, string family, RectangleF row, int alpha)
    {
        var fmt = StringFormat.GenericTypographic;
        float px = row.Height * 1.25f; // em size; the letters themselves are about 75 % of it
        Font font = new(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font, PointF.Empty, fmt);
        if (size.Width > row.Width * 0.92f)
        {
            px *= row.Width * 0.92f / size.Width;
            font.Dispose();
            font = new Font(family, px, FontStyle.Regular, GraphicsUnit.Pixel);
            size = g.MeasureString(text, font, PointF.Empty, fmt);
        }
        using var _ = font;
        using var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        g.DrawString(text, font, brush, row.X + (row.Width - size.Width) / 2, row.Y + (row.Height - size.Height) / 2, fmt);
    }

    /// <summary>The number with wide letter spacing ("3 7"), sized by its number of digits only.</summary>
    static void DrawSpaced(Graphics g, string value, RectangleF row, int alpha)
    {
        var fmt = StringFormat.GenericTypographic;
        float px = row.Height * 1.3f;
        Font font = new(StackedValueFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
        float Width(string s, Font f) => s.Sum(c => g.MeasureString(c.ToString(), f, PointF.Empty, fmt).Width) + Math.Max(0, s.Length - 1) * f.Size * 0.18f;
        string template = SizingTemplate(g, value, font);
        float w = Width(template, font);
        if (w > row.Width * 0.92f)
        {
            px *= row.Width * 0.92f / w;
            font.Dispose();
            font = new Font(StackedValueFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
        }
        using var _ = font;
        float realWidth = Width(value, font);
        float height = g.MeasureString("0", font, PointF.Empty, fmt).Height;
        float x = row.X + (row.Width - realWidth) / 2, y = row.Y + (row.Height - height) / 2;
        using var brush = new SolidBrush(Color.FromArgb(alpha, 255, 255, 255));
        foreach (char c in value)
        {
            var s = c.ToString();
            g.DrawString(s, font, brush, x, y, fmt);
            x += g.MeasureString(s, font, PointF.Empty, fmt).Width + font.Size * 0.18f;
        }
    }

    // ---- helpers --------------------------------------------------------------------------------

    /// <summary>Scale factor and origin of the 480x480 design square inside <paramref name="area"/>.</summary>
    static (float k, float ox, float oy) Scale(RectangleF area)
    {
        float size = Math.Min(area.Width, area.Height);
        return (size / 480f, area.X + (area.Width - size) / 2, area.Y + (area.Height - size) / 2);
    }

    static Rectangle InscribedSquare(Rectangle area)
    {
        int d = Math.Min(area.Width, area.Height);
        int side = (int)(d / Math.Sqrt(2) * 1.02); // the screen's border hides a few pixels, so slightly bigger is fine
        return new Rectangle(area.X + (area.Width - side) / 2, area.Y + (area.Height - side) / 2, side, side);
    }

    /// <summary>Paints black outside the circle, to preview what the round screen really shows.</summary>
    public static void MaskRound(Graphics g, Rectangle area)
    {
        using var path = new GraphicsPath(FillMode.Alternate);
        path.AddRectangle(area);
        path.AddEllipse(area);
        g.FillPath(Brushes.Black, path);
    }

    static Color Severity(Reading rd, double fraction, Color accent) =>
        rd.LowIsBad
            ? fraction <= 0.2 ? Hot : fraction <= 0.4 ? Warm : accent
            : fraction >= 0.9 ? Hot : fraction >= 0.75 ? Warm : accent;

    /// <summary>Draws an image so it fills <paramref name="area"/> (keeps proportions, crops the overflow).</summary>
    public static void DrawCover(Graphics g, Image img, Rectangle area)
    {
        float scale = Math.Max(area.Width / (float)img.Width, area.Height / (float)img.Height);
        float w = img.Width * scale, h = img.Height * scale;
        g.DrawImage(img, area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Color ParseColor(string? html, Color fallback)
    {
        try { return string.IsNullOrWhiteSpace(html) ? fallback : ColorTranslator.FromHtml(html); }
        catch { return fallback; }
    }
}
