using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Echo.Core;
using Echo.Core.Storage;
using Microsoft.Web.WebView2.Core;
using WinForms = System.Windows.Forms;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace Echo.App;

/// <summary>
/// Application entry point / host. Single-instance tray app: builds the services,
/// creates the shared WebView2 environment, hosts the frameless main window and the
/// floating widget, wires the tray icon, and runs the Teams auto-detect loop.
/// Implements <see cref="IAppShell"/> for the bridge's window/widget operations.
/// </summary>
public partial class App : Application, IAppShell
{
    private Mutex? _mutex;
    private AppServices _services = null!;
    private CoreWebView2Environment _env = null!;
    private MainWindow? _main;
    private WidgetWindow? _widget;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _miOpen, _miWidget, _miToggle, _miQuit;
    private Icon? _iconIdle, _iconRec;
    private SingleInstance? _activation;
    private readonly CancellationTokenSource _cts = new();

    // Window visibility + one-shot "still running in background" balloon (perception of a dead app).
    private bool _mainVisible;
    private bool _widgetVisible;
    private bool _bgNotified;
    // Last recording state seen by OnSessionStateChanged: the widget follows the transitions only.
    private bool _wasRecording;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var paths = new StoragePaths(); // for the log path only; real paths built in AppServices
        Log.Init(paths.LogFile);
        Log.Info($"Echo {EchoConstants.AppVersion} starting.");

        DispatcherUnhandledException += (_, ex) => { Log.Error("dispatcher exception", ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("domain exception", (Exception)ex.ExceptionObject);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("unobserved task", ex.Exception); ex.SetObserved(); };

        // Single instance. ECHO_ALLOW_MULTI=1 bypasses the guard (development and testing only,
        // e.g. running beside another Echo build that holds the same mutex).
        _mutex = new Mutex(initiallyOwned: true, EchoConstants.SingleInstanceMutex, out bool createdNew);
        var allowMulti = Environment.GetEnvironmentVariable("ECHO_ALLOW_MULTI") == "1";
        if (!createdNew && !allowMulti)
        {
            // A second launch hands over to the running instance (its window, or its widget
            // for the jump-list task) instead of a dead-end message. The message only remains
            // for an instance that does not listen: an older version, or one still starting.
            var what = SingleInstance.Parse(e.Args);
            if (SingleInstance.Signal(what))
                Log.Info($"[app] second launch: handed over to the running instance ({what})");
            else
                MessageBox.Show("Echo est déjà en cours d'exécution.", "Echo",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            _exitReason = "second instance";
            Shutdown();
            return;
        }
        if (createdNew)
        {
            try { _activation = new SingleInstance(OnActivation); }
            catch (Exception ex) { Log.Error("activation channel", ex); }
        }

        // Windows logoff / shutdown: the process is about to be killed. Finalise the capture
        // NOW (stop without transcription; the session is queued for the next launch).
        SessionEnding += OnWindowsSessionEnding;

        _ = InitializeAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info($"[app] exit ({_exitReason ?? "shutdown"}, code {e.ApplicationExitCode})");
        base.OnExit(e);
    }

    private async System.Threading.Tasks.Task InitializeAsync()
    {
        try
        {
            _services = new AppServices();
            // Tidy every meeting folder into its layout (visible products + hidden .echo\)
            // BEFORE anything reads them: queue, orphan recovery, retention, the list.
            try { Echo.Core.Storage.SessionLayoutMigration.Run(_services.Paths.RecordingsDir, _services.Settings.Current.AppLang, Log.Info); }
            catch (Exception ex) { Log.Error("layout migration", ex); }
            Log.Info("services built; creating WebView2 environment.");

            var opts = new CoreWebView2EnvironmentOptions();
            // ECHO_WEBVIEW_DIR overrides the user-data folder (development and testing only:
            // lets the app run beside another Echo build that locks the default folder).
            var udf = Environment.GetEnvironmentVariable("ECHO_WEBVIEW_DIR");
            if (string.IsNullOrWhiteSpace(udf)) udf = _services.Paths.WebViewDir;
            _env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: udf,
                options: opts);
            Log.Info("WebView2 environment created.");

            // Whole-environment browser-process death: every hosted view dies at once. Each
            // view's ProcessFailed(BrowserProcessExited) drives the actual in-place recreation
            // (WebViewController.HealAsync); we log the environment signal for post-mortem.
            // kind=Normal is the deliberate close (last view disposed on hide/quit): not an error.
            _env.BrowserProcessExited += (_, ev) =>
            {
                var msg = $"WebView2 browser process exited: kind={ev.BrowserProcessExitKind}";
                if (ev.BrowserProcessExitKind == CoreWebView2BrowserProcessExitKind.Normal) Log.Info(msg);
                else Log.Error(msg);
            };

            CreateTray();

            _main = new MainWindow(_services, this, _env);
            _main.HideToTrayRequested += (_, _) => HideMainToTray();

            _widget = new WidgetWindow(_services, this, _env);

            _services.Session.StateChanged += OnSessionStateChanged;

            // Global start/stop hotkey (message-only window; must be created on this UI thread).
            Engine.HotkeyManager.Init(_services);

            // A screen unplugged or a resolution change can strand a window outside every monitor.
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            if (_activation is not null) SetupJumpList();

            _main.Show();
            _main.Activate();
            _mainVisible = true;
            _services.Notifier.SetUiVisible("main", true);

            // Teams auto-detect / auto-stop loop.
            _ = System.Threading.Tasks.Task.Run(() =>
                _services.Session.RunAutoDetectAsync(AskYesNo, _cts.Token));

            // Deferred-retry queue (sessions parked after a 429/5xx): background pump.
            _services.Session.StartQueue(_cts.Token);

            // Orphaned-capture recovery (5 s after launch): folders with WAVs but no
            // session.json (e.g. the app was killed mid-recording) get repaired headers,
            // sidecars and a session.json so they list and can be transcribed.
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(5), _cts.Token);
                    // A stored recordings folder that is refused falls back to the default
                    // one. Without a word, the user's earlier meetings would just be gone from the list.
                    if (_services.Paths.RecordingsDirRefused)
                        _services.Notifier.Notify(_services.I18n.T("nf_recordings_dir_refused"));
                    // A recovered Teams folder takes its subject, as at a normal stop.
                    var r = Echo.Core.Storage.OrphanRecovery.Run(_services.Paths.RecordingsDir, _services.Session.SessionDir, Log.Info,
                        renameWithSubject: _services.Session.RenameFolderAtStop);
                    if (r.Recovered > 0)
                        _services.Notifier.Notify(_services.I18n.T("nf_orphans").Replace("{n}", r.Recovered.ToString()));
                }
                catch (Exception ex) { Log.Error("orphan recovery", ex); }
            });

            // Startup update check: after 8 s, if update_auto and update_url are set,
            // check the remote version.json and notify.
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(8), _cts.Token);
                    var s = _services.Settings.Current;
                    if (s.UpdateAuto && !string.IsNullOrWhiteSpace(s.UpdateUrl))
                    {
                        var info = Engine.Updater.Check(s.UpdateUrl!, EchoConstants.AppVersion);
                        if (info is { Available: true })
                        {
                            _services.LastUpdate = info;
                            _services.Notifier.Notify(_services.I18n.T("nf_update_avail").Replace("{v}", info.Version ?? ""));
                        }
                        // An update refused on its signature is said once per launch.
                        if (Bridge.SignatureRefusalNotice(_services.I18n, info) is { } refused)
                            _services.Notifier.Notify(refused);
                    }
                }
                catch { /* startup check is best-effort */ }
            });

            // Startup disk housekeeping (30 s after launch, off the UI thread): purge
            // regenerable _16k intermediates everywhere, and apply the configured
            // audio retention (audio_retention_days).
            _ = System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(30), _cts.Token);
                    var s = _services.Settings.Current;
                    // The sweeper logs its own summary line (sessions + MB), even when nothing was freed.
                    var swept = Echo.Core.Storage.RetentionSweeper.Sweep(
                        _services.Paths.RecordingsDir, s.AudioRetentionDays, s.FailedAudioRetentionDays,
                        DateTime.Now, Log.Info, noticeFailed: true);
                    // A failed meeting's audio is never purged without a word.
                    if (swept.FailedNoticed > 0)
                        _services.Notifier.Notify(_services.I18n.T("nf_failed_purge_notice")
                            .Replace("{n}", swept.FailedNoticed.ToString(System.Globalization.CultureInfo.InvariantCulture))
                            .Replace("{d}", Echo.Core.Storage.RetentionSweeper.FailedPurgeNoticeDays.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
                catch (Exception ex) { Log.Error("retention sweep", ex); /* housekeeping is best-effort */ }
            });

            // Per-user "Installed apps" registration: installed copy only, refreshed each
            // launch so the shown version tracks silent auto-updates. Off-thread, best-effort.
            _ = System.Threading.Tasks.Task.Run(() => Engine.UninstallRegistry.EnsureRegistered());

            Log.Info("Echo initialized.");
        }
        catch (Exception ex)
        {
            Log.Error("initialization failed", ex);
            MessageBox.Show($"Échec du démarrage d'Echo : {ex.Message}\n\nVoir le journal : {_services?.Paths.LogFile}",
                "Echo", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
        }
    }

    // ── tray ────────────────────────────────────────────────────────────────

    private void CreateTray()
    {
        Icon icon;
        try { icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application; }
        catch { icon = SystemIcons.Application; }

        _iconIdle = icon;
        _iconRec = TrayIcons.WithRecordingDot(icon);

        // The tray menu is the one control that is always reachable: it must be able to bring
        // the widget back and to stop a recording when no Echo window is in sight.
        _miOpen = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(ShowMainWindow));
        _miWidget = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(() => ShowWidgetFromUser("tray")));
        _miToggle = new WinForms.ToolStripMenuItem("", null, (_, _) =>
            Engine.HotkeyManager.ToggleRecording(_services, "tray", "nf_started", "nf_stopping"));
        _miQuit = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(() => QuitApp("tray menu")));

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_miOpen);
        menu.Items.Add(_miWidget);
        menu.Items.Add(_miToggle);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_miQuit);
        menu.Opening += (_, _) => RefreshTrayMenu();
        RefreshTrayMenu();

        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "Echo",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMainWindow);
        // Hovering the icon refreshes its tooltip just before Windows shows it.
        _tray.MouseMove += (_, _) => UpdateTrayState();

        // Posted, not waited for: a notification raised by the exit stop (audio stop error) must
        // not wait for a UI thread that is itself waiting for that stop (Windows logoff).
        _services.Notifier.ShowBalloon = msg => Dispatcher.BeginInvoke(() =>
        {
            try
            {
                _tray!.BalloonTipTitle = "Echo";
                _tray.BalloonTipText = msg;
                _tray.ShowBalloonTip(4000);
            }
            catch (Exception ex) { Log.Error("balloon", ex); }
        });
    }

    /// <summary>Labels and availability of the tray menu, recomputed each time it opens (current
    /// language, current recording state).</summary>
    private void RefreshTrayMenu()
    {
        try
        {
            var sm = _services.Session;
            var t = _services.I18n;
            bool capturing = sm.IsRecording || sm.CaptureAlive;
            if (_miOpen is not null) _miOpen.Text = t.T("tray_open");
            if (_miWidget is not null) { _miWidget.Text = t.T("tray_widget"); _miWidget.Enabled = sm.IsRecording; }
            if (_miToggle is not null)
            {
                _miToggle.Text = t.T(capturing ? "tray_stop" : "tray_start");
                _miToggle.Enabled = !sm.IsStopping;
            }
            if (_miQuit is not null) _miQuit.Text = t.T("tray_quit");
        }
        catch (Exception ex) { Log.Error("tray menu", ex); }
    }

    /// <summary>Tray icon and tooltip follow the session: red dot while recording, and a
    /// tooltip that says what Echo is doing.</summary>
    private void UpdateTrayState()
    {
        var tray = _tray;
        if (tray is null) return;
        try
        {
            var sm = _services.Session;
            bool capturing = sm.IsRecording || sm.CaptureAlive;
            string tip = capturing ? _services.I18n.T("tray_tip_rec")
                       : sm.IsBusy ? _services.I18n.T("tray_tip_busy")
                       : "Echo";
            if (tip.Length > 63) tip = tip[..63];   // NotifyIcon.Text limit
            if (tray.Text != tip) tray.Text = tip;
            var icon = capturing && _iconRec is not null ? _iconRec : _iconIdle;
            if (icon is not null && !ReferenceEquals(tray.Icon, icon)) tray.Icon = icon;
        }
        catch (Exception ex) { Log.Error("tray state", ex); }
    }

    /// <summary>Taskbar jump list (right-click on the Echo button): "Show the widget". The task
    /// relaunches Echo with <c>--widget</c>, which hands over to this instance.</summary>
    private void SetupJumpList()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var list = new System.Windows.Shell.JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
            list.JumpItems.Add(new System.Windows.Shell.JumpTask
            {
                Title = _services.I18n.T("tray_widget"),
                Description = _services.I18n.T("jump_widget_desc"),
                ApplicationPath = exe,
                Arguments = SingleInstance.WidgetArg,
                IconResourcePath = exe,
            });
            System.Windows.Shell.JumpList.SetJumpList(this, list);
            list.Apply();
        }
        catch (Exception ex) { Log.Error("jump list", ex); }
    }

    /// <summary>A second launch of Echo asked for the window or the widget (background thread).</summary>
    private void OnActivation(Activation what)
    {
        try
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_quitting || _main is null) return;   // still starting: the window shows by itself
                Log.Info($"[app] activation requested by a second launch: {what}");
                if (what == Activation.ShowWidget) ShowWidgetFromUser("jump list");
                else ShowMainWindow();
            });
        }
        catch { /* app shutting down */ }
    }

    private void OnDisplayChanged(object? sender, EventArgs e)
    {
        try
        {
            Dispatcher.InvokeAsync(async () =>
            {
                // Windows moves the windows itself right after the change: check once it settled.
                try { await System.Threading.Tasks.Task.Delay(800, _cts.Token); } catch { return; }
                try
                {
                    _widget?.KeepOnScreen();
                    if (_mainVisible) _main?.KeepReachable();
                }
                catch (Exception ex) { Log.Error("display change", ex); }
            });
        }
        catch { /* app shutting down */ }
    }

    // ── session state → widget visibility ─────────────────────────────────────

    private EventHandler? _sessionStateRelay;

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        _sessionStateRelay ??= SessionStateRelay(Dispatcher, () => _services.Session.IsRecording, ApplySessionState);
        _sessionStateRelay(sender, e);
    }

    /// <summary>
    /// Handler for <see cref="Engine.SessionManager.StateChanged"/>, raised on whatever thread
    /// changed the state. The recording flag is read when the event fires and the UI work is
    /// POSTED to the dispatcher, never waited for: at a Windows logoff the UI thread is itself
    /// blocked waiting for the stop (OnWindowsSessionEnding), and the stop raises this event,
    /// so a synchronous Invoke here would deadlock until Windows kills the process.
    /// </summary>
    internal static EventHandler SessionStateRelay(Dispatcher dispatcher, Func<bool> isRecording, Action<bool> apply)
        => (_, _) =>
        {
            bool recording;
            try { recording = isRecording(); } catch { return; }
            // BeginInvoke keeps the order of the transitions (same priority, FIFO).
            try { dispatcher.BeginInvoke(() => apply(recording)); }
            catch { /* dispatcher shutting down */ }
        };

    private void ApplySessionState(bool recording)
    {
        // The widget follows the TRANSITIONS only. StateChanged also fires when another
        // meeting finishes its processing: re-showing on every event would bring back a
        // widget the user has just hidden.
        if (recording && !_wasRecording) ShowWidget(byUser: false, "recording started");
        else if (!recording && _wasRecording) HideWidgetWindow("recording stopped");
        _wasRecording = recording;
        UpdateTrayState();
        // Also catches the transcribe/CR phase that begins AFTER the widget auto-hides:
        // work continues with no window visible → balloon.
        UpdateBackgroundPresence();
    }

    // ── IAppShell (window / widget / lifecycle) ────────────────────────────────

    public void WinMinimize() => Dispatcher.Invoke(() => { if (_main is not null) _main.WindowState = WindowState.Minimized; });

    public void WinMaximizeToggle() => Dispatcher.Invoke(() =>
    {
        if (_main is null) return;
        _main.WindowState = _main.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    });

    public void WinCloseToTray() => Dispatcher.Invoke(HideMainToTray);

    public void WinResize(double w, double h) => Dispatcher.Invoke(() =>
    {
        if (_main is null) return;
        _main.Width = Math.Max(800, w);
        _main.Height = Math.Max(560, h);
    });

    public bool WidgetShow()
    {
        if (!_services.Session.IsRecording) return false;
        Dispatcher.Invoke(() => ShowWidget(byUser: true, "main window"));
        return true;
    }

    public void WidgetHide() => Dispatcher.Invoke(() => HideWidgetWindow("hide button"));

    public bool WidgetPin(bool on)
    {
        Dispatcher.Invoke(() => _widget?.SetPinned(on));
        return on;
    }

    public void WidgetResize(double w, double? h) => Dispatcher.Invoke(() => _widget?.ResizeWidget(w, h));

    public void ShowMainWindow() => Dispatcher.Invoke(() =>
    {
        if (_main is null) return;
        _main.Show();
        // Un-minimise only: a window hidden while maximised comes back maximised.
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _ = _main.EnsureWebViewAsync();   // recreate the WebView2 if it was torn down on hide
        _main.KeepReachable();
        _main.BringToFront();
        _mainVisible = true;
        _services.Notifier.SetUiVisible("main", true);
        UpdateBackgroundPresence();
    });

    public string? PickTranscriptFile()
    {
        return Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Importer une réunion (transcript Teams ou fichier audio)",
                Filter = "Transcripts Teams et fichiers audio|*.docx;*.vtt;*.mp3;*.wav;*.m4a;*.aac;*.wma;*.ogg;*.opus;*.flac;*.amr;*.3gp;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi"
                       + "|Transcripts Teams (*.docx;*.vtt)|*.docx;*.vtt"
                       + "|Fichiers audio / vidéo|*.mp3;*.wav;*.m4a;*.aac;*.wma;*.ogg;*.opus;*.flac;*.amr;*.3gp;*.mp4;*.m4v;*.mov;*.mkv;*.webm;*.avi"
                       + "|Tous les fichiers (*.*)|*.*",
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        });
    }

    public string? PickVocabFile()
    {
        return Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Importer un vocabulaire",
                Filter = "Vocabulaire (*.txt;*.md)|*.txt;*.md|Tous les fichiers (*.*)|*.*",
            };
            return dlg.ShowDialog() == true ? dlg.FileName : null;
        });
    }

    public string? PickFolder(string? initialDir)
    {
        return Dispatcher.Invoke(() =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Dossier des enregistrements",
            };
            if (!string.IsNullOrWhiteSpace(initialDir) && System.IO.Directory.Exists(initialDir))
                dlg.InitialDirectory = initialDir;
            return dlg.ShowDialog() == true ? dlg.FolderName : null;
        });
    }

    public bool AskYesNo(string message)
    {
        return Dispatcher.Invoke(() =>
            MessageBox.Show(message, "Echo", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes);
    }

    public void QuitForUpdate() => Dispatcher.Invoke(() => QuitApp("update"));

    // ── helpers ──────────────────────────────────────────────────────────────

    /// <summary>Explicit request to see the widget (tray menu, jump list). Outside a recording
    /// there is nothing to show: say so instead of doing nothing.</summary>
    private void ShowWidgetFromUser(string source)
    {
        if (!_services.Session.IsRecording)
        {
            Log.Info($"[widget] show requested ({source}) outside a recording");
            _services.Notifier.Notify(_services.I18n.T("nf_widget_idle"));
            return;
        }
        ShowWidget(byUser: true, source);
    }

    private void ShowWidget(bool byUser, string source)
    {
        if (_widget is null) return;
        // Reveal, not Show: an already-shown widget that is buried or off screen must come back.
        // Asked for by the user: parked above the clock, so it is always found at the same place.
        _widget.Reveal(activate: byUser, home: byUser);
        _ = _widget.EnsureWebViewAsync();   // lazy-create the widget WebView2 on first show
        if (!_widgetVisible || byUser) Log.Info($"[widget] shown ({source})");
        _widgetVisible = true;
        _services.Notifier.SetUiVisible("widget", true);
        UpdateBackgroundPresence();
    }

    private void HideWidgetWindow(string source)
    {
        if (_widget is null) return;
        if (_widgetVisible) Log.Info($"[widget] hidden ({source})");
        _widget.TeardownWebView();          // release the widget's renderer process while hidden
        _widget.Hide();
        _widgetVisible = false;
        _services.Notifier.SetUiVisible("widget", false);
        UpdateBackgroundPresence();
    }

    private void HideMainToTray()
    {
        var before = WebViewController.MemorySnapshot();
        _services.Notifier.SetUiVisible("main", false);
        _mainVisible = false;
        _main?.TeardownWebView();           // dispose the main WebView2 → recreate on ShowMainWindow
        _main?.Hide();
        Log.Info($"hide main to tray: WS {before.WorkingSetMB} MB, msedgewebview2 x{before.WebViewProcs} (before teardown)");
        // The renderer process exits shortly after Dispose: snapshot again so the gain is visible.
        _ = Dispatcher.InvokeAsync(async () =>
        {
            await System.Threading.Tasks.Task.Delay(1500);
            var after = WebViewController.MemorySnapshot();
            Log.Info($"hide main to tray: WS {after.WorkingSetMB} MB, msedgewebview2 x{after.WebViewProcs} (after teardown)");
        });
        UpdateBackgroundPresence();
    }

    /// <summary>
    /// Perception-of-a-dead-app guard: when the last visible window disappears while work
    /// continues (recording or transcribing/CR), fire ONE tray balloon pointing at the tray
    /// icon. Reset once any window becomes visible again, so it fires at most once per transition.
    /// </summary>
    private void UpdateBackgroundPresence()
    {
        if (_mainVisible || _widgetVisible) { _bgNotified = false; return; }
        bool working = _services.Session.IsBusy;
        if (working && !_bgNotified)
        {
            _bgNotified = true;
            _services.Notifier.Notify(
                "Echo continue en arrière-plan (enregistrement/traitement en cours) : icône près de l'horloge.");
        }
    }

    // ── exit paths ───────────────────────────────────────────────────────────

    private string? _exitReason;
    private bool _quitting;

    /// <summary>Longest wait for the capture to finalise before quitting anyway.</summary>
    private static readonly TimeSpan QuitStopTimeout = TimeSpan.FromSeconds(20);
    /// <summary>Windows gives a few seconds at logoff/shutdown: finalise fast or not at all.</summary>
    private static readonly TimeSpan SessionEndingStopTimeout = TimeSpan.FromSeconds(8);

    private bool English => string.Equals(_services?.Settings.Current.AppLang, "en", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Quit (tray menu, update). While busy: confirm, finalise the capture (bounded wait) so
    /// the WAV headers are written, queue its processing for the next launch, then exit.
    /// </summary>
    private async void QuitApp(string reason)
    {
        if (_quitting) return;
        var sm = _services?.Session;
        try
        {
            if (sm is not null && sm.IsBusy)
            {
                bool capturing = sm.IsRecording || sm.CaptureAlive || sm.IsStopping;
                string msg = (English, capturing, reason == "update") switch
                {
                    (false, true, true) => "Un enregistrement est en cours. Pour installer la mise à jour, Echo va l'arrêter et conserver l'audio ; la transcription se fera au redémarrage.\n\nContinuer ?",
                    (false, true, false) => "Un enregistrement est en cours. Echo va l'arrêter et conserver l'audio avant de quitter ; la transcription se fera au prochain démarrage.\n\nQuitter quand même ?",
                    (false, false, _) => "Un traitement (transcription ou compte rendu) est en cours. Il sera interrompu et repris au prochain démarrage d'Echo.\n\nQuitter quand même ?",
                    (true, true, true) => "A recording is in progress. To install the update, Echo will stop it and keep the audio; transcription will run after the restart.\n\nContinue?",
                    (true, true, false) => "A recording is in progress. Echo will stop it and keep the audio before quitting; transcription will run at the next start.\n\nQuit anyway?",
                    (true, false, _) => "Processing (transcription or minutes) is in progress. It will be interrupted and resumed the next time Echo starts.\n\nQuit anyway?",
                };
                if (MessageBox.Show(msg, "Echo", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    Log.Info($"[app] quit cancelled by the user ({reason}, busy)");
                    return;
                }
            }
            _quitting = true;
            if (sm is not null && (sm.IsRecording || sm.CaptureAlive || sm.IsStopping))
            {
                Log.Info($"[app] quit ({reason}): finalising the recording first");
                var stop = System.Threading.Tasks.Task.Run(() => sm.StopForExitAsync(reason));
                var done = await System.Threading.Tasks.Task.WhenAny(stop, System.Threading.Tasks.Task.Delay(QuitStopTimeout));
                if (done != stop) Log.Error($"[app] quit ({reason}): capture not finalised after {QuitStopTimeout.TotalSeconds:0} s, quitting anyway");
            }
        }
        catch (Exception ex) { Log.Error("quit: stop", ex); }
        _exitReason = reason;
        ShutdownNow();
    }

    private void OnWindowsSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        _exitReason = $"Windows {e.ReasonSessionEnding}";
        Log.Info($"[app] Windows session ending ({e.ReasonSessionEnding}): finalising");
        _quitting = true;
        try
        {
            var sm = _services?.Session;
            if (sm is not null && (sm.IsRecording || sm.CaptureAlive || sm.IsStopping))
            {
                // Off the UI thread: the stop awaits internally and would deadlock on this
                // dispatcher if we blocked it with a continuation posted back here.
                var stop = System.Threading.Tasks.Task.Run(() => sm.StopForExitAsync(e.ReasonSessionEnding.ToString()));
                if (!stop.Wait(SessionEndingStopTimeout))
                    Log.Error($"[app] capture not finalised within {SessionEndingStopTimeout.TotalSeconds:0} s of the session end");
            }
        }
        catch (Exception ex) { Log.Error("session ending: stop", ex); }
        try { if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); _tray = null; } } catch { }
    }

    private void ShutdownNow()
    {
        try
        {
            _cts.Cancel();
            try { Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; } catch { }
            try { _activation?.Dispose(); _activation = null; } catch { }
            if (_main is not null) { _main.ForceClose = true; _main.Close(); }
            _widget?.Close();
            if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        }
        catch (Exception ex) { Log.Error("quit", ex); }
        finally
        {
            try { _mutex?.ReleaseMutex(); } catch { }
            Current.Shutdown();
        }
    }
}
