using System.Text;
using Sefirah.Data.Models;
#if WINDOWS
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
#endif

namespace Sefirah.Services.Socket;

/// <summary>
/// Reaches a phone that is paired with this PC in Bluetooth settings. This is an ordinary data channel,
/// separate from Bluetooth calling. The phone keeps it waiting for as long as it has a local connection.
/// </summary>
internal static class BluetoothLink
{
    /// <summary>Also in the Android app's BluetoothLink.kt.</summary>
    private static readonly Guid ServiceId = new("5ef12a4b-7c1d-4e0a-9b52-3d8f6a1c7e90");
    private static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(20);

    public static async Task OpenAsync(string localDeviceId, PairedDevice device, Func<int, CancellationToken, Task> connect, CancellationToken cancellationToken)
    {
        await foreach (var link in DialAsync(device, cancellationToken))
        {
            using (link)
            // Ends reads and writes that don't react to cancellation.
            using (cancellationToken.Register(link.Dispose))
            {
                var hello = Encoding.ASCII.GetBytes($"SEFIRAH1 {localDeviceId} {device.Id}\n");
                await link.Output.WriteAsync(hello, cancellationToken);
                await link.Output.FlushAsync(cancellationToken);

                // Another phone with Sefirah hangs up here.
                if (await ReadLineAsync(link.Input, cancellationToken).WaitAsync(SetupTimeout, cancellationToken) != "wait") continue;
                if (await ReadLineAsync(link.Input, cancellationToken) != "ready") return;

                await Tunnel.RunAsync(connect, link.Input.ReadAsync, async (data, token) =>
                {
                    await link.Output.WriteAsync(data, token);
                    await link.Output.FlushAsync(token);
                }, cancellationToken);
                return;
            }
        }
        throw new IOException("The phone can't be reached over Bluetooth.");
    }

    private static async Task<string> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var buffer = new byte[1];
        while (line.Length < 16 && await stream.ReadAsync(buffer, cancellationToken) == 1 && buffer[0] != '\n')
            line.Append((char)buffer[0]);
        return line.ToString();
    }

    /// <param name="Handles">Everything to keep open for as long as the link is used, the socket first.</param>
    private sealed record Link(Stream Input, Stream Output, params IDisposable[] Handles) : IDisposable
    {
        public void Dispose()
        {
            foreach (var handle in Handles) handle.Dispose();
        }
    }

#if WINDOWS
    private static async IAsyncEnumerable<Link> DialAsync(PairedDevice device, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var paired = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true)).AsTask(cancellationToken);
        // The pinned certificate decides in the end. The name only saves trying the others first.
        foreach (var info in paired.OrderByDescending(info => info.Name == device.Name))
        {
            if (await TryDialAsync(info.Id, cancellationToken) is { } link)
                yield return link;
        }
    }

    private static async Task<Link?> TryDialAsync(string bluetoothId, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SetupTimeout);
        BluetoothDevice? phone = null;
        RfcommDeviceService? service = null;
        StreamSocket? socket = null;
        var connected = false;
        try
        {
            phone = await BluetoothDevice.FromIdAsync(bluetoothId).AsTask(timeout.Token);
            if (phone?.ClassOfDevice.MajorClass is not BluetoothMajorClass.Phone) return null;

            // Uncached, as Windows only remembers the services the phone had when it was paired.
            var found = await phone.GetRfcommServicesForIdAsync(RfcommServiceId.FromUuid(ServiceId), BluetoothCacheMode.Uncached).AsTask(timeout.Token);
            service = found.Services.FirstOrDefault();
            if (service is null) return null;

            socket = new StreamSocket();
            await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName,
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication).AsTask(timeout.Token);
            connected = true;
            return new Link(socket.InputStream.AsStreamForRead(0), socket.OutputStream.AsStreamForWrite(0), socket, service, phone);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Out of range, switched off, or without Sefirah.
            return null;
        }
        finally
        {
            if (!connected)
            {
                socket?.Dispose();
                service?.Dispose();
                phone?.Dispose();
            }
        }
    }
#else
    private static async IAsyncEnumerable<Link> DialAsync(PairedDevice device, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        yield break;
    }
#endif
}
