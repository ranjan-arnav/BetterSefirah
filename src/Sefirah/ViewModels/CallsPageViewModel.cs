using CommunityToolkit.WinUI;
using Sefirah.Data.AppDatabase.Repository;
using Sefirah.Data.Models;
using Sefirah.Dialogs;
using Windows.System;

namespace Sefirah.ViewModels;

public sealed partial class CallsPageViewModel : BaseViewModel
{
    #region Services
    private readonly IPhoneLineService phoneLineService = Ioc.Default.GetRequiredService<IPhoneLineService>();
    private readonly IBluetoothPairingService bluetoothPairingService = Ioc.Default.GetRequiredService<IBluetoothPairingService>();
    private readonly ICallFeature callFeature = Ioc.Default.GetRequiredService<ICallFeature>();
    private readonly ISessionManager sessionManager = Ioc.Default.GetRequiredService<ISessionManager>();
    private readonly IDeviceManager deviceManager = Ioc.Default.GetRequiredService<IDeviceManager>();
    private readonly CallLogRepository callLogRepository = Ioc.Default.GetRequiredService<CallLogRepository>();
    private readonly ContactRepository contactRepository = Ioc.Default.GetRequiredService<ContactRepository>();
    #endregion

    public ObservableCollection<CallLog> CallLogs { get; } = [];

    #region Properties

    public PairedDevice? ActiveDevice => deviceManager.ActiveDevice;
    public bool IsStandaloneCalling => ActiveDevice is null;
    public bool ShowCallLogEmpty => ActiveDevice is not null && !IsLoadingCallLogs && CallLogs.Count == 0;
    public bool ShowCallLogList => !IsLoadingCallLogs && CallLogs.Count > 0;
    public string BluetoothSetupDescription => (IsStandaloneCalling ? "StandaloneBluetoothInstructions" : "BluetoothPairing/Description").GetLocalizedResource();
    public string BluetoothSetupButtonText => (IsStandaloneCalling ? "ChooseBluetoothPhone" : "BluetoothPairingAction").GetLocalizedResource();
    public string DialerSetupButtonText => (IsStandaloneCalling ? "ChooseBluetoothPhone" : "CallWithPcAudio").GetLocalizedResource();

    [ObservableProperty]
    public partial bool ShowCallingUnsupportedPanel { get; set; }

    [ObservableProperty]
    public partial bool ShowBluetoothPairingPanel { get; set; }

    [ObservableProperty]
    public partial bool ShowDialer { get; set; }

    /// <summary>Below the dialer, to choose or pair a phone for calls with the audio on this PC.</summary>
    [ObservableProperty]
    public partial bool ShowBluetoothSetupButton { get; set; }

    [ObservableProperty]
    public partial bool ShowBluetoothEnablePanel { get; set; }

    [ObservableProperty]
    public partial bool ShowBluetoothAdapterNotFoundPanel { get; set; }

    [ObservableProperty]
    public partial bool IsCallingSetupError { get; set; }

    [ObservableProperty] 
    public partial string PhoneNumber { get; set; }

    partial void OnPhoneNumberChanged(string oldValue, string newValue)
    {
        if (string.IsNullOrEmpty(newValue))
        {
            DialContact = null;
            return;
        }
        
        DialContact = ActiveDevice is { } device ? contactRepository.LookupContact(device.Id, newValue) : null;
    }

    [ObservableProperty]
    public partial CallLog? SelectedCallLog { get; set; }

    [ObservableProperty]
    public partial Contact? DialContact { get; set; }

    private bool isLoadingCallLogs;
    public bool IsLoadingCallLogs
    {
        get => isLoadingCallLogs;
        private set
        {
            if (SetProperty(ref isLoadingCallLogs, value))
            {
                OnPropertyChanged(nameof(ShowCallLogEmpty));
                OnPropertyChanged(nameof(ShowCallLogList));
            }
        }
    }

    #endregion

    public CallsPageViewModel()
    {
        PhoneNumber = string.Empty;
        deviceManager.ActiveDeviceChanged += OnActiveDeviceChanged;
        phoneLineService.LineStatusChanged += OnLineStatusChanged;
        sessionManager.ConnectionStatusChanged += OnConnectionStatusChanged;
        callLogRepository.CallLogUpdated += OnCallLogUpdated;
        LoadCallLogs();
        ApplyCallingLineStatus(phoneLineService.LineStatus);
    }


    private void OnLineStatusChanged(object? sender, CallingLineStatus status)
    {
        App.MainWindow.DispatcherQueue.EnqueueAsync(() => ApplyCallingLineStatus(status));
    }

    private void OnConnectionStatusChanged(object? sender, PairedDevice device)
    {
        if (device.Id == ActiveDevice?.Id)
            App.MainWindow.DispatcherQueue.EnqueueAsync(() => ApplyCallingLineStatus(phoneLineService.LineStatus));
    }

    private void OnActiveDeviceChanged(object? sender, PairedDevice? activeDevice)
    {
        App.MainWindow.DispatcherQueue.EnqueueAsync(() => 
        {
            OnPropertyChanged(nameof(ActiveDevice));
            OnPropertyChanged(nameof(IsStandaloneCalling));
            OnPropertyChanged(nameof(ShowCallLogEmpty));
            OnPropertyChanged(nameof(BluetoothSetupDescription));
            OnPropertyChanged(nameof(BluetoothSetupButtonText));
            OnPropertyChanged(nameof(DialerSetupButtonText));
            ApplyCallingLineStatus(phoneLineService.LineStatus);
            LoadCallLogs();
            ClearDialContactVisual();
        });
    }


    private void ClearDialContactVisual()
    {
        DialContact = null;
    }

    private void OnCallLogUpdated(object? sender, (string deviceId, CallLog callLog) args)
    {
        var (deviceId, callLog) = args;
        if (!string.Equals(deviceManager.ActiveDevice?.Id, deviceId, StringComparison.Ordinal)) return;

        App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
        {
            var existing = CallLogs.FirstOrDefault(log => log.CallLogId == callLog.CallLogId);
            if (existing is not null)
            {
                var existingIndex = CallLogs.IndexOf(existing);
                CallLogs.RemoveAt(existingIndex);
                InsertOrdered(callLog);
                return;
            }

            InsertOrdered(callLog);

            OnPropertyChanged(nameof(ShowCallLogEmpty));
            OnPropertyChanged(nameof(ShowCallLogList));
        });
    }

    private async void LoadCallLogs()
    {
        SelectedCallLog = null;
        if (ActiveDevice is null)
        {
            CallLogs.Clear();
            OnPropertyChanged(nameof(ShowCallLogList));
            return;
        }

        try
        {
            IsLoadingCallLogs = true;
            var logs = await callLogRepository.GetCallLogsAsync(ActiveDevice.Id);
            CallLogs.Clear();
            CallLogs.AddRange(logs);
        }
        finally
        {
            IsLoadingCallLogs = false;
        }
    }

    private void InsertOrdered(CallLog callLog)
    {
        var index = 0;
        while (index < CallLogs.Count && CallLogs[index].TimestampMillis >= callLog.TimestampMillis)
        {
            index++;
        }

        CallLogs.Insert(index, callLog);
    }

    private void ApplyCallingLineStatus(CallingLineStatus status)
    {
        ShowBluetoothEnablePanel = false;
        ShowBluetoothAdapterNotFoundPanel = false;
        ShowBluetoothPairingPanel = false;
        ShowDialer = false;
        IsCallingSetupError = false;
        ShowCallingUnsupportedPanel = false;
        ShowBluetoothSetupButton = IsStandaloneCalling;

        // Without the Bluetooth line, the phone makes the call itself and keeps the audio.
        if (ActiveDevice is { IsConnected: true })
        {
            ShowDialer = true;
            ShowBluetoothSetupButton = status is CallingLineStatus.DeviceNotPaired or CallingLineStatus.TransportMissing;
            return;
        }

        switch (status)
        {
            case CallingLineStatus.NotSupported:
                ShowCallingUnsupportedPanel = true;
                break;
            case CallingLineStatus.BluetoothAdapterNotFound:
                ShowBluetoothAdapterNotFoundPanel = true;
                break;
            case CallingLineStatus.BluetoothAdapterOff:
                ShowBluetoothEnablePanel = true;
                ShowBluetoothPairingPanel = false;
                break;

            case CallingLineStatus.NotLinked:
            case CallingLineStatus.DeviceNotPaired:
            case CallingLineStatus.TransportMissing:
                ShowBluetoothEnablePanel = false;
                ShowBluetoothPairingPanel = true;
                break;

            case CallingLineStatus.RegistrationAccessDenied:
                IsCallingSetupError = true;
                break;

            case CallingLineStatus.Ready:
                ShowDialer = true;
                break;
        }
    }


    public List<Contact> SearchContacts(string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText) || ActiveDevice is null) return [];
        return contactRepository.SearchContacts(ActiveDevice.Id, searchText);
    }

    public void ApplyContactToDialer(Contact contact)
    {
        PhoneNumber = contact.Address;
        DialContact = contact;
    }

    public void ApplySearchQueryAsNumber(string? query)
    {
        var q = query?.Trim();
        if (string.IsNullOrEmpty(q)) return;

        ClearDialContactVisual();
        PhoneNumber = q;
    }

    public async Task RetryCallingSetupAsync()
    {
        await phoneLineService.RefreshStateAsync();
    }

    public async Task EnableBluetoothAsync()
    {
        if (!await bluetoothPairingService.TryEnableBluetoothAsync()) return;

        //await bluetoothPairingService.RefreshAsync();
    }

    public async Task DialAsync()
    {
        await callFeature.DialAsync(PhoneNumber);
    }

    public void ToggleSelectingCallLog(CallLog callLog)
    {
        if (SelectedCallLog == callLog)
        {
            callLog.IsSelected = false;
            SelectedCallLog = null;
        }
        else
        {
            SelectedCallLog?.IsSelected = false;
            SelectedCallLog = null;
            callLog.IsSelected = true;
            SelectedCallLog = callLog;
        }
    }

    public async Task DialSelectedCallLogAsync(CallLog callLog)
    {
        var number = callLog.CallContact.Address;
        if (string.IsNullOrWhiteSpace(number)) return;

        await callFeature.DialAsync(number);
    }

    [RelayCommand]
    private void AppendDialKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        ClearDialContactVisual();
        PhoneNumber += key;
    }

    [RelayCommand]
    private void RemoveLastDialDigit()
    {
        if (PhoneNumber.Length == 0) return;
        ClearDialContactVisual();
        PhoneNumber = PhoneNumber[..^1];
    }

    [RelayCommand]
    private void ClearDial()
    {
        ClearDialContactVisual();
        PhoneNumber = string.Empty;
    }

    [RelayCommand]
    private async Task BeginPairBluetoothAsync()
    {
        var root = App.MainWindow.Content?.XamlRoot;
        if (root is null) return;

        if (!bluetoothPairingService.IsBluetoothRadioOn && !await bluetoothPairingService.TryEnableBluetoothAsync())
        {
            Logger.Warn("Bluetooth is unavailable or could not be turned on.");
            return;
        }

        if (ActiveDevice is { } device)
        {
            var setupDialog = new BluetoothSetupDialog(device) { XamlRoot = root };
            await setupDialog.ShowAsync();
            return;
        }

        await ChooseBluetoothPhoneAsync(root);
    }

    private async Task ChooseBluetoothPhoneAsync(XamlRoot root)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "ChooseBluetoothPhone".GetLocalizedResource(),
            CloseButtonText = "Cancel".GetLocalizedResource(),
        };

        IReadOnlyList<(string TransportId, string Name)> phones;
        try
        {
            phones = await phoneLineService.GetPairedBluetoothPhonesAsync();
        }
        catch (Exception ex)
        {
            Logger.Warn("Could not list paired Bluetooth phones", ex);
            phones = [];
        }

        if (phones.Count == 0)
        {
            dialog.Content = new TextBlock
            {
                Text = "NoPairedBluetoothPhones".GetLocalizedResource(),
                TextWrapping = TextWrapping.Wrap,
            };
            dialog.PrimaryButtonText = "OpenBluetoothSettings".GetLocalizedResource();
            if (await dialog.ShowAsync() is ContentDialogResult.Primary)
                await Launcher.LaunchUriAsync(new Uri("ms-settings:bluetooth"));
            return;
        }

        var list = new ListView { ItemsSource = phones.Select(phone => phone.Name).ToArray(), MaxHeight = 240 };
        dialog.Content = list;
        dialog.PrimaryButtonText = "Connect".GetLocalizedResource();
        dialog.IsPrimaryButtonEnabled = false;
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedIndex >= 0;
        if (await dialog.ShowAsync() is ContentDialogResult.Primary && list.SelectedIndex >= 0)
            await phoneLineService.SelectBluetoothPhoneAsync(phones[list.SelectedIndex].TransportId);
    }
}
