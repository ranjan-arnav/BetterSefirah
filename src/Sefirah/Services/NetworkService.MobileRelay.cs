using System.Net;
using CommunityToolkit.WinUI;
using Sefirah.Data.Models;
using Sefirah.Helpers;
using Sefirah.Services.Socket;

namespace Sefirah.Services;

public partial class NetworkService
{
    /// <summary>The ways to reach a phone that isn't on the local network.</summary>
    private enum LinkKind { Relay, Bluetooth }

    private sealed record LinkAttempt(string Code, CancellationTokenSource Stop, Task<bool> Connection);

    private static readonly TimeSpan MinLinkRetry = TimeSpan.FromSeconds(3);

    /// <summary>A local connection this new is the one the phone is using, so an attempt that overlapped it loses.</summary>
    private static readonly TimeSpan NewConnection = TimeSpan.FromSeconds(3);

    private sealed class LinkRetry(LinkKind kind)
    {
        // Looking for a phone that isn't nearby disturbs Bluetooth audio for a moment, so do that rarely.
        private readonly TimeSpan maxDelay = kind is LinkKind.Bluetooth ? TimeSpan.FromMinutes(2) : TimeSpan.FromSeconds(15);
        private TimeSpan delay = MinLinkRetry;
        public long StartedAt { get; set; }
        public long NotBefore { get; private set; }

        /// <summary>Backs off while attempts keep failing quickly, and starts over after one that lasted.</summary>
        public void Ended()
        {
            var now = Environment.TickCount64;
            if (now - StartedAt >= 30_000) delay = MinLinkRetry;
            NotBefore = now + (long)delay.TotalMilliseconds;
            delay = delay * 2 < maxDelay ? delay * 2 : maxDelay;
        }
    }

    private async Task MonitorRelaysAsync()
    {
        var attempts = new Dictionary<(string DeviceId, LinkKind Kind), LinkAttempt>();
        var retries = new Dictionary<(string DeviceId, LinkKind Kind), LinkRetry>();
        var connected = new HashSet<string>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                await UpdateLinksAsync(attempts, retries, connected);
            }
            catch (Exception ex)
            {
                logger.Error("Error updating links to phones", ex);
            }
        }
        while (await timer.WaitForNextTickAsync());
    }

    private async Task UpdateLinksAsync(Dictionary<(string DeviceId, LinkKind Kind), LinkAttempt> attempts,
        Dictionary<(string DeviceId, LinkKind Kind), LinkRetry> retries, HashSet<string> connected)
    {
        var devices = await App.MainWindow.DispatcherQueue.EnqueueAsync(() => PairedDevices
            .Select(device => (Device: device, Code: device.DeviceSettings.MobileRelayCode,
                Bluetooth: device.DeviceSettings.BluetoothLink, device.BlocksRelay, device.IsConnected)).ToArray());

        var wanted = new Dictionary<(string DeviceId, LinkKind Kind), (PairedDevice Device, string Code)>();
        foreach (var (device, code, bluetooth, blocked, isConnected) in devices)
        {
            // Look for the phone right away when a connection to it ends.
            if (!isConnected && connected.Contains(device.Id))
                retries.Remove((device.Id, LinkKind.Bluetooth));
            if (isConnected) connected.Add(device.Id); else connected.Remove(device.Id);

            // Both also wait during a local connection. The phone only uses them once it has lost that one, often
            // well before this PC can tell.
            if (blocked) continue;
            if (MobileRelay.Parse(code) is not null) wanted.Add((device.Id, LinkKind.Relay), (device, code));
            if (bluetooth) wanted.Add((device.Id, LinkKind.Bluetooth), (device, string.Empty));
        }

        foreach (var (key, attempt) in attempts.ToArray())
        {
            var isCurrent = wanted.TryGetValue(key, out var target) && target.Code == attempt.Code;
            if (!isCurrent)
                attempt.Stop.Cancel();
            if (!attempt.Connection.IsCompleted) continue;

            attempt.Stop.Dispose();
            attempts.Remove(key);
            // Be back for the phone right away when the link works. Back off only while it can't be reached.
            var metPhone = await attempt.Connection;
            if (isCurrent && !metPhone && retries.TryGetValue(key, out var retry))
                retry.Ended();
            else
                retries.Remove(key);
        }

        foreach (var (key, (device, code)) in wanted)
        {
            if (attempts.ContainsKey(key)) continue;

            if (!retries.TryGetValue(key, out var retry))
                retries[key] = retry = new LinkRetry(key.Kind);
            if (Environment.TickCount64 < retry.NotBefore) continue;

            retry.StartedAt = Environment.TickCount64;
            var stop = new CancellationTokenSource();
            attempts.Add(key, new LinkAttempt(code, stop, RunLinkAsync(device, key.Kind, code, stop.Token)));
        }
    }

    /// <returns>Whether the paired phone was at the other end.</returns>
    private async Task<bool> RunLinkAsync(PairedDevice device, LinkKind kind, string code, CancellationToken cancellationToken)
    {
        var metPhone = false;
        Func<int, CancellationToken, Task> connect = (port, token) => ConnectRelayClientAsync(device, kind, port, () => metPhone = true, token);
        try
        {
            if (kind is LinkKind.Relay)
                await MobileRelay.Parse(code)!.OpenAsync(connect, cancellationToken);
            else
                // Off the UI thread, where Windows' Bluetooth calls would otherwise resume.
                await Task.Run(async () => await BluetoothLink.OpenAsync((await deviceManager.GetLocalDeviceAsync()).DeviceId, device, connect, cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            logger.Debug($"{kind} link ended ({ex.GetType().Name})");
        }
        return metPhone;
    }

    private async Task ConnectRelayClientAsync(PairedDevice device, LinkKind kind, int port, Action onAuthenticated, CancellationToken cancellationToken)
    {
        var client = new Client(SslHelper.CreateSslContext(device.Certificate), IPAddress.Loopback.ToString(), port, this)
        {
            RelayDeviceId = device.Id,
            IsBluetooth = kind is LinkKind.Bluetooth,
            OptionNoDelay = true
        };
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        handshakeCompletion[client.Id] = ready;

        try
        {
            if (!client.ConnectAsync())
                throw new IOException("Could not open the local relay connection.");

            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            SendAuthenticationMessage(message => SendMessage(client, message));

            var authenticated = await Task.WhenAny(client.RelayAuthenticated.Task, client.RelayEnded.Task)
                .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            if (authenticated != client.RelayAuthenticated.Task) return;

            onAuthenticated();
            await client.RelayEnded.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            handshakeCompletion.TryRemove(client.Id, out _);
            DisconnectClient(client);
        }
    }

    private async Task AuthenticateRelayClientAsync(Client client, string deviceId, CancellationToken cancellationToken)
    {
        ServerSession? staleSession = null;
        Client? staleClient = null;
        var paired = await App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var device = PairedDevices.FirstOrDefault(d => d.Id == deviceId);
            if (device is null || device.BlocksRelay ||
                (device.IsConnected && !device.IsOnRelay && Environment.TickCount64 - device.ConnectedAt < NewConnection.TotalMilliseconds))
                return null;

            (staleSession, staleClient) = (device.Session, device.Client);
            device.Session = null;
            device.Client = client;
            device.ConnectionStatus = new Connected();

            // Stop looking for the phone on the local network. After the status, which that attempt resets if it is still connecting.
            if (connectionCancellationTokens.TryRemove(device.Id, out var connecting))
                connecting.Cancel();

            deviceManager.ActiveDevice = device;
            return device;
        });

        if (paired is null)
        {
            DisconnectClient(client);
            return;
        }

        if (staleSession is not null) DisconnectSession(staleSession);
        if (staleClient is not null) DisconnectClient(staleClient);

        client.RelayAuthenticated.TrySetResult();
        ConnectionStatusChanged?.Invoke(this, paired);
    }
}
