using System.IO.MemoryMappedFiles;

namespace AioScreen.Sensors;

/// <summary>
/// Reads the UPS values that the UPS Guard service (github.com/Schorakbi/ups-guard) shares in "Global\UpsGuard.Status".
/// Layout (128 bytes): 0 magic "UPSG", 4 version, 8 updated (Unix ms), 16 mode letter, 17 flags,
/// 24.. doubles: input V, input Hz, output V, output Hz, load %, battery V, capacity %, runtime min, temperature, output A,
/// seconds on battery. Flags: 1 connected, 2 on battery, 4 battery low, 8 warning, 16 fault.
/// </summary>
internal sealed class UpsShare : IDisposable
{
    const int Size = 128;
    const uint Magic = 0x47535055;

    MemoryMappedFile? _file;
    MemoryMappedViewAccessor? _view;
    long _nextTry;

    public bool Connected { get; private set; }
    public bool OnBattery { get; private set; }
    public bool Problem { get; private set; }
    public double? Load { get; private set; }
    public double? Capacity { get; private set; }
    public double? Runtime { get; private set; }
    public double? InputV { get; private set; }
    public double? OutputV { get; private set; }

    /// <summary>Reads the latest values. Older than 20 s (service stopped) counts as missing.</summary>
    public void Update()
    {
        Connected = OnBattery = Problem = false;
        Load = Capacity = Runtime = InputV = OutputV = null;
        if (_view == null)
        {
            if (Environment.TickCount64 < _nextTry) return;
            _nextTry = Environment.TickCount64 + 10_000;
            foreach (var name in new[] { @"Global\UpsGuard.Status", @"Local\UpsGuard.Status" })
            {
                try
                {
                    _file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
                    _view = _file.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
                    break;
                }
                catch
                {
                    Close();
                }
            }
            if (_view == null) return;
        }
        if (_view.ReadUInt32(0) != Magic) return;
        long age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - _view.ReadInt64(8);
        if (age > 20_000 || age < -20_000) return;
        byte flags = _view.ReadByte(17);
        Connected = (flags & 1) != 0;
        if (!Connected) return;
        OnBattery = (flags & 2) != 0;
        Problem = (flags & (4 | 8 | 16)) != 0;
        double? At(int i)
        {
            double v = _view.ReadDouble(24 + i * 8);
            return double.IsFinite(v) ? v : null;
        }
        InputV = At(0);
        OutputV = At(2);
        Load = At(4);
        Capacity = At(6);
        Runtime = At(7);
    }

    void Close()
    {
        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }

    public void Dispose() => Close();
}
