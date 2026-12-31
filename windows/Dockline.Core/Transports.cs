using System.Buffers.Binary;
using System.Net.Sockets;
using System.Net.WebSockets;

namespace Dockline.Core;

public interface ITransport : IDisposable
{
    Task WriteAsync(byte[] frame, CancellationToken ct);
    Task<byte[]> ReadAsync(CancellationToken ct);
}

public static class Frames
{
    public const int Max = 1 << 20;
}

public sealed class StreamTransport(Stream stream, IDisposable? owner = null) : ITransport
{
    public static async Task<StreamTransport> ConnectAsync(string host, int port, CancellationToken ct)
    {
        var client = new TcpClient();
        try { await client.ConnectAsync(host, port, ct); }
        catch { client.Dispose(); throw; }
        return new StreamTransport(client.GetStream(), client);
    }

    public async Task WriteAsync(byte[] frame, CancellationToken ct)
    {
        var buffer = new byte[4 + frame.Length];
        BinaryPrimitives.WriteInt32BigEndian(buffer, frame.Length);
        frame.CopyTo(buffer, 4);
        await stream.WriteAsync(buffer, ct);
    }

    public async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        var size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size < 0 || size > Frames.Max) throw new IOException($"frame size {size}");
        var frame = new byte[size];
        await stream.ReadExactlyAsync(frame, ct);
        return frame;
    }

    public void Dispose() { stream.Dispose(); owner?.Dispose(); }
}

public sealed class RelayTransport : ITransport
{
    private readonly ClientWebSocket socket = new();

    public static async Task<RelayTransport> ConnectAsync(string baseUrl, byte[] secret, CancellationToken ct)
    {
        var relay = new RelayTransport();
        var uri = new Uri($"{baseUrl.TrimEnd('/').Replace("https://", "wss://").Replace("http://", "ws://")}/room/{Crypto.RoomId(secret)}?role=pc");
        relay.socket.Options.SetRequestHeader("Authorization", "Bearer " + Crypto.RelayToken(secret));
        relay.socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        try
        {
            await relay.socket.ConnectAsync(uri, ct);
            while (true)
            {
                var (type, data) = await relay.ReceiveAsync(ct);
                if (type == WebSocketMessageType.Text && System.Text.Encoding.UTF8.GetString(data) == "peer-joined") return relay;
            }
        }
        catch { relay.Dispose(); throw; }
    }

    public Task WriteAsync(byte[] frame, CancellationToken ct) =>
        socket.SendAsync(frame, WebSocketMessageType.Binary, true, ct);

    public async Task<byte[]> ReadAsync(CancellationToken ct)
    {
        var (type, data) = await ReceiveAsync(ct);
        if (type != WebSocketMessageType.Binary) throw new IOException("phone left the relay");
        return data;
    }

    private async Task<(WebSocketMessageType, byte[])> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var all = new MemoryStream();
        while (true)
        {
            var r = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (r.MessageType == WebSocketMessageType.Close) throw new IOException("relay closed");
            all.Write(buffer, 0, r.Count);
            if (all.Length > Frames.Max) throw new IOException("message too large");
            if (r.EndOfMessage) return (r.MessageType, all.ToArray());
        }
    }

    public void Dispose() => socket.Dispose();
}
