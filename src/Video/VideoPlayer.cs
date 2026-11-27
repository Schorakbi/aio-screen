using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AioScreen.Video;

/// <summary>
/// Plays a video file in a loop on a background thread with Windows' own decoder, on the graphics card when possible
/// (no sound: the AIO has no speakers). Frames keep the video's own pace; late frames are dropped rather than slowing down.
/// </summary>
internal sealed class VideoPlayer : IDisposable
{
    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
    static extern void CopyMemory(IntPtr destination, IntPtr source, IntPtr length);

    readonly int _minSide;
    readonly Thread _thread;
    readonly object _gate = new();
    Bitmap? _front, _back;
    volatile bool _stop;
    volatile bool _paused;

    public string FilePath { get; }
    public string? Error { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    public int Stride { get; private set; }
    /// <summary>"graphics card" or "CPU…": where the video is decoded.</summary>
    public string Mode { get; private set; } = "";

    /// <summary>Raised on the video thread each time a new frame is ready (or when an error is set).</summary>
    public event Action? FrameReady;

    public VideoPlayer(string path, int minSide)
    {
        FilePath = path;
        _minSide = minSide;
        _thread = new Thread(Run) { IsBackground = true, Name = "Video" };
        _thread.Start();
    }

    public bool Paused
    {
        get => _paused;
        set => _paused = value;
    }

    /// <summary>Draws the latest frame to cover <paramref name="area"/>. False if no frame yet.</summary>
    public bool Draw(Graphics g, Rectangle area)
    {
        lock (_gate)
        {
            if (_front == null) return false;
            Renderer.DrawCover(g, _front, area);
            return true;
        }
    }

    void Run()
    {
        int hr = Mf.MFStartup(Mf.MF_VERSION, 0);
        if (hr < 0)
        {
            Fail($"Windows video support is not available (0x{hr:X8})");
            return;
        }

        object? device = null;
        IMFDXGIDeviceManager? gpu = null;
        IMFSourceReader? reader = null;
        try
        {
            gpu = Mf.CreateGpuManager(out device);
            reader = Mf.Open(FilePath, _minSide, gpu, out int w, out int h, out int stride, out var mode);
            Width = w; Height = h; Stride = stride; Mode = mode;
            Log.Write($"Video \"{Path.GetFileName(FilePath)}\": {w}x{h}, decoded by the {mode}");

            while (!_stop)
            {
                bool shown = PlayToEnd(reader);
                if (_stop) break;
                if (!shown)
                {
                    Fail("This video could not be played");
                    break;
                }
                try
                {
                    Mf.Rewind(reader);
                }
                catch
                {
                    // Some files can't seek: reopen instead.
                    Marshal.ReleaseComObject(reader);
                    reader = null;
                    reader = Mf.Open(FilePath, _minSide, gpu, out w, out h, out stride, out mode);
                }
            }
        }
        catch (Exception e)
        {
            Fail("This video can't be played: " + e.Message);
        }
        finally
        {
            if (reader != null) Marshal.ReleaseComObject(reader);
            if (gpu != null) Marshal.ReleaseComObject(gpu);
            if (device != null) Marshal.ReleaseComObject(device);
            Mf.MFShutdown();
        }
    }

    void Fail(string message)
    {
        Error = message;
        Log.Write($"Video \"{FilePath}\": {message}");
        FrameReady?.Invoke();
    }

    /// <summary>Plays from the current position to the end. True if at least one frame was shown.</summary>
    bool PlayToEnd(IMFSourceReader reader)
    {
        var clock = new Stopwatch();
        long first = -1;
        bool shown = false;
        int w = Width, h = Height, stride = Stride;

        while (!_stop)
        {
            if (_paused)
            {
                clock.Stop();
                Thread.Sleep(100);
                continue;
            }
            if (first >= 0 && !clock.IsRunning) clock.Start();

            Mf.Check(reader.ReadSample(Mf.FIRST_VIDEO_STREAM, 0, out _, out uint flags, out long time, out var sample));
            if ((flags & Mf.READERF_CURRENTMEDIATYPECHANGED) != 0)
            {
                Mf.ReadFormat(reader, out w, out h, out stride);
                Width = w; Height = h; Stride = stride;
            }
            if ((flags & Mf.READERF_ENDOFSTREAM) != 0)
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                return shown;
            }
            if (sample == null) continue;

            try
            {
                if (first < 0)
                {
                    first = time;
                    clock.Restart();
                }
                long dueMs = (time - first) / 10_000; // Media Foundation time is in 100 ns units
                long wait = dueMs - clock.ElapsedMilliseconds;
                if (wait < -200) continue; // far behind: drop this frame to catch up
                while (wait > 0 && !_stop && !_paused)
                {
                    Thread.Sleep((int)Math.Min(wait, 50));
                    wait = dueMs - clock.ElapsedMilliseconds;
                }
                if (CopyFrame(sample, w, h, stride))
                {
                    shown = true;
                    FrameReady?.Invoke();
                }
            }
            finally
            {
                Marshal.ReleaseComObject(sample);
            }
        }
        return shown;
    }

    bool CopyFrame(IMFSample sample, int w, int h, int stride)
    {
        if (w <= 0 || h <= 0) return false;
        Mf.Check(sample.ConvertToContiguousBuffer(out var buffer));
        try
        {
            Mf.Check(buffer.Lock(out IntPtr data, out _, out int length));
            try
            {
                int rowBytes = w * 4;
                int pitch = Math.Max(Math.Abs(stride), rowBytes);
                if (length < pitch * (h - 1) + rowBytes) return false;

                if (_back == null || _back.Width != w || _back.Height != h)
                {
                    _back?.Dispose();
                    _back = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                }
                var bits = _back.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        int sourceRow = stride < 0 ? h - 1 - y : y; // negative stride = rows stored bottom-up
                        CopyMemory(bits.Scan0 + y * bits.Stride, data + sourceRow * pitch, (IntPtr)rowBytes);
                    }
                }
                finally
                {
                    _back.UnlockBits(bits);
                }
                lock (_gate) (_front, _back) = (_back, _front);
                return true;
            }
            finally
            {
                buffer.Unlock();
            }
        }
        finally
        {
            Marshal.ReleaseComObject(buffer);
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
        lock (_gate)
        {
            _front?.Dispose();
            _back?.Dispose();
            _front = _back = null;
        }
    }
}
