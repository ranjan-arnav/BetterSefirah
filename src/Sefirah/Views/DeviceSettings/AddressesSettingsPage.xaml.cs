using Sefirah.ViewModels.Settings;
using Sefirah.Data.Models;
using Sefirah.Services.Socket;

namespace Sefirah.Views.DeviceSettings;

public sealed partial class AddressesSettingsPage : Page
{
    public DeviceSettingsViewModel ViewModel
    {
        get => (DeviceSettingsViewModel)DataContext;
        private set => DataContext = value;
    }

    public AddressesSettingsPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        
        if (e.Parameter is DeviceSettingsViewModel viewModel)
        {
            ViewModel = viewModel;
            BluetoothLinkSwitch.IsOn = ViewModel.Device.DeviceSettings.BluetoothLink;
            ConnectionPriorityBox.SelectedIndex = ViewModel.Device.DeviceSettings.PreferRelay ? 1 : 0;
            RelayStatus.Text = string.IsNullOrEmpty(ViewModel.Device.DeviceSettings.MobileRelayCode)
                ? "MobileRelayDisabled".GetLocalizedResource()
                : "MobileRelayConfigured".GetLocalizedResource();
        }
    }

    private void OnAddressEnabledChanged(object sender, RoutedEventArgs e)
    {
        ViewModel.SaveDevice();
    }

    private void OnBluetoothLinkToggled(object sender, RoutedEventArgs e)
    {
        ViewModel.Device.DeviceSettings.BluetoothLink = BluetoothLinkSwitch.IsOn;
    }

    private void OnConnectionPriorityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ViewModel is null || ConnectionPriorityBox.SelectedIndex < 0) return;
        var preferRelay = ConnectionPriorityBox.SelectedIndex == 1;
        if (ViewModel.Device.DeviceSettings.PreferRelay == preferRelay) return;

        ViewModel.Device.DeviceSettings.PreferRelay = preferRelay;
        // The phone chooses the connection, so it needs to know at once.
        ViewModel.Device.SendMessage(new ConnectionPriority { PreferRelay = preferRelay });
    }

    private void OnSaveRelay(object sender, RoutedEventArgs e)
    {
        var code = RelayCodeBox.Password.Trim();
        if (MobileRelay.Parse(code) is null)
        {
            RelayStatus.Text = "MobileRelayInvalidCode".GetLocalizedResource();
            return;
        }

        ViewModel.Device.DeviceSettings.MobileRelayCode = code;
        RelayCodeBox.Password = string.Empty;
        RelayStatus.Text = "MobileRelayConfigured".GetLocalizedResource();
    }

    private void OnDisableRelay(object sender, RoutedEventArgs e)
    {
        ViewModel.Device.DeviceSettings.MobileRelayCode = string.Empty;
        RelayCodeBox.Password = string.Empty;
        RelayStatus.Text = "MobileRelayDisabled".GetLocalizedResource();
    }
}

