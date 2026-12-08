using System.Threading;

namespace Echo.App;

/// <summary>What a second launch of Echo asks the running instance to do.</summary>
internal enum Activation { ShowMain, ShowWidget }

/// <summary>
/// Hand-over between a second launch of Echo and the instance already running. Launching Echo
/// again (Start menu, desktop shortcut, taskbar jump list) brings the running instance's
/// window, or its recording widget, to the front.
///
/// The channel is two named auto-reset events, local to the Windows session. Nothing but
/// "show the window" / "show the widget" can be asked through it: no data crosses, so another
/// process setting the events can only make a window appear.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    /// <summary>Command-line switch of the jump-list task "Show the widget".</summary>
    internal const string WidgetArg = "--widget";
    internal const string DefaultPrefix = "EchoActivate";

    private readonly EventWaitHandle _show, _widget;
    private readonly ManualResetEvent _stop = new(false);
    private readonly Thread _thread;

    /// <summary>Request carried by a command line: <c>--widget</c> asks for the widget,
    /// anything else (a plain relaunch) for the main window.</summary>
    internal static Activation Parse(IEnumerable<string>? args)
        => (args ?? Array.Empty<string>()).Any(a => string.Equals(a?.Trim(), WidgetArg, StringComparison.OrdinalIgnoreCase))
            ? Activation.ShowWidget
            : Activation.ShowMain;

    private static string Name(string prefix, Activation what)
        => $@"Local\{prefix}{(what == Activation.ShowWidget ? "Widget" : "Show")}";

    /// <summary>Second instance: ask the running one to act. False when nobody listens (an
    /// older version is running, or the running instance is not ready yet).</summary>
    public static bool Signal(Activation what, string prefix = DefaultPrefix)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(Name(prefix, what), out var ev) || ev is null) return false;
            using (ev)
            {
                // The click that launched this process gave IT the foreground right: pass it on,
                // otherwise Windows only flashes the running instance's taskbar button.
                Native.AllowAnyForeground();
                return ev.Set();
            }
        }
        catch { return false; }
    }

    /// <summary>First instance: listen for hand-overs. <paramref name="onActivation"/> is called
    /// on a background thread; the caller marshals to its UI thread.</summary>
    public SingleInstance(Action<Activation> onActivation, string prefix = DefaultPrefix)
    {
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, Name(prefix, Activation.ShowMain));
        _widget = new EventWaitHandle(false, EventResetMode.AutoReset, Name(prefix, Activation.ShowWidget));
        _thread = new Thread(() =>
        {
            var handles = new WaitHandle[] { _stop, _show, _widget };
            while (true)
            {
                int i;
                try { i = WaitHandle.WaitAny(handles); }
                catch { return; }
                if (i == 0) return;
                try { onActivation(i == 2 ? Activation.ShowWidget : Activation.ShowMain); }
                catch (Exception ex) { Log.Error("activation", ex); }
            }
        })
        { IsBackground = true, Name = "EchoActivation" };
        _thread.Start();
    }

    public void Dispose()
    {
        try { _stop.Set(); } catch { }
        try { _thread.Join(500); } catch { }
        try { _show.Dispose(); } catch { }
        try { _widget.Dispose(); } catch { }
        try { _stop.Dispose(); } catch { }
    }
}
