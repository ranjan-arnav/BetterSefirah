using NetCoreServer;
using System.Net;
using System.Net.Sockets;
using UdpClient = NetCoreServer.UdpClient;

namespace Sefirah.Services.Socket;

public partial class ServerSession(SslServer server, ITcpServerProvider socketProvider) : SslSession(server)
{
    /// <summary>Keeps a character that arrives split between two reads.</summary>
    internal System.Text.Decoder Decoder { get; } = System.Text.Encoding.UTF8.GetDecoder();

    protected override void OnDisconnected()
    {
        socketProvider.OnDisconnected(this);
    }

    protected override void OnConnected()
    {
        socketProvider.OnConnected(this);
    }

    protected override void OnReceived(byte[] buffer, long offset, long size)
    {
        socketProvider.OnReceived(this, buffer, offset, size);
    }

    protected override void OnError(SocketError error)
    {
        socketProvider.OnError(error);
    }
}

public partial class Server(SslContext context, IPAddress address, int port, ITcpServerProvider socketProvider) : SslServer(context, address, port)
{
    protected override SslSession CreateSession()
    {
        return new ServerSession(this, socketProvider);
    }

    protected override void OnError(SocketError error)
    {
        socketProvider.OnError(error);
    }
}

public partial class Client(SslContext context, string address, int port, ITcpClientProvider socketProvider) : SslClient(context, address, port)
{
    /// <summary>The phone at the other end, when this connection runs through the relay or Bluetooth.</summary>
    internal string? RelayDeviceId { get; init; }
    internal bool IsBluetooth { get; init; }
    internal TaskCompletionSource RelayAuthenticated { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource RelayEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal System.Text.Decoder Decoder { get; } = System.Text.Encoding.UTF8.GetDecoder();
    private int relayClosing;

    internal bool BeginRelayClose() => Interlocked.Exchange(ref relayClosing, 1) == 0;

    protected override void OnConnected()
    {
        socketProvider.OnConnected(this);
    }

    protected override void OnDisconnected()
    {
        socketProvider.OnDisconnected(this);
    }

    protected override void OnReceived(byte[] buffer, long offset, long size)
    {
        socketProvider.OnReceived(this, buffer, offset, size);
    }

    protected override void OnError(SocketError error)
    {
        socketProvider.OnError(this, error);
    }

    protected override void OnHandshaked()
    {
        socketProvider.OnHandshaked(this);
    }
}


public partial class MulticastClient(string address, int port, IUdpClientProvider socketProvider, ILogger logger) : UdpClient(address, port)
{

    protected override void OnConnected()
    {
        ReceiveAsync();
    }

    protected override void OnDisconnected()
    {
    }

    protected override void OnReceived(EndPoint endpoint, byte[] buffer, long offset, long size)
    {
        socketProvider.OnReceived(endpoint, buffer, offset, size);
        ReceiveAsync();
    }
    protected override void OnError(SocketError error)
    {
        logger.Error($"Session {Id} encountered error: {error}");
    }
}
