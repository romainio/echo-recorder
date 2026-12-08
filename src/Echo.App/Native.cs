using System.Runtime.InteropServices;

namespace Echo.App;

/// <summary>
/// Win32 helpers for the frameless windows. Dragging a top-level window from a
/// mousedown inside the WebView2 child HWND is done with the classic
/// ReleaseCapture + WM_NCLBUTTONDOWN(HTCAPTION) trick (WPF DragMove from a child
/// hwnd is unreliable).
/// Also: keeping a window on a visible monitor and bringing it back above the others,
/// all in the coordinates Win32 hands this process (no DIP conversion involved).
/// </summary>
internal static class Native
{
    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HTCAPTION = 2;

    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1, MONITOR_DEFAULTTONEAREST = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public uint dwFlags; }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprc, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    internal static extern bool DestroyIcon(IntPtr hIcon);

    /// <summary>Begin a native window-move loop for the given top-level HWND.</summary>
    public static void BeginDrag(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        ReleaseCapture();
        SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, IntPtr.Zero);
    }

    /// <summary>
    /// Move the window back onto a visible monitor when needed; returns true if it moved.
    /// <paramref name="fully"/>: keep it entirely inside the nearest monitor's work area (the
    /// widget). Otherwise only act when its top strip can no longer be reached on any monitor
    /// (the main window). Best effort: a failed Win32 call leaves the window where it is.
    /// </summary>
    public static bool KeepOnScreen(IntPtr hwnd, bool fully)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
            var win = ToRect(r);
            if (win.Width <= 0 || win.Height <= 0) return false;

            if (!fully && ScreenFit.IsReachable(win, WorkAreas())) return false;

            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;

            var (x, y) = ScreenFit.Clamp(win, ToRect(mi.rcWork));
            if (x == win.Left && y == win.Top) return false;
            return SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        catch { return false; }
    }

    /// <summary>
    /// Park the window in the bottom-right corner of a monitor's work area (above the taskbar,
    /// over the clock), <paramref name="marginDip"/> away from the edges; returns true if it
    /// moved. The monitor is the one under the mouse: the request comes from a click (tray
    /// icon, taskbar, "Widget" button), so that is the screen the user is looking at. Falls
    /// back to the main screen. Best effort: a failed Win32 call leaves the window where it is.
    /// </summary>
    public static bool MoveToCorner(IntPtr hwnd, int marginDip)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return false;
            var win = ToRect(r);
            if (win.Width <= 0 || win.Height <= 0) return false;

            if (!GetCursorPos(out var cursor)) cursor = default;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            var mon = MonitorFromPoint(cursor, MONITOR_DEFAULTTOPRIMARY);
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;

            uint dpi = GetDpiForWindow(hwnd);
            int margin = (int)Math.Round(marginDip * (dpi == 0 ? 96 : dpi) / 96.0);
            var (x, y) = ScreenFit.Corner(win, ToRect(mi.rcWork), margin);
            if (x == win.Left && y == win.Top) return false;
            return SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        catch { return false; }
    }

    /// <summary>
    /// Put the window back above the others without giving it the keyboard. A window that is
    /// already shown but buried (behind other windows, or left under the desktop by "Show
    /// desktop") is not brought back by Show(): the Z-order has to be set explicitly.
    /// </summary>
    public static void Raise(IntPtr hwnd, bool keepTopmost)
    {
        if (hwnd == IntPtr.Zero) return;
        const uint flags = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
        try
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
            if (!keepTopmost) SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
        }
        catch { /* best effort */ }
    }

    /// <summary>Ask Windows to give the window the foreground (works when the request follows
    /// a user action: tray menu, relaunch from the Start menu).</summary>
    public static void Foreground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try { SetForegroundWindow(hwnd); } catch { /* best effort */ }
    }

    /// <summary>Called by a second instance, which owns the foreground right its user click
    /// gave it, so that the running instance may bring its window to the front.</summary>
    public static void AllowAnyForeground()
    {
        try { AllowSetForegroundWindow(-1); } catch { /* best effort */ }
    }

    private static RectI ToRect(RECT r) => new(r.Left, r.Top, r.Right, r.Bottom);

    private static List<RectI> WorkAreas()
    {
        var list = new List<RectI>();
        MonitorEnumProc cb = (mon, _, _, _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(mon, ref mi)) list.Add(ToRect(mi.rcWork));
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
        GC.KeepAlive(cb);
        return list;
    }
}
