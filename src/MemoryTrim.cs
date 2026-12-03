namespace AioScreen;

/// <summary>A small gen0 collection every 5 s for the long-running processes (well under 1 ms with this little data).</summary>
internal static class MemoryTrim
{
    static System.Threading.Timer? _timer;

    public static void Start() =>
        _timer ??= new System.Threading.Timer(_ => GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: false), null, 5000, 5000);
}