using Sefirah.Data.Models;
using Sefirah.ViewModels;

namespace Sefirah.Data.Contracts;

public interface ICallFeature : IFeature
{
    /// <summary>
    /// Handles incoming call info from a device: shows a notification when there is an incoming or active call.
    /// </summary>
    Task HandleCallInfoAsync(PairedDevice device, CallInfo callInfo);

    /// <summary>
    /// Controls a call on the phone. The audio stays on the phone.
    /// </summary>
    /// <param name="callId">The phone number, or the ID of an app call.</param>
    /// <returns>Whether the phone could be asked.</returns>
    Task<bool> ControlRemoteCallAsync(string deviceId, string callId, CallActionType action);

    /// <summary>
    /// Calls a number with Windows' Bluetooth line when it works, which brings the audio to this PC, or else on the phone.
    /// </summary>
    Task DialAsync(string phoneNumber);

    void HandleDialResult(PairedDevice device, DialResult result);

    CallSessionViewModel? PrimaryCall { get; }

    CallSessionViewModel? SecondaryCall { get; }

    event EventHandler? ActiveCallChanged;

    Task SwapCallsAsync();
}
