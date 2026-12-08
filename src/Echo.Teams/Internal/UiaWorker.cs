using System.Collections.Concurrent;
using FlaUI.UIA3;

namespace Echo.Teams.Internal;

/// <summary>
/// A dedicated MTA background thread that owns exactly one <see cref="UIA3Automation"/>
/// instance and serialises all UIA work onto it. UI Automation bulk tree walks must run
/// on an MTA thread (never a WinForms/WPF STA thread), and a <c>UIA3Automation</c> is not
/// safe to share across threads; this class enforces both. Short synchronous calls
/// (InMeeting / ReadMeetingInfo / HealthCheck) marshal here; the fast speaker
/// <c>WatchAsync</c> loop uses its own separate MTA thread + automation so it never
/// blocks these calls.
/// </summary>
internal sealed class UiaWorker : IDisposable
{
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly Action<string>? _log;
    private UIA3Automation? _automation;

    public UiaWorker(Action<string>? log)
    {
        _log = log;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Echo.Teams.UIA",
        };
        _thread.SetApartmentState(ApartmentState.MTA); // must be set before Start()
        _thread.Start();
    }

    private void Run()
    {
        try
        {
            _automation = new UIA3Automation(); // CoInitializeEx (MTA) happens for this thread
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[Echo.Teams] UIA init failed: {ex.Message}");
        }

        foreach (var work in _queue.GetConsumingEnumerable())
        {
            try { work(); }
            catch { /* per-item errors are surfaced to the caller via Invoke */ }
        }

        try { _automation?.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>Longest wait for one UIA call, so a hung Teams (UIA provider not answering) cannot
    /// block the caller forever (the start of a recording, the auto-detect loop).</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Runs <paramref name="fn"/> on the MTA thread and blocks for its result, at most
    /// <paramref name="timeout"/> (<see cref="DefaultTimeout"/>); then throws
    /// <see cref="TimeoutException"/>. The late call still completes on the worker thread and
    /// its result is dropped; the calls queued behind it run once it returns.</summary>
    public T Invoke<T>(Func<UIA3Automation, T> fn, TimeSpan? timeout = null)
    {
        T result = default!;
        Exception? error = null;
        // Not disposed on a timeout: the late work item still signals it.
        var done = new ManualResetEventSlim(false);

        _queue.Add(() =>
        {
            try
            {
                var automation = _automation ?? throw new InvalidOperationException("UIA automation not initialised.");
                result = fn(automation);
            }
            catch (Exception ex) { error = ex; }
            finally { done.Set(); }
        });

        if (!done.Wait(timeout ?? DefaultTimeout))
        {
            _log?.Invoke($"[Echo.Teams] UIA call timed out after {(timeout ?? DefaultTimeout).TotalSeconds:0.#} s");
            throw new TimeoutException("UI Automation call timed out.");
        }
        done.Dispose();
        if (error != null) throw error;
        return result;
    }

    public void Dispose()
    {
        try { _queue.CompleteAdding(); } catch { /* ignore */ }
        try { _thread.Join(2000); } catch { /* ignore */ }
        try { _queue.Dispose(); } catch { /* ignore */ }
    }
}
