namespace AioScreen;

/// <summary>An image or animated GIF loaded into memory (the file is not locked), with GIF frame updates.</summary>
internal sealed class LoadedImage : IDisposable
{
    MemoryStream? _stream;
    EventHandler? _onFrame;
    string? _path;

    public Image? Image { get; private set; }
    public bool Animated { get; private set; }

    /// <summary>Loads <paramref name="path"/> (nothing if it is already loaded). Null or a missing file unloads.</summary>
    public void Load(string? path, EventHandler onFrame)
    {
        if (path != null && path == _path && Image != null) return;
        Unload();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            _stream = new MemoryStream(File.ReadAllBytes(path));
            Image = System.Drawing.Image.FromStream(_stream);
            _path = path;
            if (ImageAnimator.CanAnimate(Image))
            {
                _onFrame = onFrame;
                ImageAnimator.Animate(Image, onFrame);
                Animated = true;
            }
        }
        catch (Exception e)
        {
            Log.Write($"Image could not be loaded ({path}): {e.Message}");
            Unload();
        }
    }

    public void UpdateFrame()
    {
        if (Animated && Image != null) ImageAnimator.UpdateFrames(Image);
    }

    public void Unload()
    {
        if (Image != null && Animated && _onFrame != null) ImageAnimator.StopAnimate(Image, _onFrame);
        Image?.Dispose();
        _stream?.Dispose();
        Image = null;
        _stream = null;
        _onFrame = null;
        _path = null;
        Animated = false;
    }

    public void Dispose() => Unload();
}
