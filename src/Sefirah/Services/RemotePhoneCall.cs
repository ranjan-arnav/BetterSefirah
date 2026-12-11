using Sefirah.Data.Models;

namespace Sefirah.Services;

/// <summary>A call that runs on the phone, with its audio there. This PC only shows and controls it.</summary>
public sealed partial class RemotePhoneCall(PairedDevice device, string callId, CallInfo info, Func<CallActionType, Task<bool>> control) : IPhoneCall
{
    public PairedDevice Device { get; } = device;
    public string CallId { get; } = callId;
    public string TransportDeviceId => string.Empty;
    public CallingPhoneCallStatus Status { get; private set; } = info.IsConnecting ? CallingPhoneCallStatus.Dialing : CallingPhoneCallStatus.Talking;
    public CallingPhoneCallAudioDevice AudioDevice => CallingPhoneCallAudioDevice.Unknown;
    public bool IsMuted { get; private set; } = info.IsMuted;
    public bool CanHold => false;
    public bool CanMute => info.CanControl;

    /// <summary>Changes whenever the phone confirms that the call goes on.</summary>
    internal object Confirmation { get; private set; } = new();

    public event EventHandler? StatusChanged;
    public event EventHandler? IsMutedChanged;
    public event EventHandler? AudioDeviceChanged { add { } remove { } }

    internal void Confirm(CallInfo update)
    {
        Confirmation = new();
        if (Status is CallingPhoneCallStatus.Dialing && !update.IsConnecting)
        {
            Status = CallingPhoneCallStatus.Talking;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        if (IsMuted == update.IsMuted) return;

        IsMuted = update.IsMuted;
        IsMutedChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void MarkEnded()
    {
        Status = CallingPhoneCallStatus.Ended;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<CallingPhoneCallOperationStatus> EndAsync()
    {
        var result = await SendAsync(CallActionType.End);
        // Nobody would report the end. The call itself goes on without this PC.
        if (result is CallingPhoneCallOperationStatus.ConnectionLost) MarkEnded();
        return result;
    }

    public Task<CallingPhoneCallOperationStatus> MuteAsync() => SendAsync(CallActionType.Mute);
    public Task<CallingPhoneCallOperationStatus> UnmuteAsync() => SendAsync(CallActionType.Unmute);

    private async Task<CallingPhoneCallOperationStatus> SendAsync(CallActionType action) =>
        await control(action) ? CallingPhoneCallOperationStatus.Succeeded : CallingPhoneCallOperationStatus.ConnectionLost;

    private static readonly Task<CallingPhoneCallOperationStatus> NotSupported = Task.FromResult(CallingPhoneCallOperationStatus.OtherFailure);
    public Task<CallingPhoneCallOperationStatus> ChangeAudioDeviceAsync(CallingPhoneCallAudioDevice device) => NotSupported;
    public Task<CallingPhoneCallOperationStatus> AcceptIncomingAsync() => NotSupported;
    public Task<CallingPhoneCallOperationStatus> RejectIncomingAsync() => NotSupported;
    public Task<CallingPhoneCallOperationStatus> HoldAsync() => NotSupported;
    public Task<CallingPhoneCallOperationStatus> ResumeFromHoldAsync() => NotSupported;

    public Task<IPhoneCallInfo> GetPhoneCallInfoAsync() =>
        Task.FromResult<IPhoneCallInfo>(new Info(info.CallerName ?? info.ContactInfo?.DisplayName ?? string.Empty, info.PhoneNumber));

    private sealed record Info(string DisplayName, string PhoneNumber) : IPhoneCallInfo;

    public void Dispose() { }
}
