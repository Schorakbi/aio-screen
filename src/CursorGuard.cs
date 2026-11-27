using System.Runtime.InteropServices;

namespace AioScreen;

/// <summary>
/// Keeps the mouse cursor from sliding onto the AIO screen.
///
/// Unlike MSI's lock, it never sets a mouse "cage" (ClipCursor), so a game's own cage is never overridden.
/// It only drops mouse moves that would carry the cursor from outside the AIO screen into it.
/// The hook runs on its own thread so it can never slow down the screen drawing, and it is fully
/// removed (not just idle) whenever it is turned off, for example while a fullscreen game is in front.
/// </summary>
internal sealed class CursorGuard : IDisposable
{
    sealed class Area
    {
        public readonly Rectangle Aio;
        public readonly Rectangle[] Others; // every other screen
        public Area(Rectangle aio, Rectangle[] others) { Aio = aio; Others = others; }
        public bool Contains(int x, int y) => x >= Aio.Left && x < Aio.Right && y >= Aio.Top && y < Aio.Bottom;

        public bool OnAnyScreen(int x, int y)
        {
            if (Contains(x, y)) return true;
            foreach (var r in Others) if (r.Contains(x, y)) return true;
            return false;
        }

        public Rectangle? ScreenAt(int x, int y)
        {
            foreach (var r in Others) if (r.Contains(x, y)) return r;
            return null;
        }

        /// <summary>
        /// The mouse is leaving screen <paramref name="from"/> into empty space (x, y). With "Ease cursor movement
        /// between displays", Windows then jumps it to the nearest screen in that direction. True when that screen is the AIO.
        /// </summary>
        public bool JumpWouldReachAio(Rectangle from, int x, int y)
        {
            if (x >= from.Right) return NearestIs(from, s => s.Left >= from.Right - 1, s => s.Left - from.Right);
            if (x < from.Left) return NearestIs(from, s => s.Right <= from.Left + 1, s => from.Left - s.Right);
            if (y >= from.Bottom) return NearestIs(from, s => s.Top >= from.Bottom - 1, s => s.Top - from.Bottom);
            if (y < from.Top) return NearestIs(from, s => s.Bottom <= from.Top + 1, s => from.Top - s.Bottom);
            return false;
        }

        bool NearestIs(Rectangle from, Func<Rectangle, bool> onThatSide, Func<Rectangle, int> gap)
        {
            if (!onThatSide(Aio)) return false;
            int aioGap = gap(Aio);
            foreach (var s in Others)
                if (s != from && onThatSide(s) && gap(s) <= aioGap) return false; // another screen is as close: let Windows go there
            return true;
        }
    }

    const uint MsgEnable = Native.WM_APP + 1;
    const uint MsgDisable = Native.WM_APP + 2;

    readonly Thread _thread;
    readonly ManualResetEventSlim _ready = new();
    readonly Native.LowLevelMouseProc _proc;
    uint _threadId;
    IntPtr _hook;
    volatile Area? _area;
    bool _wanted;

    public CursorGuard()
    {
        _proc = HookProc;
        _thread = new Thread(Loop) { IsBackground = true, Name = "CursorGuard" };
        _thread.Start();
        _ready.Wait();
    }

    public bool IsHooked => _hook != IntPtr.Zero;

    /// <summary>
    /// What the lock does for a move from <paramref name="cur"/> to <paramref name="target"/>, without touching the mouse
    /// (used by the self-test): "block" (enters the AIO), "edge" (Windows would jump it onto the AIO) or "allow".
    /// </summary>
    public static string Decide(Rectangle aio, Rectangle[] others, Point cur, Point target)
    {
        var a = new Area(aio, others);
        if (a.Contains(cur.X, cur.Y)) return "allow (already on the AIO screen)";
        if (a.Contains(target.X, target.Y)) return "block";
        if (!a.OnAnyScreen(target.X, target.Y) && a.ScreenAt(cur.X, cur.Y) is Rectangle from && a.JumpWouldReachAio(from, target.X, target.Y))
            return "edge";
        return "allow";
    }

    /// <summary>Tells the lock where the AIO screen and the other screens are (physical pixels).</summary>
    public void SetLayout(Rectangle aio, Rectangle[] otherScreens)
    {
        _area = aio.IsEmpty ? null : new Area(aio, otherScreens);
    }

    public void SetEnabled(bool on)
    {
        if (on == _wanted) return;
        _wanted = on;
        Native.PostThreadMessage(_threadId, on ? MsgEnable : MsgDisable, IntPtr.Zero, IntPtr.Zero);
    }

    void Loop()
    {
        _threadId = Native.GetCurrentThreadId();
        Native.PeekMessage(out _, IntPtr.Zero, 0, 0, 0); // creates this thread's message queue
        _ready.Set();

        while (Native.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message == MsgEnable && _hook == IntPtr.Zero)
            {
                _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
                Log.Write(_hook == IntPtr.Zero
                    ? "Cursor lock could not start (error " + Marshal.GetLastWin32Error() + ")"
                    : "Cursor lock on");
            }
            else if (msg.message == MsgDisable && _hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
                Log.Write("Cursor lock off");
            }
        }

        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    // Last cursor position outside the AIO screen, and when it was seen there.
    Native.POINT _lastOutside;
    long _lastOutsideAt;
    const long ReturnWindowMs = 1500;

    IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        long perfStart = Perf.Now;
        Interlocked.Increment(ref Perf.HookCalls);
        try { return Hook(nCode, wParam, lParam); }
        finally { Perf.Add(ref Perf.HookTicks, perfStart); }
    }

    IntPtr Hook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)Native.WM_MOUSEMOVE)
        {
            var area = _area;
            if (area != null && Native.GetCursorPos(out var cur))
            {
                long now = Environment.TickCount64;
                if (!area.Contains(cur.X, cur.Y))
                {
                    _lastOutside = cur;
                    _lastOutsideAt = now;
                    int x = Marshal.ReadInt32(lParam, 0);
                    int y = Marshal.ReadInt32(lParam, 4);
                    // A normal move into the AIO screen: drop it.
                    if (area.Contains(x, y))
                    {
                        Blocked(cur);
                        return (IntPtr)1;
                    }

                    // A move into empty space that Windows would turn into a jump onto the AIO screen:
                    // keep the cursor on the edge of its screen instead (it can still slide along the edge).
                    if (!area.OnAnyScreen(x, y) && area.ScreenAt(cur.X, cur.Y) is Rectangle from && area.JumpWouldReachAio(from, x, y))
                    {
                        Native.SetCursorPos(Math.Clamp(x, from.Left, from.Right - 1), Math.Clamp(y, from.Top, from.Bottom - 1));
                        Blocked(cur);
                        return (IntPtr)1;
                    }
                }
                else if (now - _lastOutsideAt < ReturnWindowMs)
                {
                    // The cursor got onto the AIO screen anyway. Windows' "Ease cursor movement between displays"
                    // teleports it across screen edges that don't touch, without a normal move we could drop.
                    // Put it back where it just was. (A cursor that has been on the AIO screen for a while,
                    // e.g. when the lock was just turned on, is left free to move out.)
                    Native.SetCursorPos(_lastOutside.X, _lastOutside.Y);
                    Interlocked.Increment(ref _returns);
                    return (IntPtr)1;
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    int _returns;
    int _blocked;
    long _lastBlockedAt; // packed x/y of the cursor at the last blocked move, for the log

    void Blocked(Native.POINT cur)
    {
        Interlocked.Increment(ref _blocked);
        Interlocked.Exchange(ref _lastBlockedAt, ((long)cur.X << 32) | (uint)cur.Y);
    }

    /// <summary>How many times the cursor was put back since the last call.</summary>
    public int TakeReturnCount() => Interlocked.Exchange(ref _returns, 0);

    /// <summary>How many moves were dropped or held at an edge since the last call, and where the cursor was for the last one.</summary>
    public (int count, Point at) TakeBlocked()
    {
        long packed = Interlocked.Read(ref _lastBlockedAt);
        return (Interlocked.Exchange(ref _blocked, 0), new Point((int)(packed >> 32), (int)packed));
    }

    public string Describe() => _area is { } a ? $"AIO {a.Aio}, other screens {string.Join(" ", a.Others.Select(r => r.ToString()))}" : "no AIO screen";

    public void Dispose()
    {
        Native.PostThreadMessage(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1000);
        _ready.Dispose();
    }
}
