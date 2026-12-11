namespace Sefirah.Data.Contracts;

public interface IPhoneLineService
{
    CallingLineStatus LineStatus { get; }

    event EventHandler<CallingLineStatus>? LineStatusChanged;

    event EventHandler<IPhoneCall>? CallStateChanged;

    Task InitializeAsync();

    Task RefreshStateAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<(string TransportId, string Name)>> GetPairedBluetoothPhonesAsync();

    Task SelectBluetoothPhoneAsync(string transportId);

    Task DialAsync(string phoneNumber, CancellationToken cancellationToken = default);
}
