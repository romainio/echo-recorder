using NAudio.CoreAudioApi;

namespace Echo.Audio;

/// <summary>
/// Volume/mute guard for endpoint loopback.
/// Before a non-physical endpoint capture, un-mutes the render endpoint and floors
/// its volume to 1% so the loopback mix isn't 100% silent. Never throws: capture
/// proceeds regardless (best-effort, respects the user by never raising volume loud).
/// What was changed is reported (log) and put back when the recording stops
/// (<see cref="Restore"/>), unless the user changed it in the meantime.
/// </summary>
public static class AudioGuard
{
    /// <summary>1% floor applied when the endpoint is near-muted (user-respect choice).</summary>
    public const float VolumeFloor = 0.01f;

    public sealed record GuardResult(bool? MutedBefore, float? VolumeBefore,
        IReadOnlyList<string> Actions, string? Error, string? DeviceId = null)
    {
        public bool Unmuted => Actions.Contains("demute");
        public bool VolumeRaised => Actions.Any(a => a.StartsWith("volume", StringComparison.Ordinal));
        public bool Changed => Unmuted || VolumeRaised;

        /// <summary>One line for the log: what Echo changed on the speakers.</summary>
        public string Describe()
            => (Unmuted ? "son reactive (etait coupe)" : "")
               + (Unmuted && VolumeRaised ? ", " : "")
               + (VolumeRaised ? $"volume {VolumeBefore ?? 0:0.000} -> {VolumeFloor:0.000}" : "");
    }

    public static GuardResult EnsureEndpointAudible()
    {
        var actions = new List<string>();
        try
        {
            using var enumr = new MMDeviceEnumerator();
            var dev = enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var vol = dev.AudioEndpointVolume;
            string? id = null;
            try { id = dev.ID; } catch { /* diagnostics only */ }

            bool muted = vol.Mute;
            float scalar = vol.MasterVolumeLevelScalar;

            if (muted)
            {
                try { vol.Mute = false; actions.Add("demute"); }
                catch { /* ignore */ }
            }
            if (scalar < VolumeFloor)
            {
                try
                {
                    vol.MasterVolumeLevelScalar = VolumeFloor;
                    actions.Add($"volume {scalar:0.000}->{VolumeFloor:0.000}");
                }
                catch { /* ignore */ }
            }
            return new GuardResult(muted, scalar, actions, null, id);
        }
        catch (Exception ex)
        {
            // Endpoint unavailable / COM failure: never block capture.
            return new GuardResult(null, null, actions, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// What to put back at the end of the recording. Only on the same device, and only what
    /// is still exactly as Echo left it: a volume the user moved, or a mute the user set
    /// again, during the meeting is theirs.
    /// </summary>
    internal static (bool Mute, float? Volume) RestorePlan(GuardResult applied, string? deviceNow, bool mutedNow, float volumeNow)
    {
        if (!applied.Changed || applied.DeviceId is null || deviceNow != applied.DeviceId) return (false, null);
        bool volumeUntouched = !applied.VolumeRaised || Math.Abs(volumeNow - VolumeFloor) < 0.0005f;
        if (!volumeUntouched || mutedNow) return (false, null);
        return (applied.Unmuted, applied.VolumeRaised ? applied.VolumeBefore : null);
    }

    /// <summary>Put the speakers back as they were before <see cref="EnsureEndpointAudible"/>
    /// (see <see cref="RestorePlan"/>). Returns a line for the log, or null when nothing was
    /// changed. Never throws.</summary>
    public static string? Restore(GuardResult applied)
    {
        if (!applied.Changed) return null;
        try
        {
            using var enumr = new MMDeviceEnumerator();
            var dev = enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var vol = dev.AudioEndpointVolume;
            var (mute, volume) = RestorePlan(applied, dev.ID, vol.Mute, vol.MasterVolumeLevelScalar);
            if (!mute && volume is null)
                return "etat du haut-parleur laisse tel quel (modifie pendant la reunion ou autre peripherique)";
            if (volume is { } v) vol.MasterVolumeLevelScalar = v;
            if (mute) vol.Mute = true;
            return "etat du haut-parleur retabli (" + (mute ? "coupe" : "") + (mute && volume is not null ? ", " : "")
                   + (volume is { } v2 ? $"volume {v2:0.000}" : "") + ")";
        }
        catch (Exception ex)
        {
            return "retablissement du haut-parleur impossible (" + ex.GetType().Name + ")";
        }
    }

    /// <summary>Friendly name of the default render endpoint (diagnostics), or null.</summary>
    public static string? DefaultRenderName()
    {
        try
        {
            using var enumr = new MMDeviceEnumerator();
            return enumr.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).FriendlyName;
        }
        catch
        {
            return null;
        }
    }
}
