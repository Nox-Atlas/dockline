using System.Threading.Channels;
using Dockline.Core;
using Xunit;

public class ChannelTests
{
    private static readonly byte[] Secret = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private sealed class Pipe(Channel<byte[]> incoming, Channel<byte[]> outgoing) : ITransport
    {
        public Task WriteAsync(byte[] frame, CancellationToken ct) => outgoing.Writer.WriteAsync(frame, ct).AsTask();
        public Task<byte[]> ReadAsync(CancellationToken ct) => incoming.Reader.ReadAsync(ct).AsTask();
        public void Dispose() { }
    }

    private static CancellationToken Soon => new CancellationTokenSource(5000).Token;

    private static async Task<(SecureChannel pc, SecureChannel phone, Channel<byte[]> up)> Pair(byte[]? phoneSecret = null)
    {
        var up = Channel.CreateUnbounded<byte[]>();
        var down = Channel.CreateUnbounded<byte[]>();
        var pc = new SecureChannel(new Pipe(down, up), Secret, true);
        var phone = new SecureChannel(new Pipe(up, down), phoneSecret ?? Secret, false);
        await Task.WhenAll(phone.HandshakeAsync(Soon), pc.HandshakeAsync(Soon));
        return (pc, phone, up);
    }

    [Fact]
    public void KeyVectorsMatchAndroid()
    {
        Assert.Equal("e9d9b0e347b345e3f0a53cd8aae9cf62", Crypto.RoomId(Secret));
        Assert.Equal("f61521ff93f564d6cde36dbb9b7cb5aaa72ddf7c8c279ae3e5fe3f8c5c333df4", Crypto.RelayToken(Secret));
    }

    [Fact]
    public async Task RoundTripBothWays()
    {
        var (pc, phone, _) = await Pair();
        await pc.SendAsync("a é", Soon);
        Assert.Equal("a é", await phone.ReceiveAsync(Soon));
        await phone.SendAsync("b", Soon);
        Assert.Equal("b", await pc.ReceiveAsync(Soon));
    }

    [Fact]
    public async Task WrongKeyIsRefused()
    {
        var (pc, phone, _) = await Pair(new byte[32]);
        await pc.SendAsync("x", Soon);
        await Assert.ThrowsAsync<IOException>(() => phone.ReceiveAsync(Soon));
    }

    [Fact]
    public async Task ReplayIsRefused()
    {
        var (pc, phone, up) = await Pair();
        await pc.SendAsync("x", Soon);
        Assert.True(up.Reader.TryPeek(out var frame));
        await phone.ReceiveAsync(Soon);
        await up.Writer.WriteAsync(frame!);
        await Assert.ThrowsAsync<IOException>(() => phone.ReceiveAsync(Soon));
    }

    [Fact]
    public async Task OversizedLengthIsRefused()
    {
        using var t = new StreamTransport(new MemoryStream([0x7f, 0xff, 0xff, 0xff]));
        await Assert.ThrowsAsync<IOException>(() => t.ReadAsync(Soon));
    }

    [Fact]
    public async Task TalksToTheKotlinPhone()
    {
        if (Environment.GetEnvironmentVariable("DOCKLINE_INTEROP") != "1") return;
        using var ch = new SecureChannel(await StreamTransport.ConnectAsync("127.0.0.1", 47899, Soon), Secret, true);
        await ch.HandshakeAsync(Soon);
        foreach (var text in new[] { "un", "deux é", new string('x', 100_000) })
        {
            await ch.SendAsync(text, Soon);
            Assert.Equal(text, await ch.ReceiveAsync(Soon));
        }
    }
}
