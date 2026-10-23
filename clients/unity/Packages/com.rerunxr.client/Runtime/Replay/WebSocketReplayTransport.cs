#nullable enable
using System;
using System.IO;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Replay
{
    /// <summary>Host transport only. Construction allocates no socket; local sessions never connect it.</summary>
    internal sealed class WebSocketReplayTransport : IDisposable
    {
        WebSocket? socket;
        readonly SemaphoreSlim sender = new SemaphoreSlim(1, 1);
        int started, disposed;
        public WebSocketState State => socket?.State ?? WebSocketState.None;

        public async Task ConnectAsync(Uri endpoint, Connectivity.ConnectionCredentials? credentials, CancellationToken cancellation)
        {
            if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(WebSocketReplayTransport));
            if (Interlocked.CompareExchange(ref started, 1, 0) != 0) throw new InvalidOperationException("Transport already started");
            if (credentials != null)
            {
                var connected = await Connectivity.PinnedWebSocket.ConnectAsync(credentials, cancellation);
                socket = connected;
            }
            else
            {
                var connected = new ClientWebSocket(); socket = connected;
                await connected.ConnectAsync(endpoint, cancellation);
            }
            if (Volatile.Read(ref disposed) != 0)
            {
                socket?.Dispose();
                throw new ObjectDisposedException(nameof(WebSocketReplayTransport));
            }
        }

        public async Task SendAsync(byte[] bytes, Action validate, CancellationToken cancellation)
        {
            await sender.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref disposed) != 0) throw new ObjectDisposedException(nameof(WebSocketReplayTransport));
                validate();
                var connection = socket ?? throw new InvalidOperationException("No host transport connected");
                await connection.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellation).ConfigureAwait(false);
            }
            finally { sender.Release(); }
        }

        public async Task<(WebSocketMessageType Kind, byte[] Bytes)> ReadFrameAsync(CancellationToken cancellation)
        {
            var connection = socket ?? throw new InvalidOperationException("No host transport connected");
            using var stream = new MemoryStream();
            var buffer = new byte[16 * 1024];
            WebSocketReceiveResult received;
            WebSocketMessageType? kind = null;
            do
            {
                received = await connection.ReceiveAsync(new ArraySegment<byte>(buffer), cancellation).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close) throw new EndOfStreamException("Server closed the session");
                if (kind.HasValue && kind.Value != received.MessageType) throw new InvalidDataException("Mixed WebSocket message types");
                kind = received.MessageType;
                if (stream.Length + received.Count > BinaryHeader.Size + BinaryHeader.MaxPayload) throw new InvalidDataException("Message exceeds session limit");
                stream.Write(buffer, 0, received.Count);
            } while (!received.EndOfMessage);
            return (kind!.Value, stream.ToArray());
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            socket?.Dispose();
            // Pending sends release this semaphore after cancellation/disposal. It has no OS handle.
        }
    }
}
