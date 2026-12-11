namespace Sefirah.Platforms.Desktop.Services;

public sealed class PhoneLineService : IPhoneLineService
{
    public CallingLineStatus LineStatus => CallingLineStatus.NotSupported;

    public event EventHandler<CallingLineStatus>? LineStatusChanged;

    public event EventHandler<IPhoneCall>? CallStateChanged;

    public Task InitializeAsync() => Task.CompletedTask;

    public Task RefreshStateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<IReadOnlyList<(string TransportId, string Name)>> GetPairedBluetoothPhonesAsync() =>
        Task.FromResult<IReadOnlyList<(string TransportId, string Name)>>([]);

    public Task SelectBluetoothPhoneAsync(string transportId) => Task.CompletedTask;

    public Task<bool> DialAsync(string phoneNumber, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
