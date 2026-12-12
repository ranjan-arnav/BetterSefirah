using System.Net.WebSockets;
using Sefirah.Data.Models;

namespace Sefirah.Services.Socket;

internal sealed record MobileRelay(Uri Endpoint, string Token)
{
    private static readonly HttpMessageInvoker RelayHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    public static MobileRelay? Parse(string code)
    {
        if (!Uri.TryCreate(code.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != "wss" || uri.Host.Length == 0 || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.AbsolutePath is not ("/sefirah" or "/sefirah/"))
            return null;

        var token = uri.Fragment.Length == 0 ? "" : uri.Fragment[1..];
        if (token.Length != 43 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return null;

        return new MobileRelay(new UriBuilder(uri) { Fragment = "", Path = "/sefirah/desktop" }.Uri, token);
    }

    public static bool Allows(SocketMessage message) => message is
        Authentication or Disconnect or DeviceInfo or BatteryState or DndState or
        NotificationInfo or NotificationAction or NotificationReply or ClearNotifications or
        TextMessage or ConversationInfo or ConversationsRequest or MessagesRequest or
        MessageIndex or MessageList or RemoveConversation or ContactInfo or
        CallInfo or CallAction or DialResult or CallLogInfo or ConnectionPriority or
        ActionList or ActionInfo or
        PlaybackInfo or MediaAction or AudioDeviceInfo or AudioAction or AudioStreamState or
        RingerModeState or BluetoothState or PlaySound or
        ApplicationInfo or ApplicationList or RequestApplicationList or
        PhotoListRequest or PhotoList or PhotosChanged or PhotoRequest or PhotoData or
        ClipboardInfo or ClipboardReceived;

    public async Task OpenAsync(Func<int, CancellationToken, Task> connect, CancellationToken cancellationToken)
    {
        using var webSocket = new ClientWebSocket();
        webSocket.Options.SetRequestHeader("Authorization", "Bearer " + Token);
        webSocket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        webSocket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);

        using (var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            setup.CancelAfter(TimeSpan.FromSeconds(20));
            await webSocket.ConnectAsync(Endpoint, RelayHttp, setup.Token);
        }

        // The phone may be away for hours, so stay connected until it arrives.
        await WaitForPeerAsync(webSocket, cancellationToken);

        await Tunnel.RunAsync(connect,
            async (buffer, token) =>
            {
                var received = await webSocket.ReceiveAsync(buffer, token);
                return received.MessageType is WebSocketMessageType.Binary ? received.Count : 0;
            },
            (data, token) => webSocket.SendAsync(data, WebSocketMessageType.Binary, true, token),
            cancellationToken);
    }

    private static async Task WaitForPeerAsync(ClientWebSocket webSocket, CancellationToken cancellationToken)
    {
        var ready = new byte[8];
        var length = 0;
        while (length < ready.Length)
        {
            var received = await webSocket.ReceiveAsync(ready.AsMemory(length), cancellationToken);
            if (received.MessageType != WebSocketMessageType.Text) break;
            length += received.Count;
            if (!received.EndOfMessage) continue;
            if (ready.AsSpan(0, length).SequenceEqual("ready"u8)) return;
            break;
        }
        throw new IOException("Relay peer is unavailable.");
    }
}
