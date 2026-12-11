using System.Net;
using System.Net.Sockets;

namespace Sefirah.Services.Socket;

/// <summary>
/// Carries the app's own encrypted connection over something other than a local network socket.
/// Each side sees a loopback connection, so encryption and authentication work as usual.
/// </summary>
internal static class Tunnel
{
    /// <param name="connect">Connects to the given loopback port and returns when that connection has ended.</param>
    /// <param name="receive">Reads from the other device. Returns 0 at the end.</param>
    public static async Task RunAsync(
        Func<int, CancellationToken, Task> connect,
        Func<Memory<byte>, CancellationToken, ValueTask<int>> receive,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        CancellationToken cancellationToken)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var connection = connect(((IPEndPoint)listener.LocalEndpoint).Port, stop.Token);
        var bridge = BridgeAsync(listener, receive, send, stop.Token);
        await Task.WhenAny(connection, bridge);
        await stop.CancelAsync();
        // Closing takes no time normally. Never let a connection that is stuck closing block the next one.
        await Task.WhenAll(connection, bridge).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    private static async Task BridgeAsync(
        TcpListener listener,
        Func<Memory<byte>, CancellationToken, ValueTask<int>> receive,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> send,
        CancellationToken cancellationToken)
    {
        using var local = await listener.AcceptTcpClientAsync(cancellationToken);
        listener.Stop();
        local.NoDelay = true;
        using var stream = local.GetStream();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var upload = CopyAsync(stream.ReadAsync, send, stop.Token);
        var download = CopyAsync(receive, stream.WriteAsync, stop.Token);
        await Task.WhenAny(upload, download);
        await stop.CancelAsync();
        await Task.WhenAll(upload, download);
    }

    private static async Task CopyAsync(
        Func<Memory<byte>, CancellationToken, ValueTask<int>> read,
        Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> write,
        CancellationToken cancellationToken)
    {
        // Several TLS records at a time, as every write to Bluetooth waits for the radio.
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = await read(buffer, cancellationToken)) != 0)
            await write(buffer.AsMemory(0, count), cancellationToken);
    }
}
