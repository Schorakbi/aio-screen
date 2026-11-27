using System.Diagnostics;

namespace AioScreen;

/// <summary>Where the screen process spends its time: counters summed up in the log once a minute.</summary>
internal static class Perf
{
    public static long PaintTicks, Paints, SensorTicks, WatchTicks, HookTicks, HookCalls;

    public static long Now => Stopwatch.GetTimestamp();

    public static void Add(ref long counter, long since) => Interlocked.Add(ref counter, Stopwatch.GetTimestamp() - since);

    static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    static TimeSpan _lastCpu;
    static long _lastAt;

    /// <summary>Logs the last period's totals (and resets them).</summary>
    public static void Report()
    {
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        long now = Stopwatch.GetTimestamp();
        if (_lastAt != 0)
        {
            double wallMs = Ms(now - _lastAt);
            double cpuMs = (cpu - _lastCpu).TotalMilliseconds;
            long paints = Interlocked.Exchange(ref Paints, 0), hooks = Interlocked.Exchange(ref HookCalls, 0);
            double paint = Ms(Interlocked.Exchange(ref PaintTicks, 0)), sensors = Ms(Interlocked.Exchange(ref SensorTicks, 0));
            double watch = Ms(Interlocked.Exchange(ref WatchTicks, 0)), hook = Ms(Interlocked.Exchange(ref HookTicks, 0));
            double measured = paint + sensors + watch + hook;
            Log.Write($"Perf (last {wallMs / 1000:0} s): process CPU {cpuMs:0} ms = {cpuMs / wallMs * 100:0.00}% of one core | " +
                      $"drawing {paints} frames {paint:0} ms | sensors {sensors:0} ms | checks {watch:0} ms | " +
                      $"cursor lock {hooks} mouse events {hook:0} ms | not counted {Math.Max(0, cpuMs - measured):0} ms");
        }
        _lastCpu = cpu;
        _lastAt = now;
    }
}
