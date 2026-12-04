using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AioScreen;

/// <summary>
/// Draws the Deep space screen with the graphics card (Direct2D): the nebula is uploaded once and turned by the GPU
/// every frame, stars are a few GPU shapes, and the values (drawn by the CPU once a second) are uploaded only when they
/// change. The CPU no longer builds and copies a full image for every frame.
/// Plain COM calls through the vtables, so no extra library is needed.
/// </summary>
internal sealed unsafe class GpuScreen : IDisposable
{
    struct ColorF { public float R, G, B, A; }
    struct Point2F { public float X, Y; }
    struct SizeU { public uint W, H; }
    struct RectF { public float L, T, R, B; }
    struct EllipseF { public Point2F P; public float Rx, Ry; }
    struct Matrix3x2 { public float M11, M12, M21, M22, Dx, Dy; }
    struct PixelFormat2 { public int Format, Alpha; }
    struct RenderTargetProps { public int Type; public PixelFormat2 Format; public float DpiX, DpiY; public int Usage, MinLevel; }
    struct HwndProps { public IntPtr Hwnd; public SizeU Size; public int Present; }
    struct BitmapProps { public PixelFormat2 Format; public float DpiX, DpiY; }
    struct GradientStop { public float Position; public ColorF Color; }
    struct LinearProps { public Point2F Start, End; }

    const int DXGI_FORMAT_B8G8R8A8_UNORM = 87;
    const int ALPHA_PREMULTIPLIED = 1, ALPHA_IGNORE = 3;
    const int PRESENT_IMMEDIATELY = 2;
    const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);

    [DllImport("d2d1.dll")] static extern int D2D1CreateFactory(int type, in Guid iid, IntPtr options, out IntPtr factory);
    static readonly Guid IID_ID2D1Factory = new("06152247-6f50-465a-9245-118bfd3b6007");

    IntPtr _factory, _target, _brush, _stops, _nebula, _overlay;
    Bitmap? _nebulaSource;
    Size _targetSize, _overlaySize;

    public string? Error { get; private set; }

    public GpuScreen()
    {
        int hr = D2D1CreateFactory(0, IID_ID2D1Factory, IntPtr.Zero, out _factory);
        if (hr < 0) throw new COMException("Direct2D is not available", hr);
    }

    static void** V(IntPtr p) => *(void***)p;

    static void Release(ref IntPtr p)
    {
        if (p == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)V(p)[2])(p);
        p = IntPtr.Zero;
    }

    static ColorF Color(Color c, int alpha) => new() { R = c.R / 255f, G = c.G / 255f, B = c.B / 255f, A = alpha / 255f };

    void ReleaseTarget()
    {
        Release(ref _overlay);
        Release(ref _nebula);
        Release(ref _stops);
        Release(ref _brush);
        Release(ref _target);
        _nebulaSource = null;
    }

    bool EnsureTarget(IntPtr hwnd, Size size)
    {
        var px = new SizeU { W = (uint)size.Width, H = (uint)size.Height };
        if (_target != IntPtr.Zero)
        {
            if (size != _targetSize)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, SizeU*, int>)V(_target)[58])(_target, &px);
                _targetSize = size;
            }
            return true;
        }

        var rtp = new RenderTargetProps
        {
            Format = new PixelFormat2 { Format = DXGI_FORMAT_B8G8R8A8_UNORM, Alpha = ALPHA_IGNORE },
            DpiX = 96, DpiY = 96,
        };
        var hp = new HwndProps { Hwnd = hwnd, Size = px, Present = PRESENT_IMMEDIATELY };
        IntPtr target;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, RenderTargetProps*, HwndProps*, IntPtr*, int>)V(_factory)[14])(_factory, &rtp, &hp, &target);
        if (hr < 0)
        {
            Error = $"Direct2D could not draw on the window (0x{hr:X8})";
            return false;
        }
        _target = target;
        _targetSize = size;

        var white = Color(System.Drawing.Color.White, 255);
        IntPtr brush;
        ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void*, IntPtr*, int>)V(_target)[8])(_target, &white, null, &brush);
        _brush = brush;

        var stops = stackalloc GradientStop[2];
        stops[0] = new GradientStop { Position = 0, Color = Color(System.Drawing.Color.White, 0) };
        stops[1] = new GradientStop { Position = 1, Color = Color(System.Drawing.Color.White, 255) };
        IntPtr collection;
        ((delegate* unmanaged[Stdcall]<IntPtr, GradientStop*, uint, int, int, IntPtr*, int>)V(_target)[9])(_target, stops, 2, 0, 0, &collection);
        _stops = collection;
        return true;
    }

    /// <summary>Creates a GPU bitmap from <paramref name="source"/>, or copies it into <paramref name="existing"/> when the size matches.</summary>
    IntPtr Upload(Bitmap source, IntPtr existing, bool sameSize)
    {
        var data = source.LockBits(new Rectangle(Point.Empty, source.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            if (existing != IntPtr.Zero && sameSize)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, void*, void*, uint, int>)V(existing)[10])(existing, null, (void*)data.Scan0, (uint)data.Stride);
                return existing;
            }
            Release(ref existing);
            var props = new BitmapProps { Format = new PixelFormat2 { Format = DXGI_FORMAT_B8G8R8A8_UNORM, Alpha = ALPHA_PREMULTIPLIED }, DpiX = 96, DpiY = 96 };
            var size = new SizeU { W = (uint)source.Width, H = (uint)source.Height };
            IntPtr bitmap;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, SizeU, void*, uint, BitmapProps*, IntPtr*, int>)V(_target)[4])(_target, size, (void*)data.Scan0, (uint)data.Stride, &props, &bitmap);
            if (hr < 0) throw new COMException("Direct2D could not create an image", hr);
            return bitmap;
        }
        finally
        {
            source.UnlockBits(data);
        }
    }

    void SetTransform(Matrix3x2 m) => ((delegate* unmanaged[Stdcall]<IntPtr, Matrix3x2*, void>)V(_target)[30])(_target, &m);

    void SetColor(ColorF c) => ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void>)V(_brush)[8])(_brush, &c);

    void FillEllipse(float x, float y, float r, IntPtr brush)
    {
        var e = new EllipseF { P = new Point2F { X = x, Y = y }, Rx = r, Ry = r };
        ((delegate* unmanaged[Stdcall]<IntPtr, EllipseF*, IntPtr, void>)V(_target)[21])(_target, &e, brush);
    }

    void DrawLine(float x0, float y0, float x1, float y1, IntPtr brush, float width) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, Point2F, Point2F, IntPtr, float, IntPtr, void>)V(_target)[15])(
            _target, new Point2F { X = x0, Y = y0 }, new Point2F { X = x1, Y = y1 }, brush, width, IntPtr.Zero);

    void DrawBitmap(IntPtr bitmap, RectF dest, int interpolation)
    {
        ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, RectF*, float, int, RectF*, void>)V(_target)[26])(_target, bitmap, &dest, 1f, interpolation, null);
    }

    /// <summary>
    /// Draws one frame: the turning nebula, the twinkling stars, the shooting star, then <paramref name="overlay"/> (the values).
    /// False when the graphics card path failed (see <see cref="Error"/>): the caller then goes back to the CPU drawing.
    /// </summary>
    public bool Render(IntPtr hwnd, Size size, BackgroundPainter painter, Color accent, double t, Bitmap overlay, bool overlayChanged)
    {
        try
        {
            if (!EnsureTarget(hwnd, size)) return false;
            var a = new Rectangle(Point.Empty, size);
            float k = a.Width / 480f;

            var nebula = painter.DeepSpaceNebula(a, accent, out int n);
            if (!ReferenceEquals(nebula, _nebulaSource))
            {
                Release(ref _nebula);
                _nebula = Upload(nebula, IntPtr.Zero, false);
                _nebulaSource = nebula;
            }
            if (_overlay == IntPtr.Zero || overlayChanged || overlay.Size != _overlaySize)
            {
                _overlay = Upload(overlay, _overlay, overlay.Size == _overlaySize);
                _overlaySize = overlay.Size;
            }

            ((delegate* unmanaged[Stdcall]<IntPtr, void>)V(_target)[48])(_target);
            var black = Color(System.Drawing.Color.FromArgb(3, 4, 10), 255);
            ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void>)V(_target)[47])(_target, &black);

            // The nebula turns once every 6 minutes, around the middle of the screen (same as the CPU drawing).
            double angle = (t * 1.0 % 360) * Math.PI / 180;
            float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
            SetTransform(new Matrix3x2 { M11 = cos, M12 = sin, M21 = -sin, M22 = cos, Dx = a.Width / 2f, Dy = a.Height / 2f });
            DrawBitmap(_nebula, new RectF { L = -n / 2f, T = -n / 2f, R = n / 2f, B = n / 2f }, 1);
            SetTransform(new Matrix3x2 { M11 = 1, M22 = 1 });

            float spikeWidth = Math.Max(1f, 0.8f * k);
            foreach (var s in painter.NearStars)
            {
                BackgroundPainter.NearStar(s, a, k, t, out float x, out float y, out float r, out int alpha);
                SetColor(Color(System.Drawing.Color.FromArgb(235, 240, 255), alpha));
                FillEllipse(x, y, r, _brush);
                if (s.Spikes)
                {
                    float len = r * 4.5f;
                    SetColor(Color(System.Drawing.Color.FromArgb(220, 230, 255), alpha / 2));
                    DrawLine(x - len, y, x + len, y, _brush, spikeWidth);
                    DrawLine(x, y - len, x, y + len, _brush, spikeWidth);
                }
            }

            if (painter.ShootingStarAt(a, t, out var tail, out var head, out int shootAlpha))
            {
                var lp = new LinearProps { Start = new Point2F { X = tail.X, Y = tail.Y }, End = new Point2F { X = head.X, Y = head.Y } };
                IntPtr gradient;
                if (((delegate* unmanaged[Stdcall]<IntPtr, LinearProps*, void*, IntPtr, IntPtr*, int>)V(_target)[10])(_target, &lp, null, _stops, &gradient) >= 0)
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, float, void>)V(gradient)[4])(gradient, shootAlpha / 255f);
                    DrawLine(tail.X, tail.Y, head.X, head.Y, gradient, 2.2f * k);
                    Release(ref gradient);
                }
                SetColor(Color(System.Drawing.Color.White, shootAlpha));
                FillEllipse(head.X, head.Y, 2.2f * k, _brush);
            }

            DrawBitmap(_overlay, new RectF { L = 0, T = 0, R = overlay.Width, B = overlay.Height }, 0);

            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, ulong*, ulong*, int>)V(_target)[49])(_target, null, null);
            if (hr == D2DERR_RECREATE_TARGET)
            {
                ReleaseTarget(); // graphics driver reset or GPU change: everything is created again at the next frame
                return true;
            }
            if (hr < 0)
            {
                Error = $"Direct2D drawing failed (0x{hr:X8})";
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            Error = "Direct2D drawing failed: " + e.Message;
            return false;
        }
    }

    public void Dispose()
    {
        ReleaseTarget();
        Release(ref _factory);
    }
}
