using System.Net.WebSockets;

internal sealed class RelayRoom
{
    private sealed class Peer(WebSocket socket)
    {
        public WebSocket Socket { get; } = socket;
        public byte[] Buffer { get; } = new byte[16 * 1024];
        public TaskCompletionSource<Peer> Match { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock gate = new();
    private Peer? desktop;
    private Peer? phone;

    /// <summary>
    /// Waits for the other device, then forwards between the two until either one leaves.
    /// A device that joins again replaces its earlier connection, which a network change may have left half-open.
    /// </summary>
    public async Task JoinAsync(bool isDesktop, WebSocket socket, CancellationToken aborted)
    {
        var self = new Peer(socket);
        Peer? replaced;
        lock (gate)
        {
            ref var slot = ref (isDesktop ? ref desktop : ref phone);
            replaced = slot;
            slot = self;

            var other = isDesktop ? phone : desktop;
            if (other is not null && other.Match.TrySetResult(self))
                self.Match.SetResult(other);
        }
        replaced?.Socket.Abort();

        using var abort = aborted.Register(socket.Abort);
        Peer? target = null;
        try
        {
            // Reading while waiting is what notices a device that leaves before the other one arrives.
            var first = socket.ReceiveAsync(self.Buffer.AsMemory(), CancellationToken.None).AsTask();
            await Task.WhenAny(first, self.Match.Task);
            lock (gate)
            {
                if (!self.Match.Task.IsCompleted)
                {
                    self.Match.SetCanceled(CancellationToken.None);
                    Release();
                    return;
                }
            }

            target = await self.Match.Task;
            await socket.SendAsync("ready"u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
            self.Ready.SetResult();
            await target.Ready.Task;

            for (var received = await first; received.MessageType == WebSocketMessageType.Binary;
                 received = await socket.ReceiveAsync(self.Buffer.AsMemory(), CancellationToken.None))
            {
                // TCP framing is handled by the devices, so message boundaries carry no meaning here.
                await target.Socket.SendAsync(self.Buffer.AsMemory(0, received.Count), WebSocketMessageType.Binary, true, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
        }
        finally
        {
            self.Ready.TrySetCanceled(CancellationToken.None);
            socket.Abort();
            target?.Socket.Abort();
            lock (gate)
                Release();
        }

        void Release()
        {
            ref var slot = ref (isDesktop ? ref desktop : ref phone);
            if (ReferenceEquals(slot, self))
                slot = null;
        }
    }
}
