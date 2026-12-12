using System.Collections.Concurrent;
using Sefirah.Data.AppDatabase.Repository;
using Sefirah.Data.Models;
using Sefirah.Platforms.Windows.Bluetooth;
using Sefirah.Platforms.Windows.Utilities;
using Windows.ApplicationModel.Calls;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Sefirah.Platforms.Windows.Calling;

public sealed class PhoneLineService(
    ILogger logger,
    BluetoothRadioManager bluetoothRadioManager,
    IDeviceManager deviceManager,
    DeviceRepository deviceRepository) : IPhoneLineService
{
    private const string PairedDeviceAddressKey = "System.Devices.Aep.DeviceAddress";
    private const string BluetoothDeviceAddressKey = "System.DeviceInterface.Bluetooth.DeviceAddress";

    private readonly ConcurrentDictionary<string, DeviceInformation> pltDeviceById = new();
    private readonly ConcurrentDictionary<Guid, PhoneLine> phoneLinesByLineId = new();

    private DeviceWatcher? pltDeviceWatcher;
    private PhoneLineWatcher? phoneLineWatcher;
    private readonly SemaphoreSlim refreshLock = new(1);
    private bool initialized;

    /// <summary>Tries the line again while it can't connect, such as when the phone's Bluetooth isn't connected yet.</summary>
    private CancellationTokenSource? retry;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];

    private PairedDevice? ActiveDevice => deviceManager.ActiveDevice;
    private string? StandaloneTransportId =>
        ApplicationData.Current.LocalSettings.Values[Constants.LocalSettings.StandaloneBluetoothPhone] as string;
    private string? ActiveTransportId => ActiveDevice is { } device ? device.CallsTransportDeviceId : StandaloneTransportId;
    private readonly bool supportsCallControl = CallingFeatureUtils.SupportsCallControlApis();

    public CallingLineStatus LineStatus { get; private set; } = CallingLineStatus.NotLinked;

    public event EventHandler<CallingLineStatus>? LineStatusChanged;
    public event EventHandler<IPhoneCall>? CallStateChanged;

    public async Task InitializeAsync()
    {
        var contractOk = CallingFeatureUtils.IsBluetoothCallingSupportedByPlatform();
        if (!contractOk)
            logger.Warn("CallsPhoneContract v5 not present on this OS.");

        var transportApisOk = CallingFeatureUtils.TryUnlockPhoneLineTransportDeviceAPIs(logger);
        if (!transportApisOk)
            logger.Warn("Phone line transport LAF not unlocked.");

        var callingSupported = contractOk && transportApisOk;
        if (!callingSupported) 
        {
            SetLineStatus(CallingLineStatus.NotSupported);
            return;
        }

        if (!supportsCallControl)
            logger.Info("CallsPhoneContract v6 not present");

        if (!await bluetoothRadioManager.RefreshAsync()) 
        {
            SetLineStatus(CallingLineStatus.BluetoothAdapterNotFound);
            return;
        }

        deviceManager.ActiveDeviceChanged += OnActiveDeviceChanged;
        bluetoothRadioManager.RadioStateChanged += OnBluetoothRadioStateChanged;

        try
        {
            pltDeviceWatcher = DeviceInformation.CreateWatcher(PhoneLineTransportDevice.GetDeviceSelector(), [BluetoothDeviceAddressKey]);
            pltDeviceWatcher.Added += OnPltDeviceAdded;
            pltDeviceWatcher.Removed += OnPltDeviceRemoved;
            pltDeviceWatcher.Updated += OnPltDeviceUpdated;
            pltDeviceWatcher.Start();
            logger.Debug("Phone line transport watcher started");
        }
        catch (Exception ex)
        {
            logger.Error("Error creating phone line transport watcher", ex);
        }

        await StartPhoneLineWatcherAsync();

        if (supportsCallControl)
            PhoneCallManager.CallStateChanged += OnCallStateChanged;

        initialized = true;
        await RefreshStateAsync();
    }

    private async Task StartPhoneLineWatcherAsync()
    {
        try
        {
            var store = await PhoneCallManager.RequestStoreAsync();
            phoneLineWatcher = store.RequestLineWatcher();
            phoneLineWatcher.LineAdded += OnPhoneLineAdded;
            phoneLineWatcher.LineRemoved += OnPhoneLineRemoved;
            phoneLineWatcher.Stopped += OnPhoneLineWatcherStopped;
            phoneLineWatcher.LineUpdated += OnPhoneLineUpdated;
            phoneLineWatcher.Start();
        }
        catch (Exception ex)
        {
            logger.Error("Failed to start PhoneLine watcher", ex);
            phoneLineWatcher = null;
        }
    }

    private async void OnPhoneLineUpdated(PhoneLineWatcher sender, PhoneLineWatcherEventArgs args)
    {
        var line = await PhoneLine.FromIdAsync(args.LineId);
        if (line is null) return;

        logger.Debug($"PhoneLine updated {args.LineId} (DisplayName={line.DisplayName})");
        phoneLinesByLineId[args.LineId] = line;
        await RefreshStateAsync();
        if (supportsCallControl)
            CheckActiveCalls(line);
    }

    private void OnPhoneLineWatcherStopped(PhoneLineWatcher sender, object args) => logger.Warn("PhoneLine watcher stopped");

    private async void OnPhoneLineAdded(PhoneLineWatcher sender, PhoneLineWatcherEventArgs args)
    {
        var line = await PhoneLine.FromIdAsync(args.LineId);
        if (line is null) return; 

        logger.Debug($"PhoneLine added/updated {args.LineId} (DisplayName={line.DisplayName})");
        phoneLinesByLineId[args.LineId] = line;
        await RefreshStateAsync();
        if (supportsCallControl)
            CheckActiveCalls(line);
    }

    private async void OnPhoneLineRemoved(PhoneLineWatcher sender, PhoneLineWatcherEventArgs args)
    {
        logger.Debug($"PhoneLine removed {args.LineId}");
        phoneLinesByLineId.TryRemove(args.LineId, out _);
        await RefreshStateAsync();
    }

    private async void OnCallStateChanged(object? sender, object e)
    {
        // Windows knows the phone is there. Its audio can only come to this PC with the line connected.
        if (LineStatus is not CallingLineStatus.Ready) await RefreshStateAsync();
        CheckActiveCalls();
    }

    private async void CheckActiveCalls(PhoneLine line)
    {
        try
        {
            var transportId = line.TransportDeviceId;
            if (!ShouldHandleCalls(transportId)) return;

            var result = await line.GetAllActivePhoneCallsAsync();
            foreach (var activeCall in result.AllActivePhoneCalls)
            {
                if (ShouldHandleCalls(transportId))
                    CallStateChanged?.Invoke(this, new PhoneCall(activeCall, transportId));
            }
        }
        catch (Exception ex)
        {
            logger.Error($"Failed to read active calls for line {line.Id}", ex);
        }
    }

    private async void CheckActiveCalls()
    {
        var seenCallIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (lineId, line) in phoneLinesByLineId)
        {
            try
            {
                var transportId = line.TransportDeviceId;
                if (!ShouldHandleCalls(transportId)) continue;

                var result = await line.GetAllActivePhoneCallsAsync();
                foreach (var activeCall in result.AllActivePhoneCalls)
                {
                    if (ShouldHandleCalls(transportId) && seenCallIds.Add(activeCall.CallId))
                        CallStateChanged?.Invoke(this, new PhoneCall(activeCall, transportId));
                }
            }
            catch (Exception ex)
            {
                logger.Error($"Failed to read active calls for line {lineId}", ex);
            }
        }
    }

    private bool ShouldHandleCalls(string? transportId) =>
        !string.IsNullOrEmpty(transportId) &&
        (ActiveDevice is not null || string.Equals(transportId, StandaloneTransportId, StringComparison.OrdinalIgnoreCase));

    public async Task<IReadOnlyList<(string TransportId, string Name)>> GetPairedBluetoothPhonesAsync()
    {
        var devices = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            [PairedDeviceAddressKey], DeviceInformationKind.AssociationEndpoint);
        var transports = await DeviceInformation.FindAllAsync(PhoneLineTransportDevice.GetDeviceSelector(), [BluetoothDeviceAddressKey]);

        return (from device in devices
                let address = device.Properties.TryGetValue(PairedDeviceAddressKey, out var value) ? value as string : null
                where !string.IsNullOrWhiteSpace(address)
                from transport in transports
                where DoBluetoothCallingAddressesMatch(transport, address!) && !string.IsNullOrWhiteSpace(transport.Id)
                let name = string.IsNullOrWhiteSpace(device.Name) ? transport.Name : device.Name
                orderby name
                select (transport.Id, name)).DistinctBy(phone => phone.Id).ToArray();
    }

    public async Task SelectBluetoothPhoneAsync(string transportId)
    {
        if (ActiveDevice is not null || string.IsNullOrWhiteSpace(transportId)) return;

        if (!string.Equals(transportId, StandaloneTransportId, StringComparison.OrdinalIgnoreCase))
        {
            ApplicationData.Current.LocalSettings.Values[Constants.LocalSettings.StandaloneBluetoothPhone] = transportId;
            SetLineStatus(CallingLineStatus.NotLinked);
        }
        await RefreshStateAsync();
        if (supportsCallControl && FindLineByTransport(transportId) is { } line)
            CheckActiveCalls(line);
    }

    public async Task<bool> DialAsync(string phoneNumber, CancellationToken cancellationToken = default)
    {
        if (LineStatus is not CallingLineStatus.Ready || string.IsNullOrWhiteSpace(phoneNumber)) return false;

        // The line still looks ready after the phone left or Windows lost it.
        await RefreshStateAsync(cancellationToken);
        var transportId = ActiveTransportId;
        if (LineStatus is not CallingLineStatus.Ready || string.IsNullOrEmpty(transportId)) return false;

        var line = FindLineByTransport(transportId);
        if (line is null)
        {
            logger.Debug($"No dialable line for transport {transportId}");
            return false;
        }

        try
        {
            if (!supportsCallControl)
            {
                // contract v5
                line.Dial(phoneNumber, phoneNumber);
                return true;
            }

            var result = await line.DialWithResultAsync(phoneNumber, phoneNumber);
            var phoneCall = result.DialedCall;

            if (phoneCall is null)
            {
                logger.Warn($"Windows could not make the call ({result.DialCallStatus})");
                return false;
            }

            logger.Info("Calling through Windows' Bluetooth line");
            CallStateChanged?.Invoke(this, new PhoneCall(phoneCall, transportId));
            logger.Info($"Moving the new call's audio to this PC: {await phoneCall.ChangeAudioDeviceAsync(PhoneCallAudioDevice.LocalDevice)}");
            return true;
        }
        catch (Exception ex)
        {
            logger.Error("DialAsync failed", ex);
            return false;
        }
    }

    private async void OnActiveDeviceChanged(object? sender, PairedDevice? device)
    {
        await RefreshStateAsync();
    }

    public async Task RefreshStateAsync(CancellationToken cancellationToken = default)
    {
        if (!initialized) return;

        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            if (bluetoothRadioManager.RadioState is not RadioState.On)
            {
                SetLineStatus(CallingLineStatus.BluetoothAdapterOff);
                return;
            }

            var device = ActiveDevice;
            var transportId = device is null ? StandaloneTransportId : device.CallsTransportDeviceId;

            if (string.IsNullOrWhiteSpace(transportId))
            {
                if (device is null || !TryFindTransport(device.BluetoothAddress, device.Name, out transportId))
                {
                    SetLineStatus(CallingLineStatus.DeviceNotPaired);
                    return;
                }
                await SaveTransportIdAsync(device, transportId);
            }

            var status = await ConnectTransportAsync(transportId, cancellationToken);
            if (device == ActiveDevice && string.Equals(transportId, ActiveTransportId, StringComparison.OrdinalIgnoreCase))
            {
                SetLineStatus(status);
                ScheduleRetry(status);
            }
        }
        finally
        {
            refreshLock.Release();
        }
    }

    private void ScheduleRetry(CallingLineStatus status)
    {
        if (status is not CallingLineStatus.NotLinked)
        {
            retry?.Cancel();
            retry = null;
            return;
        }
        if (retry is not null) return;

        var cancellation = retry = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            foreach (var delay in RetryDelays.Concat(Enumerable.Repeat(RetryDelays[^1], int.MaxValue)))
            {
                await Task.Delay(delay, cancellation.Token);
                if (LineStatus is not CallingLineStatus.NotLinked) break;
                // Called from the loop: a status other than NotLinked ends it there.
                await RefreshStateAsync(cancellation.Token);
            }
        }, cancellation.Token).ContinueWith(_ =>
        {
            if (ReferenceEquals(retry, cancellation)) retry = null;
        }, TaskScheduler.Default);
    }

    private async Task<CallingLineStatus> ConnectTransportAsync(string transportDeviceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transportDeviceId)) return CallingLineStatus.NotLinked;

        try
        {
            var pltDevice = PhoneLineTransportDevice.FromId(transportDeviceId);
            if (pltDevice is null)
            {
                logger.Debug($"phoneline was null for {transportDeviceId}");
                return CallingLineStatus.TransportMissing;
            }

            var access = await pltDevice.RequestAccessAsync();
            cancellationToken.ThrowIfCancellationRequested();
            if (access is not DeviceAccessStatus.Allowed)
            {
                logger.Debug($"Access not allowed for {transportDeviceId}: {access}");
                return CallingLineStatus.RegistrationAccessDenied;
            }

            if (!pltDevice.IsRegistered())
            {
                // Only one app can hold the line. Phone Link takes it back when it is set up for calls.
                logger.Info($"Registering for the phone line of {transportDeviceId}, which another app may have held");
                pltDevice.RegisterApp();
            }

            if (!pltDevice.IsRegistered())
            {
                logger.Warn($"Registration failed for {transportDeviceId} — another app may own this line.");
                return CallingLineStatus.RegistrationAccessDenied;
            }

            if (!await pltDevice.ConnectAsync())
            {
                logger.Warn($"ConnectAsync returned false for {transportDeviceId}");
                return CallingLineStatus.NotLinked;
            }

            var line = FindLineByTransport(transportDeviceId);
            if (line is null)
            {
                logger.Debug($"No dialable PhoneLine for transport {transportDeviceId}");
                return CallingLineStatus.NotLinked;
            }

            return CallingLineStatus.Ready;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Warn($"ConnectTransportAsync failed for {transportDeviceId}", ex);
            return CallingLineStatus.NotLinked;
        }
    }

    private void SetLineStatus(CallingLineStatus status)
    {
        if (status != LineStatus) logger.Info($"Phone line: {status}");
        LineStatus = status;
        LineStatusChanged?.Invoke(this, status);
    }

    private async void OnBluetoothRadioStateChanged(RadioState radioState)
    {   
        await RefreshStateAsync();
    }

    private async void OnPltDeviceAdded(DeviceWatcher sender, DeviceInformation args)
    {
        logger.Debug($"PLT watcher added transport {args.Id} (Name={args.Name})");
        pltDeviceById[args.Id] = args;
        await RefreshStateAsync();
    }

    private async void OnPltDeviceUpdated(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        if (pltDeviceById.TryGetValue(args.Id, out var deviceInfo))
        {
            deviceInfo.Update(args);
            logger.Debug($"PLT watcher updated transport {args.Id}");
            await RefreshStateAsync();
        }
    }

    private async void OnPltDeviceRemoved(DeviceWatcher sender, DeviceInformationUpdate args)
    {
        logger.Debug($"PLT watcher removed transport {args.Id}");
        pltDeviceById.TryRemove(args.Id, out _);

        await RefreshStateAsync();
    }

    private async Task SaveTransportIdAsync(PairedDevice device, string? transportId)
    {
        device.CallsTransportDeviceId = transportId;

        var entity = await deviceRepository.GetPairedDevice(device.Id).ConfigureAwait(false);
        if (entity is null) return;
        entity.CallsTransportDeviceId = transportId;
        deviceRepository.AddOrUpdateRemoteDevice(entity);
    }

    private PhoneLine? FindLineByTransport(string transportDeviceId) =>
        phoneLinesByLineId.Values.Where(p => p.CanDial).FirstOrDefault(pl => string.Equals(pl.TransportDeviceId, transportDeviceId, StringComparison.OrdinalIgnoreCase));

    private bool TryFindTransport(string? btAddress, string deviceName, out string transportId)
    {
        if (TryFindTransportByBluetoothAddress(btAddress, out transportId))
        {
            return true;
        }

        if (TryFindTransportByName(deviceName, out transportId))
        {
            return true;
        }

        return false;
    }

    private bool TryFindTransportByBluetoothAddress(string? bluetoothAddress, out string transportId)
    {
        transportId = string.Empty;
        if (string.IsNullOrWhiteSpace(bluetoothAddress))
            return false;

        var matches = pltDeviceById.Values
            .Where(d => DoBluetoothCallingAddressesMatch(d, bluetoothAddress))
            .Select(d => d.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (matches.Length == 1)
        {
            transportId = matches[0];
            return true;
        }

        return false;
    }

    private bool TryFindTransportByName(string deviceName, out string transportId)
    {
        transportId = string.Empty;

        var byWatcher = pltDeviceById.Values
            .Where(d => IsNameMatch(deviceName, d.Name))
            .Select(d => d.Id)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (byWatcher.Length == 1)
        {
            transportId = byWatcher[0];
            return true;
        }

        var byPhoneLine = phoneLinesByLineId.Values
            .Where(line => IsNameMatch(deviceName, line.DisplayName))
            .Select(line => line.TransportDeviceId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (byPhoneLine.Length == 1)
        {
            transportId = byPhoneLine[0];
            return true;
        }

        return false;
    }

    // Phone-line transport watcher entries expose the Bluetooth MAC on the interface key, while AEP
    // address can be null in this watcher context. Use the interface address for transport matching.
    private static bool DoBluetoothCallingAddressesMatch(DeviceInformation incomingDeviceInformation, string bluetoothAddress)
    {
        var normalizedStoredAddress = bluetoothAddress.Replace(":", string.Empty);
        if (incomingDeviceInformation.Properties.TryGetValue(BluetoothDeviceAddressKey, out var value) && value is string incomingBluetoothAddress)
        {
            return string.Equals(normalizedStoredAddress, incomingBluetoothAddress, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }


    private static bool IsNameMatch(string target, string? candidate) =>
        !string.IsNullOrEmpty(candidate) &&
        string.Equals(target.Trim(), candidate.Trim(), StringComparison.OrdinalIgnoreCase);
}
