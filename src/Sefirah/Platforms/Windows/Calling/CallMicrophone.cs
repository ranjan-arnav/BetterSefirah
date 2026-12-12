using NAudio.CoreAudioApi;
using Windows.ApplicationModel.Calls;
using WinRTPhoneCall = Windows.ApplicationModel.Calls.PhoneCall;

namespace Sefirah.Platforms.Windows.Calling;

/// <summary>
/// Mutes a call whose sound is on this PC. Muting the call only mutes the phone's own microphone, while the caller hears
/// the one of this PC. Its earlier state comes back when the call is unmuted or ends, or when the app closes.
/// </summary>
internal static class CallMicrophone
{
    private static readonly Lock gate = new();
    private static string? mutedCallId;
    private static WinRTPhoneCall? watchedCall;
    private static readonly List<(string Id, bool WasMuted)> mutedMicrophones = [];

    static CallMicrophone() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();

    public static bool IsMuted(string callId)
    {
        lock (gate) return mutedCallId == callId;
    }

    /// <returns>Whether a microphone of this PC is muted now.</returns>
    public static bool Mute(string callId, ILogger logger)
    {
        lock (gate)
        {
            if (mutedCallId == callId) return true;
            RestoreLocked();
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                foreach (var role in new[] { Role.Communications, Role.Multimedia })
                {
                    if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Capture, role)) continue;
                    var microphone = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, role);
                    if (mutedMicrophones.Any(m => m.Id == microphone.ID)) continue;

                    mutedMicrophones.Add((microphone.ID, microphone.AudioEndpointVolume.Mute));
                    microphone.AudioEndpointVolume.Mute = true;
                    logger.Info($"Muted {microphone.FriendlyName} for the call");
                }
            }
            catch (Exception ex)
            {
                logger.Warn("Could not mute this PC's microphone", ex);
            }

            if (mutedMicrophones.Count == 0) return false;
            mutedCallId = callId;
            watchedCall = WinRTPhoneCall.GetFromId(callId);
            if (watchedCall is not null) watchedCall.StatusChanged += OnStatusChanged;
            return true;
        }
    }

    public static void Unmute(string callId)
    {
        lock (gate)
        {
            if (mutedCallId == callId) RestoreLocked();
        }
    }

    private static void OnStatusChanged(WinRTPhoneCall sender, object args)
    {
        if (sender.Status is PhoneCallStatus.Ended or PhoneCallStatus.Lost) Unmute(sender.CallId);
    }

    private static void Restore()
    {
        lock (gate) RestoreLocked();
    }

    private static void RestoreLocked()
    {
        if (watchedCall is not null) watchedCall.StatusChanged -= OnStatusChanged;
        watchedCall = null;
        mutedCallId = null;
        if (mutedMicrophones.Count == 0) return;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var (id, wasMuted) in mutedMicrophones)
            {
                try
                {
                    enumerator.GetDevice(id).AudioEndpointVolume.Mute = wasMuted;
                }
                catch
                {
                    // Unplugged in the meantime.
                }
            }
        }
        finally
        {
            mutedMicrophones.Clear();
        }
    }
}
