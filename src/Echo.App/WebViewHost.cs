using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Echo.App;

/// <summary>
/// Wires a <see cref="WebView2"/> to the <see cref="Bridge"/>: injects the pywebview
/// shim (recreating window.pywebview.api + the pywebviewready event), correlates
/// request/reply messages by id, and handles the .pywebview-drag-region drag. Both
/// the main and widget windows share one <see cref="CoreWebView2Environment"/> so
/// they run in a single Edge process (RAM strategy).
///
/// The view is locked to the app's own pages: the bridge can delete folders and open
/// files, so a document that is not one of ours (a link clicked in a CR e-mail body, a
/// dropped file, a page opened by window.open) must never reach it. The pages are served
/// from the https virtual host <see cref="AppHost"/>, top-level navigation is
/// limited to it, external http(s) links open in the system browser, new windows and
/// downloads are refused, and every bridge message is checked against the document that
/// posted it.
/// </summary>
public static class WebViewHost
{
    /// <summary>Virtual host serving the recordings folder (the transcript tab's audio player).</summary>
    public const string RecordingsHost = "echo-recordings";

    /// <summary>
    /// Virtual host serving the shipped ui folder. A file:// page may load any file:
    /// address (CSP 'self' matches them all), including UNC paths that open an SMB
    /// connection; Chromium refuses file: resources to an https page. The name uses the
    /// reserved .example domain, as the documentation recommends ("never used by real sites"):
    /// https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2.setvirtualhostnametofoldermapping
    /// </summary>
    public const string AppHost = "echo-app.example";

    /// <summary>Origin of the app pages, checked by the bridge script.</summary>
    internal const string AppOrigin = "https://" + AppHost;

    private const string Shim = """
(function(){
  if (window.__echoBridge) return;
  // Only the app's own top-level pages get the bridge (never an iframe, never a remote page).
  if (window.top !== window || location.origin !== 'https://echo-app.example') return;
  window.__echoBridge = true;
  var pending = {}, seq = 0;
  window.chrome.webview.addEventListener('message', function(e){
    var d = e.data;
    if (!d || !d.__reply) return;
    var p = pending[d.id];
    if (!p) return;
    delete pending[d.id];
    if (d.ok) p.resolve(d.result); else p.reject(new Error(d.error || 'bridge error'));
  });
  function call(method, args){
    return new Promise(function(resolve, reject){
      var id = ++seq;
      pending[id] = { resolve: resolve, reject: reject };
      window.chrome.webview.postMessage({ id: id, method: method, args: Array.prototype.slice.call(args || []) });
    });
  }
  window.pywebview = { api: new Proxy({}, { get: function(_t, m){ return function(){ return call(m, arguments); }; } }) };
  function fireReady(){ try { window.dispatchEvent(new Event('pywebviewready')); } catch (e) {} }
  if (document.readyState === 'loading') window.addEventListener('DOMContentLoaded', fireReady);
  else fireReady();
  document.addEventListener('mousedown', function(e){
    if (e.button !== 0) return;
    var t = e.target;
    if (t && t.closest && t.closest('.pywebview-drag-region, .head') &&
        !t.closest('button,input,select,textarea,a,kbd,.icon-btn,.win-controls')) {
      window.chrome.webview.postMessage({ __drag: true });
    }
  }, true);
})();
""";

    /// <summary>The shipped ui folder, canonical, with a trailing separator.</summary>
    private static readonly string UiDir =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "ui")).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    /// <summary>The address of a shipped page on <see cref="AppHost"/>: a file:// URI inside the
    /// ui folder becomes https://echo-app.example/&lt;path&gt;, query kept. Anything else is
    /// returned unchanged (and then refused by the navigation lock).</summary>
    internal static string AppUri(string fileUri)
    {
        if (!Uri.TryCreate(fileUri, UriKind.Absolute, out var u) || !u.IsFile) return fileUri;
        string full;
        try { full = Path.GetFullPath(u.LocalPath); } catch { return fileUri; }
        if (!full.StartsWith(UiDir, StringComparison.OrdinalIgnoreCase)) return fileUri;
        var rel = string.Join('/', full[UiDir.Length..].Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString));
        return $"{AppOrigin}/{rel}{u.Query}";
    }

    public static async Task AttachAsync(WebView2 web, CoreWebView2Environment env, Bridge bridge, Window owner, string fileUri)
    {
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;

        // A file dropped on the window would otherwise replace the app page.
        try { web.AllowExternalDrop = false; } catch (Exception ex) { Log.Error("webview external drop", ex); }

        var dispatcher = owner.Dispatcher;
        await ConfigureAsync(core, bridge.RecordingsDir,
            json => OnMessage(core, a => dispatcher.Invoke(a), bridge.DispatchAsync,
                              () => Native.BeginDrag(new WindowInteropHelper(owner).Handle), json));

        bridge.RecordingsDirChanged = dir =>
        {
            try { dispatcher.Invoke(() => MapRecordings(core, dir)); }
            catch { /* view torn down: the next attach maps the new folder */ }
        };

        core.Navigate(AppUri(fileUri));
    }

    /// <summary>
    /// Everything that makes a view safe to host the bridge, independent of the WPF control:
    /// settings, the recordings virtual host, the navigation lock, the bridge script, and the
    /// filter that hands only our own pages' messages to <paramref name="onAppMessage"/>.
    /// Shared by <see cref="AttachAsync"/> and the WebView2 test bench, so the bench loads the
    /// pages under exactly the rules the app ships with. <paramref name="openExternal"/>
    /// replaces the system browser launch (the bench records the address instead).
    /// </summary>
    internal static async Task ConfigureAsync(CoreWebView2 core, string recordingsDir, Action<string> onAppMessage,
                                              Action<string?, bool>? openExternal = null)
    {
        var open = openExternal ?? OpenExternal;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
#if DEBUG
        core.Settings.AreDevToolsEnabled = true;
#else
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;

        // Serve the recordings folder as https://echo-recordings/ so the transcript tab can
        // stream the "… - Audio.mp3" mixdown in a plain <audio> element (a file:// page
        // cannot reliably reference media files outside its own tree). Re-mapped at once
        // when the user picks another recordings folder (Bridge.RecordingsDirChanged).
        MapRecordings(core, recordingsDir);

        // The pages themselves. Deny: no other origin (the sandboxed CR preview
        // included) may load them; the pages' own same-origin loads are not cross-origin.
        try { core.ClearVirtualHostNameToFolderMapping(AppHost); } catch { /* not mapped yet */ }
        core.SetVirtualHostNameToFolderMapping(AppHost, UiDir.TrimEnd(Path.DirectorySeparatorChar),
                                               CoreWebView2HostResourceAccessKind.Deny);

        core.NavigationStarting += (_, e) =>
        {
            if (IsAppPage(e.Uri) || IsBlank(e.Uri)) return;
            e.Cancel = true;
            open(e.Uri, e.IsUserInitiated);
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            // The CR preview is a sandboxed srcdoc iframe; a link clicked inside it goes to
            // the browser, never into the app window.
            if (IsBlank(e.Uri) || IsRecordingsUrl(e.Uri)) return;
            e.Cancel = true;
            open(e.Uri, e.IsUserInitiated);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            open(e.Uri, e.IsUserInitiated);
        };
        core.DownloadStarting += (_, e) => { e.Cancel = true; };

        await core.AddScriptToExecuteOnDocumentCreatedAsync(Shim);

        core.WebMessageReceived += (_, e) =>
        {
            // Only our own pages may drive the bridge.
            if (!IsAppPage(e.Source))
            {
                Log.Error($"webview: message from a foreign document ignored ({Trim(e.Source)})");
                return;
            }
            string json;
            try { json = e.WebMessageAsJson; }
            catch { return; }
            onAppMessage(json);
        };
    }

    /// <summary>
    /// Access of the app pages to the recordings host. DenyCors still serves what a
    /// DOM element references (the &lt;audio&gt; player, an &lt;img&gt;) and refuses every access subject
    /// to a CORS check (fetch, XHR, crossorigin media). Proved on the real page by the WebView2
    /// bench: metadata, playback and seeking of an MP3, and an image.
    /// https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2hostresourceaccesskind
    /// </summary>
    internal const CoreWebView2HostResourceAccessKind RecordingsAccess = CoreWebView2HostResourceAccessKind.DenyCors;

    private static void MapRecordings(CoreWebView2 core, string dir)
    {
        try
        {
            try { core.ClearVirtualHostNameToFolderMapping(RecordingsHost); } catch { /* not mapped yet */ }
            core.SetVirtualHostNameToFolderMapping(RecordingsHost, dir, RecordingsAccess);
        }
        catch (Exception ex) { Log.Error("virtual host mapping", ex); }
    }

    /// <summary>True for a document served by <see cref="AppHost"/> (the shipped ui folder).
    /// A file:// copy of the pages is not an app page.</summary>
    internal static bool IsAppPage(string? uri)
        => !string.IsNullOrWhiteSpace(uri) && Uri.TryCreate(uri, UriKind.Absolute, out var u)
           && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort
           && string.Equals(u.Host, AppHost, StringComparison.OrdinalIgnoreCase);

    private static bool IsBlank(string? uri)
        => uri is not null && (uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase)
                               || uri.Equals("about:srcdoc", StringComparison.OrdinalIgnoreCase));

    private static bool IsRecordingsUrl(string? uri)
        => Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
           && string.Equals(u.Host, RecordingsHost, StringComparison.OrdinalIgnoreCase);

    /// <summary>A user click on an http(s) link opens the system browser; anything else is dropped.</summary>
    private static void OpenExternal(string? uri, bool userInitiated)
    {
        if (!userInitiated || !Uri.TryCreate(uri, UriKind.Absolute, out var u)) return;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return;
        if (IsRecordingsUrl(uri)) return;
        try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("open external link", ex); }
    }

    private static string Trim(string? s) => s is null ? "" : s.Length <= 120 ? s : s[..120] + "…";

    /// <summary>
    /// One message from an app page: a drag request, or a bridge call answered by
    /// <paramref name="dispatch"/> off the UI thread and posted back through
    /// <paramref name="onUi"/>. The test bench passes its own dispatcher and fake bridge.
    /// </summary>
    internal static void OnMessage(CoreWebView2 core, Action<Action> onUi,
                                   Func<string, JsonElement[], Task<object?>> dispatch, Action beginDrag, string json)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch { return; }

        // Frameless window drag request.
        if (root.TryGetProperty("__drag", out var dragEl) && dragEl.ValueKind == JsonValueKind.True)
        {
            try { beginDrag(); }
            catch (Exception ex) { Log.Error("begin drag", ex); }
            return;
        }

        if (!root.TryGetProperty("id", out var idEl) || !root.TryGetProperty("method", out var methodEl))
            return;

        var id = idEl.ValueKind == JsonValueKind.Number ? idEl.GetInt64() : 0;
        var method = methodEl.GetString() ?? "";
        var args = root.TryGetProperty("args", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array
            ? argsEl.EnumerateArray().ToArray()
            : Array.Empty<JsonElement>();

        _ = Task.Run(async () =>
        {
            bool ok = true;
            object? result = null;
            string? error = null;
            try { result = await dispatch(method, args); }
            catch (Exception ex) { ok = false; error = ex.Message; Log.Error($"dispatch {method}", ex); }

            string reply;
            try { reply = JsonSerializer.Serialize(new { __reply = true, id, ok, result, error }); }
            catch (Exception ex)
            {
                Log.Error($"serialize reply {method}", ex);
                reply = JsonSerializer.Serialize(new { __reply = true, id, ok = false, result = (object?)null, error = "serialization error" });
            }

            try { onUi(() => { try { core.PostWebMessageAsJson(reply); } catch { } }); }
            catch { /* window closing */ }
        });
    }
}
