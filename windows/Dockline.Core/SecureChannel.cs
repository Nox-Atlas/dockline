using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Dockline.Core;

public sealed class SecureChannel(ITransport transport, byte[] secret, bool isPc) : IDisposable
{
    private static readonly byte[] Magic = "DL1"u8.ToArray();
    private readonly SemaphoreSlim sending = new(1, 1);
    private byte[] sendKey = [];
    private byte[] receiveKey = [];
    private ulong sent, received;

    public async Task HandshakeAsync(CancellationToken ct)
    {
        var mine = RandomNumberGenerator.GetBytes(16);
        if (isPc) await transport.WriteAsync([.. Magic, .. mine], ct);
        var hello = await transport.ReadAsync(ct);
        if (hello.Length != 19 || !hello.AsSpan(0, 3).SequenceEqual(Magic)) throw new IOException("bad handshake");
        if (!isPc) await transport.WriteAsync([.. Magic, .. mine], ct);
        var theirs = hello[3..];
        byte[] salt = isPc ? [.. mine, .. theirs] : [.. theirs, .. mine];
        var toPhone = Crypto.Derive(secret, salt, "dockline pc>phone", 32);
        var toPc = Crypto.Derive(secret, salt, "dockline phone>pc", 32);
        (sendKey, receiveKey) = isPc ? (toPhone, toPc) : (toPc, toPhone);
    }

    public async Task SendAsync(string json, CancellationToken ct)
    {
        var plain = Encoding.UTF8.GetBytes(json);
        if (plain.Length > Frames.Max - 16) throw new ArgumentException("message too large");
        await sending.WaitAsync(ct);
        try
        {
            var frame = new byte[plain.Length + 16];
            using var gcm = new AesGcm(sendKey, 16);
            gcm.Encrypt(Nonce(sent++), plain, frame.AsSpan(0, plain.Length), frame.AsSpan(plain.Length));
            await transport.WriteAsync(frame, ct);
        }
        finally { sending.Release(); }
    }

    public async Task<string> ReceiveAsync(CancellationToken ct) => Encoding.UTF8.GetString(await ReceiveBytesAsync(ct));

    public async Task<byte[]> ReceiveBytesAsync(CancellationToken ct)
    {
        var frame = await transport.ReadAsync(ct);
        if (frame.Length < 16) throw new IOException("frame rejected");
        var plain = new byte[frame.Length - 16];
        try
        {
            using var gcm = new AesGcm(receiveKey, 16);
            gcm.Decrypt(Nonce(received), frame.AsSpan(0, plain.Length), frame.AsSpan(plain.Length), plain);
        }
        catch (CryptographicException e) { throw new IOException("frame rejected", e); }
        received++;
        return plain;
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }

    public void Dispose() => transport.Dispose();
}
