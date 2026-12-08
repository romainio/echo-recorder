namespace Echo.App;

/// <summary>A rectangle in screen coordinates (left/top inclusive, right/bottom exclusive).</summary>
internal readonly record struct RectI(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>
/// Pure screen geometry behind "the window is where the user can see it". The widget has no
/// taskbar button and no title bar: once it sits outside every monitor (screen unplugged,
/// resolution change, a drag past the edge) nothing brings it back, so every show and every
/// resize goes through <see cref="Clamp"/>. No Win32 here, so the rules are unit-tested.
/// </summary>
internal static class ScreenFit
{
    /// <summary>Top-left corner that puts <paramref name="window"/> entirely inside
    /// <paramref name="work"/>, moving it as little as possible. A window larger than the
    /// area is aligned on the area's top-left so its header stays reachable.</summary>
    public static (int X, int Y) Clamp(RectI window, RectI work, int margin = 0)
        => (ClampAxis(window.Left, window.Width, work.Left, work.Right, margin),
            ClampAxis(window.Top, window.Height, work.Top, work.Bottom, margin));

    private static int ClampAxis(int pos, int size, int lo, int hi, int margin)
    {
        int room = hi - lo - size;
        if (room <= 0) return lo;
        margin = Math.Max(0, Math.Min(margin, room / 2));
        return Math.Min(Math.Max(pos, lo + margin), hi - margin - size);
    }

    /// <summary>Top-left corner that parks <paramref name="window"/> in the bottom-right corner
    /// of <paramref name="work"/>, <paramref name="margin"/> away from both edges: just above
    /// the taskbar, over the clock. This is where the widget goes when the user asks for it,
    /// so it is always found at the same place. Never outside the area (see <see cref="Clamp"/>).</summary>
    public static (int X, int Y) Corner(RectI window, RectI work, int margin)
    {
        margin = Math.Max(0, margin);
        var parked = new RectI(
            work.Right - margin - window.Width, work.Bottom - margin - window.Height,
            work.Right - margin, work.Bottom - margin);
        return Clamp(parked, work);
    }

    /// <summary>True when enough of the window's top strip (where the user grabs it) lies inside
    /// one of the work areas. Used for the main window, which may legitimately overhang a screen
    /// edge: it is only moved when it can no longer be reached.</summary>
    public static bool IsReachable(RectI window, IEnumerable<RectI> works, int minWidth = 160, int strip = 48)
    {
        int needW = Math.Min(minWidth, Math.Max(1, window.Width));
        int stripH = Math.Min(strip, Math.Max(1, window.Height));
        int needH = Math.Max(1, stripH / 2);
        foreach (var w in works)
        {
            int ix = Math.Min(window.Right, w.Right) - Math.Max(window.Left, w.Left);
            int iy = Math.Min(window.Top + stripH, w.Bottom) - Math.Max(window.Top, w.Top);
            if (ix >= needW && iy >= needH) return true;
        }
        return false;
    }
}
