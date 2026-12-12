using System.Collections.Concurrent;
using CommunityToolkit.WinUI;
using Sefirah.Data.AppDatabase.Repository;
using Sefirah.Data.Models;
using Sefirah.Helpers;
using Sefirah.Services;
using Sefirah.ViewModels;
using Sefirah.Views.WindowViews;
using Windows.Storage.Streams;

namespace Sefirah.Features;

public class CallFeature(
    IPlatformNotificationHandler platformNotificationHandler,
    IPhoneLineService phoneLineService,
    ISessionManager sessionManager,
    CallLogRepository callLogRepository,
    ContactRepository contactRepository,
    IDeviceManager deviceManager,
    ILogger logger) : ICallFeature
{
    private CallWindow? ActiveCallWindow { get; set; }
    public CallSessionViewModel? PrimaryCall { get; private set; }
    public CallSessionViewModel? SecondaryCall { get; private set; }

    public event EventHandler? ActiveCallChanged;

    public Task InitializeAsync()
    {
        phoneLineService.CallStateChanged += OnPhoneLineCallStateChanged;
        sessionManager.ConnectionStatusChanged += OnConnectionStatusChanged;
        return Task.CompletedTask;
    }

    // A route change takes a few seconds, and the phone reports its calls again right after it.
    private static readonly TimeSpan ReconnectTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReportTime = TimeSpan.FromSeconds(8);

    /// <summary>App calls have no phone number. Their IDs come from the phone and start with this.</summary>
    private const string AppCallPrefix = "app_";

    /// <summary>
    /// Calls that get a call window, by notification tag: the ones answered from this PC and the ones made from the phone.
    /// Null until the phone confirms an answer.
    /// </summary>
    private readonly ConcurrentDictionary<string, RemotePhoneCall?> answeredCalls = new();

    // Longer than any carrier rings, for when the connection is lost before the phone reports the end.
    private static readonly TimeSpan MaxRingTime = TimeSpan.FromMinutes(2);

    // Windows announces a call over Bluetooth at about the same time as the phone does.
    private static readonly TimeSpan WindowsCallGrace = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan WindowsCallAge = TimeSpan.FromSeconds(10);

    /// <summary>When Windows last reported a call, by Bluetooth line.</summary>
    private readonly ConcurrentDictionary<string, long> windowsCalls = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> callsShownByWindows = new();

    /// <summary>The latest report of calls made from the phone, until it is clear whether Windows shows them itself.</summary>
    private readonly ConcurrentDictionary<string, CallInfo> outgoingCalls = new();

    /// <summary>Calls ringing on a phone by notification tag. The value tells a repeated call from the earlier one.</summary>
    private readonly ConcurrentDictionary<string, object> ringingCalls = new();
    private readonly ConcurrentDictionary<string, bool> declinedCalls = new();

    public async Task HandleCallInfoAsync(PairedDevice device, CallInfo callInfo)
    {
        var callId = callInfo.CallId ?? callInfo.PhoneNumber;
        var callTag = BuildCallTag(device.Id, callId);
        ringingCalls.TryRemove(callTag, out _);
        var declinedHere = declinedCalls.TryRemove(callTag, out _);
        var shownByWindows = callsShownByWindows.TryRemove(callTag, out _);

        try
        {
            if (shownByWindows && callInfo.CallState is not CallState.Ringing)
            {
                // The phone reports changes too, such as the other end answering.
                if (callInfo.CallState is CallState.InProgress) callsShownByWindows[callTag] = true;
                return;
            }

            await UpdateAnsweredCallAsync(device, callId, callTag, callInfo);

            if (callInfo.CallState is CallState.InProgress or CallState.Ended || (callInfo.CallState is CallState.MissedCall && declinedHere))
            {
                await platformNotificationHandler.RemoveNotificationByTag(callTag);
                return;
            }

            var ringing = new object();
            if (callInfo.CallState is CallState.Ringing)
            {
                ringingCalls[callTag] = ringing;

                if (MayBeShownByWindows(device, callInfo))
                {
                    await Task.Delay(WindowsCallGrace);
                    if (!IsRinging()) return;

                    if (IsReportedByWindows(device))
                    {
                        ringingCalls.TryRemove(callTag, out _);
                        callsShownByWindows[callTag] = true;
                        return;
                    }
                }
            }

            var (caller, icon) = await GetCallerAsync(device.Id, callInfo);
            var title = callInfo switch
            {
                { CallState: not CallState.Ringing } => "CallMissed".GetLocalizedResource(),
                { IsVideo: true } => "CallIncomingVideo".GetLocalizedResource(),
                _ => "CallIncoming".GetLocalizedResource(),
            };
            if (!string.IsNullOrEmpty(callInfo.AppName))
                title = $"{callInfo.AppName} · {title}";

            if (callInfo.CallState is not CallState.Ringing)
            {
                await platformNotificationHandler.ShowCallNotification(title, caller, callTag, callInfo.CallState, icon);
                return;
            }

            // Answered or ended while the contact was loading.
            if (!IsRinging()) return;

            await platformNotificationHandler.ShowCallNotification(title, caller, callTag, callInfo.CallState, icon,
                callInfo.CanControl ? (device.Id, callId) : null);

            await Task.Delay(MaxRingTime);
            if (IsRinging() && ringingCalls.TryRemove(callTag, out _))
                await platformNotificationHandler.RemoveNotificationByTag(callTag);

            bool IsRinging() => ringingCalls.TryGetValue(callTag, out var current) && ReferenceEquals(current, ringing);
        }
        catch (Exception ex)
        {
            logger.Error($"Error handling call info from device {device.Id}", ex);
        }
    }

    /// <summary>
    /// Windows shows the call itself when its Bluetooth line works. The line can look ready long after the phone left or
    /// broke off, so after <see cref="WindowsCallGrace"/> go by <see cref="IsReportedByWindows"/>.
    /// </summary>
    private bool MayBeShownByWindows(PairedDevice device, CallInfo callInfo) =>
        callInfo.CallId is null && !string.IsNullOrEmpty(device.CallsTransportDeviceId) && phoneLineService.LineStatus is CallingLineStatus.Ready;

    private bool IsReportedByWindows(PairedDevice device) =>
        windowsCalls.TryGetValue(device.CallsTransportDeviceId!, out var reportedAt) &&
        Environment.TickCount64 - reportedAt < WindowsCallAge.TotalMilliseconds;

    /// <summary>The call must be announced even when its contact or picture can't be loaded.</summary>
    private async Task<(string Name, Uri? Icon)> GetCallerAsync(string deviceId, CallInfo callInfo)
    {
        if (callInfo.CallId is not null)
        {
            return (string.IsNullOrEmpty(callInfo.CallerName) ? "CallUnknownCaller".GetLocalizedResource() : callInfo.CallerName,
                await ImageHelper.SaveToTemporaryFileFromBase64Async(callInfo.CallerPhoto));
        }

        if (string.IsNullOrEmpty(callInfo.PhoneNumber))
            return (string.IsNullOrEmpty(callInfo.CallerName) ? "CallUnknownCaller".GetLocalizedResource() : callInfo.CallerName, null);

        var name = callInfo.ContactInfo?.DisplayName;
        try
        {
            if (callInfo.ContactInfo is not null)
                await contactRepository.SaveContactAsync(deviceId, callInfo.ContactInfo);

            var contact = contactRepository.GetContact(deviceId, callInfo.PhoneNumber, name);
            if (!string.IsNullOrEmpty(contact.DisplayName))
                name = contact.DisplayName;

            return (name ?? callInfo.PhoneNumber, contact.HasAvatar ? await contact.GetToastAvatarUriAsync() : null);
        }
        catch (Exception ex)
        {
            logger.Warn("Could not load the caller's contact", ex);
            return (name ?? callInfo.PhoneNumber, null);
        }
    }

    /// <summary>Opens, updates or closes the window of a call that was answered from this PC or made from the phone.</summary>
    private async Task UpdateAnsweredCallAsync(PairedDevice device, string callId, string callTag, CallInfo callInfo)
    {
        if (callInfo.CallState is not CallState.InProgress)
        {
            // Still ringing, such as when the phone reports it again after a route change. The answer is on its way.
            if (callInfo.CallState is CallState.Ringing && answeredCalls.TryGetValue(callTag, out var pending) && pending is null) return;

            outgoingCalls.TryRemove(callTag, out _);
            if (answeredCalls.TryRemove(callTag, out var ended))
                ended?.MarkEnded();
            return;
        }

        if (!answeredCalls.ContainsKey(callTag))
        {
            if (!callInfo.IsOutgoing) return;

            if (MayBeShownByWindows(device, callInfo))
            {
                var isWaiting = outgoingCalls.ContainsKey(callTag);
                outgoingCalls[callTag] = callInfo;
                if (isWaiting) return;

                await Task.Delay(WindowsCallGrace);
                // Ended in the meantime, or answered.
                if (!outgoingCalls.TryRemove(callTag, out var latest)) return;
                callInfo = latest;

                if (IsReportedByWindows(device))
                {
                    callsShownByWindows[callTag] = true;
                    return;
                }
            }
        }

        var call = new RemotePhoneCall(device, callTag, callInfo, action => ControlRemoteCallAsync(device.Id, callId, action));
        if (!answeredCalls.TryAdd(callTag, call) && !answeredCalls.TryUpdate(callTag, call, null))
        {
            if (answeredCalls.TryGetValue(callTag, out var shown)) shown?.Confirm(callInfo);
            return;
        }

        var (caller, icon) = await GetCallerAsync(device.Id, callInfo);
        var avatar = icon is null ? null : RandomAccessStreamReference.CreateFromUri(icon);
        await AddSessionAsync(call, () => Task.FromResult(callInfo.CallId is null && callInfo.PhoneNumber.Length > 0
            ? contactRepository.GetContact(device.Id, callInfo.PhoneNumber, caller)
            : new Contact(callInfo.PhoneNumber, caller, avatar is not null, avatar)));
        // Ended while the window was opening.
        if (call.Status is CallingPhoneCallStatus.Ended) call.MarkEnded();
    }

    private void OnConnectionStatusChanged(object? sender, PairedDevice device)
    {
        // The end of a call can't be missed for good. Either the phone says that it goes on, or its window closes.
        foreach (var (callTag, call) in answeredCalls)
        {
            if (call?.Device.Id == device.Id)
                _ = EndUnlessConfirmedAsync(callTag, call, device.IsConnected ? ReportTime : ReconnectTime);
        }
    }

    private async Task EndUnlessConfirmedAsync(string callTag, RemotePhoneCall call, TimeSpan timeout)
    {
        var confirmation = call.Confirmation;
        await Task.Delay(timeout);
        if (!ReferenceEquals(confirmation, call.Confirmation) ||
            !answeredCalls.TryRemove(KeyValuePair.Create<string, RemotePhoneCall?>(callTag, call)))
            return;

        logger.Info("Closing a call window because the phone no longer reports the call");
        call.MarkEnded();
    }

    public async Task<bool> ControlRemoteCallAsync(string deviceId, string callId, CallActionType action)
    {
        var device = deviceManager.FindDeviceById(deviceId);
        if (device is not { IsConnected: true })
        {
            logger.Warn($"Could not {action} the call because the phone is no longer connected");
            await platformNotificationHandler.ShowCallNotification("CallPhoneNotConnected".GetLocalizedResource(),
                "CallUseYourPhone".GetLocalizedResource(), BuildCallTag(deviceId, callId), CallState.MissedCall);
            return false;
        }

        if (action is CallActionType.Decline)
            declinedCalls[BuildCallTag(deviceId, callId)] = true;
        else if (action is CallActionType.Answer)
            answeredCalls[BuildCallTag(deviceId, callId)] = null;

        var isAppCall = callId.StartsWith(AppCallPrefix, StringComparison.Ordinal);
        device.SendMessage(new CallAction { PhoneNumber = isAppCall ? string.Empty : callId, CallId = isAppCall ? callId : null, ActionType = action });
        return true;
    }

    private static readonly TimeSpan DialTime = TimeSpan.FromSeconds(8);

    /// <summary>The phone reports the call about this long after it starts. Another click until then is not another call.</summary>
    private static readonly TimeSpan RedialTime = TimeSpan.FromSeconds(3);

    private int isDialing;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<DialStatus>> dialResults = new();

    public async Task DialAsync(string phoneNumber)
    {
        phoneNumber = phoneNumber.Trim();
        if (phoneNumber.Length == 0 || Interlocked.Exchange(ref isDialing, 1) == 1) return;

        try
        {
            if (await phoneLineService.DialAsync(phoneNumber) || deviceManager.ActiveDevice is not { } device) return;

            logger.Info("Calling through the phone, as Windows' Bluetooth line isn't ready");
            var problem = await DialOnPhoneAsync(device, phoneNumber);
            if (problem is null)
            {
                await Task.Delay(RedialTime);
                return;
            }

            logger.Warn($"The phone did not make the call: {problem}");
            await platformNotificationHandler.ShowCallNotification("CallNotMade".GetLocalizedResource(),
                problem.GetLocalizedResource(), $"dial_{device.Id}", CallState.MissedCall);
        }
        catch (Exception ex)
        {
            logger.Error("Could not make the call", ex);
        }
        finally
        {
            Volatile.Write(ref isDialing, 0);
        }
    }

    /// <returns>The resource that says what went wrong, or null.</returns>
    private async Task<string?> DialOnPhoneAsync(PairedDevice device, string phoneNumber)
    {
        if (!device.IsConnected) return "CallPhoneNotConnected";

        var result = new TaskCompletionSource<DialStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        dialResults[device.Id] = result;
        try
        {
            device.SendMessage(new CallAction { PhoneNumber = phoneNumber, ActionType = CallActionType.Dial });
            return await result.Task.WaitAsync(DialTime) switch
            {
                DialStatus.Started => null,
                DialStatus.NotAllowed => "CallNotAllowedOnPhone",
                _ => "CallFailedOnPhone",
            };
        }
        catch (TimeoutException)
        {
            return "CallNoAnswerFromPhone";
        }
        finally
        {
            dialResults.TryRemove(device.Id, out _);
        }
    }

    public void HandleDialResult(PairedDevice device, DialResult result)
    {
        if (dialResults.TryGetValue(device.Id, out var pending)) pending.TrySetResult(result.Status);
    }

    private static string BuildCallTag(string deviceId, string callId) => $"call_{deviceId}_{callId}";

    private async void OnPhoneLineCallStateChanged(object? sender, IPhoneCall call)
    {
        var callId = call.CallId;
        try
        {
            if (!string.IsNullOrEmpty(call.TransportDeviceId))
                windowsCalls[call.TransportDeviceId] = Environment.TickCount64;

            switch (call.Status)
            {
                case CallingPhoneCallStatus.Ended:
                case CallingPhoneCallStatus.Lost:
                    await platformNotificationHandler.RemoveNotificationsByTagAndGroup(callId, Constants.Notification.IncomingPhoneCallGroup);
                    call.Dispose();
                    break;

                case CallingPhoneCallStatus.Incoming:
                {
                    var title = "CallIncoming".GetLocalizedResource();
                    var (displayName, _, avatarUri) = await GetContactInfoAsync(call);
                    var transportDeviceId = call.TransportDeviceId;
                    call.Dispose();
                    try
                    {
                        await platformNotificationHandler.ShowCallNotification(callId, transportDeviceId, title, displayName, avatarUri);
                    }
                    catch (Exception ex)
                    {
                        logger.Debug($"Failed to show incoming call notification for {callId}.", ex);
                    }
                    break;
                }

                default:
                    await AddSessionAsync(call, () => GetContactAsync(call));
                    break;
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"Failed to handle call state change for {callId}.", ex);
            call.Dispose();
        }
    }

    private async Task AddSessionAsync(IPhoneCall call, Func<Task<Contact>> getContact)
    {
        var callId = call.CallId;
        await App.MainWindow.DispatcherQueue.EnqueueAsync(async () =>
        {
            try
            {
                if (PrimaryCall?.CallId == callId || SecondaryCall?.CallId == callId)
                {
                    call.Dispose();
                    return;
                }

                CallSessionViewModel? newSession = null;

                if (PrimaryCall is null)
                {
                    var callerContact = await getContact();
                    newSession = new CallSessionViewModel(call, callerContact);
                    PrimaryCall = newSession;
                }
                else if (SecondaryCall is null)
                {
                    var callerContact = await getContact();
                    newSession = new CallSessionViewModel(call, callerContact);
                    SecondaryCall = newSession;
                }
                else
                {
                    // more than 2 calls isn't supported
                    call.Dispose();
                    return;
                }

                newSession.SessionEnded += OnSessionEnded;

                // Keep the currently active (non-held) call in the primary slot.
                // When a second call arrives and becomes active, promote it to primary.
                if (PrimaryCall is not null && SecondaryCall is not null
                    && PrimaryCall.PhoneCall.Status is CallingPhoneCallStatus.Held
                    && SecondaryCall.PhoneCall.Status is not CallingPhoneCallStatus.Held)
                {
                    (PrimaryCall, SecondaryCall) = (SecondaryCall, PrimaryCall);
                }

                await platformNotificationHandler.RemoveNotificationsByTagAndGroup(callId, Constants.Notification.IncomingPhoneCallGroup);

                ActiveCallChanged?.Invoke(this, EventArgs.Empty);
                if (ActiveCallWindow is null)
                {
                    var window = new CallWindow();
                    // Closed by the user. The next call needs a new one.
                    window.Closed += (_, _) =>
                    {
                        if (ReferenceEquals(ActiveCallWindow, window)) ActiveCallWindow = null;
                    };
                    ActiveCallWindow = window;
                }
                UpdateActiveCallWindowSize();
            }
            catch (Exception ex)
            {
                logger.Error($"Failed to create call session for {callId}.", ex);
                call.Dispose();
            }
        });
    }

    private void OnSessionEnded(object? sender, EventArgs e)
    {
        var endedCallId = (sender as CallSessionViewModel)?.CallId;
        if (string.IsNullOrWhiteSpace(endedCallId))
        {
            return;
        }

        var sessionsChanged = false;

        if (PrimaryCall?.CallId == endedCallId)
        {
            var disposedPrimary = PrimaryCall;
            disposedPrimary.SessionEnded -= OnSessionEnded;
            disposedPrimary.Dispose();
            PrimaryCall = SecondaryCall;
            SecondaryCall = null;
            sessionsChanged = true;
        }
        else if (SecondaryCall?.CallId == endedCallId)
        {
            var disposedSecondary = SecondaryCall;
            disposedSecondary.SessionEnded -= OnSessionEnded;
            disposedSecondary.Dispose();
            SecondaryCall = null;
            sessionsChanged = true;
        }

        if (!sessionsChanged)
        {
            return;
        }

        ActiveCallChanged?.Invoke(this, EventArgs.Empty);

        if (PrimaryCall is null)
        {
            ActiveCallWindow?.Close();
            ActiveCallWindow = null;
        }
        else
        {
            UpdateActiveCallWindowSize();
        }
    }

    public async Task SwapCallsAsync()
    {
        if (PrimaryCall is null || SecondaryCall is null)
            return;

        if (PrimaryCall.PhoneCall.Status is CallingPhoneCallStatus.Talking)
            await PrimaryCall.PhoneCall.HoldAsync();

        if (SecondaryCall.PhoneCall.Status is CallingPhoneCallStatus.Held)
            await SecondaryCall.PhoneCall.ResumeFromHoldAsync();

        (PrimaryCall, SecondaryCall) = (SecondaryCall, PrimaryCall);
        ActiveCallChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateActiveCallWindowSize()
    {
        ActiveCallWindow?.UpdateWindowSize(SecondaryCall is not null);
    }

    private async Task<Contact> GetContactAsync(IPhoneCall call)
    {
        var info = await call.GetPhoneCallInfoAsync();
        return contactRepository.GetContact(ResolveDeviceId(call), info.PhoneNumber, info.DisplayName);
    }

    private async Task<(string displayName, string phoneNumber, Uri? avatarUri)> GetContactInfoAsync(IPhoneCall call)
    {
        var info = await call.GetPhoneCallInfoAsync();
        var contact = contactRepository.GetContact(ResolveDeviceId(call), info.PhoneNumber, info.DisplayName);
        var avatarUri = contact.HasAvatar ? await contact.GetToastAvatarUriAsync() : null;
        return (contact.DisplayName, info.PhoneNumber, avatarUri);
    }

    private string? ResolveDeviceId(IPhoneCall call) => deviceManager.FindDeviceByTransportId(call.TransportDeviceId)?.Id ?? deviceManager.ActiveDevice?.Id;
}
