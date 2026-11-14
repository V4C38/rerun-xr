#nullable enable
using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RerunXR.Client.Connectivity
{
    /// <summary>Unity Mono ignores ClientWebSocket's certificate callback. Own TLS
    /// per connection, then delegate masking/framing to the standard WebSocket.</summary>
    public static class PinnedWebSocket
    {
        public static async Task<WebSocket> ConnectAsync(ConnectionCredentials credentials, CancellationToken cancellation, string path="/rerun-xr")
        {
            if(path!="/rerun-xr"&&path!="/go2-camera")throw new ArgumentException("Unsupported authenticated socket path",nameof(path));
            var client = new TcpClient();
            SslStream? tls = null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            using var interrupted = deadline.Token.Register(() => client.Dispose());
            try
            {
                await client.ConnectAsync(credentials.Endpoint.IdnHost, credentials.Endpoint.Port).ConfigureAwait(false);
                tls = new SslStream(client.GetStream(), false,
                    (_, leaf, chain, errors) => leaf != null && credentials.ValidateLeaf(leaf, DateTime.UtcNow));
                await tls.AuthenticateAsClientAsync(credentials.Endpoint.IdnHost, new X509CertificateCollection(), SslProtocols.Tls12, false).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                var nonce = new byte[16];
                using (var random = RandomNumberGenerator.Create()) random.GetBytes(nonce);
                var key = Convert.ToBase64String(nonce);
                var request = Encoding.ASCII.GetBytes("GET "+path+" HTTP/1.1\r\nHost: " + credentials.Endpoint.Authority +
                    "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + key + "\r\n\r\n");
                await tls.WriteAsync(request, 0, request.Length, deadline.Token).ConfigureAwait(false);
                // Read no bytes beyond the upgrade boundary: any first frame must
                // remain available to the standard WebSocket parser.
                var response = new byte[8192];
                var count = 0;
                while (count < response.Length)
                {
                    if (await tls.ReadAsync(response, count, 1, deadline.Token).ConfigureAwait(false) == 0)
                        throw new EndOfStreamException("Host closed the WebSocket upgrade");
                    count++;
                    if (count >= 4 && response[count - 4] == 13 && response[count - 3] == 10 && response[count - 2] == 13 && response[count - 1] == 10) break;
                }
                ValidateUpgrade(Encoding.ASCII.GetString(response, 0, count), key);
                deadline.Token.ThrowIfCancellationRequested();
                var owned = new OwnedStream(tls, client);
                var socket = WebSocket.CreateFromStream(owned, false, null, TimeSpan.FromSeconds(30));
                tls = null; // Ownership moves to the WebSocket.
                return socket;
            }
            catch (Exception error)
            {
                tls?.Dispose(); client.Dispose();
                cancellation.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested) throw new TimeoutException("Secure host connection timed out", error);
                throw new WebSocketException("Secure host connection failed", error);
            }
        }

        internal static void ValidateUpgrade(string response, string key)
        {
            if (response.Length > 8192 || !response.EndsWith("\r\n\r\n", StringComparison.Ordinal)) throw new InvalidDataException("WebSocket upgrade headers exceed 8 KiB");
            var lines = response.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var status = lines[0].Split(' ');
            if (status.Length < 2 || status[0] != "HTTP/1.1" || status[1] != "101") throw new InvalidDataException("Host rejected the WebSocket upgrade");
            string? accept = null; bool upgrade = false, connection = false;
            for (int i = 1; i < lines.Length - 2; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0 || char.IsWhiteSpace(lines[i][0])) throw new InvalidDataException("Malformed WebSocket upgrade header");
                var name = lines[i].Substring(0, colon); var value = lines[i].Substring(colon + 1).Trim();
                if (name.Equals("Sec-WebSocket-Accept", StringComparison.OrdinalIgnoreCase))
                { if (accept != null) throw new InvalidDataException("Duplicate WebSocket accept"); accept = value; }
                else if (name.Equals("Upgrade", StringComparison.OrdinalIgnoreCase)) upgrade |= value.Equals("websocket", StringComparison.OrdinalIgnoreCase);
                else if (name.Equals("Connection", StringComparison.OrdinalIgnoreCase))
                { foreach (var token in value.Split(',')) connection |= token.Trim().Equals("Upgrade", StringComparison.OrdinalIgnoreCase); }
                else if (name.Equals("Sec-WebSocket-Extensions", StringComparison.OrdinalIgnoreCase) || name.Equals("Sec-WebSocket-Protocol", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Host selected an unrequested WebSocket extension");
            }
            string expected;
            using (var sha = SHA1.Create()) expected = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            if (!upgrade || !connection || !ConnectionCredentials.ConstantEqual(expected, accept)) throw new InvalidDataException("Invalid WebSocket upgrade response");
        }

        sealed class OwnedStream : Stream
        {
            readonly SslStream stream; readonly TcpClient client;
            public OwnedStream(SslStream stream, TcpClient client) { this.stream = stream; this.client = client; }
            public override bool CanRead => stream.CanRead;
            public override bool CanWrite => stream.CanWrite;
            public override bool CanSeek => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => stream.Flush();
            public override Task FlushAsync(CancellationToken cancellation) => stream.FlushAsync(cancellation);
            public override int Read(byte[] buffer, int offset, int count) => stream.Read(buffer, offset, count);
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellation) => stream.ReadAsync(buffer, offset, count, cancellation);
            public override void Write(byte[] buffer, int offset, int count) => stream.Write(buffer, offset, count);
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellation) => stream.WriteAsync(buffer, offset, count, cancellation);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            protected override void Dispose(bool disposing) { if (disposing) { stream.Dispose(); client.Dispose(); } base.Dispose(disposing); }
        }
    }
}
