using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;

namespace Echo.App;

/// <summary>
/// Small always-on-top floating recording widget (ui/widget.html), shown while
/// recording. Shares the main window's <see cref="CoreWebView2Environment"/> (one
/// Edge process). Its WebView2 is created lazily on first Show and disposed on Hide
/// (RAM), and self-heals on process death, both via <see cref="WebViewController"/>.
/// Sizing is driven from JS via <c>Api.widget_resize</c>.
///
/// The widget has no taskbar button, so it must never be lost: <see cref="Reveal"/> is the
/// only way it is shown, and it puts the window back on a visible monitor and above the
/// other windows even when it was already "shown" (buried, or stranded off screen).
/// </summary>
public partial class WidgetWindow : Window
{
    /// <summary>Gap, in device-independent pixels, between the parked widget and the edges of
    /// the work area (the taskbar below, the screen edge on the right).</summary>
    internal const int HomeMargin = 16;

    private readonly WebViewController _controller;
    private bool _pinned = true;

    public WidgetWindow(AppServices services, IAppShell shell, CoreWebView2Environment env)
    {
        InitializeComponent();
        var uri = new Uri(Path.Combine(AppContext.BaseDirectory, "ui", "widget.html")).AbsoluteUri;
        _controller = new WebViewController(Host, env, () => new Bridge(services, shell), this, uri, "widget");
        SourceInitialized += (_, _) => PlaceBottomRight();
        Closing += (_, _) => _controller.Close();
    }

    /// <summary>Create the WebView2 lazily on show (recreated after a hide teardown).</summary>
    public Task EnsureWebViewAsync() => _controller.EnsureAsync();

    /// <summary>Dispose the WebView2 while hidden to release its renderer process.</summary>
    public void TeardownWebView() => _controller.Teardown();

    /// <summary>
    /// Show the widget where the user can see it. Safe to call on an already visible window,
    /// which is the case this method exists for: Show() alone does nothing then, so a widget
    /// hidden behind other windows or left on an unplugged screen would not come back.
    /// <paramref name="activate"/>: also give it the keyboard (explicit user request only, so a
    /// recording that starts on its own does not steal the focus twice).
    /// <paramref name="home"/>: park it in the corner above the clock, even if that moves it
    /// (explicit user request: the widget is then always found at the same place). Otherwise
    /// it stays where the user left it, and is only moved when it is off screen.
    /// </summary>
    public void Reveal(bool activate, bool home)
    {
        if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
        Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (home && Native.MoveToCorner(hwnd, HomeMargin))
            Log.Info("[widget] replacé au-dessus de l'horloge");
        if (Native.KeepOnScreen(hwnd, fully: true))
            Log.Info("[widget] hors de l'écran : replacé dans la zone visible");
        Native.Raise(hwnd, keepTopmost: _pinned);
        if (activate)
        {
            try { Activate(); } catch { /* best effort */ }
            Native.Foreground(hwnd);
        }
    }

    /// <summary>Put the widget back on a visible monitor (screen unplugged, resolution change).</summary>
    public void KeepOnScreen()
    {
        if (!IsVisible) return;
        if (Native.KeepOnScreen(new WindowInteropHelper(this).Handle, fully: true))
            Log.Info("[widget] écran modifié : replacé dans la zone visible");
    }

    /// <summary>Resize from JS (min 52×120). The bottom-right corner stays where the user put
    /// the widget, so a resize never undoes a drag, then the window is kept inside its monitor.
    /// Short-circuits when the target size is unchanged (JS resizes every drag frame).</summary>
    public void ResizeWidget(double w, double? h)
    {
        double nw = Math.Max(52, w);
        double nh = h is not null ? Math.Max(120, h.Value) : Height;
        if (Math.Abs(nw - Width) < 0.5 && Math.Abs(nh - Height) < 0.5) return;   // no-op
        if (double.IsNaN(Left) || double.IsNaN(Top))
        {
            Width = nw;
            Height = nh;
            PlaceBottomRight();
            return;
        }
        double right = Left + Width, bottom = Top + Height;
        Width = nw;
        Height = nh;
        Left = right - nw;
        Top = bottom - nh;
        Native.KeepOnScreen(new WindowInteropHelper(this).Handle, fully: true);
    }

    public void SetPinned(bool on)
    {
        _pinned = on;
        Topmost = on;
        Log.Info($"[widget] toujours au premier plan : {(on ? "oui" : "non")}");
    }

    private void PlaceBottomRight()
    {
        try
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - Width - HomeMargin;
            Top = wa.Bottom - Height - HomeMargin;
        }
        catch { }
    }
}
