using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Dockline.Core;
using Xunit;

public class LinkTests
{
    [Fact]
    public async Task ConnectsOnLanAndComesBackAfterADrop()
    {
        var secret = new byte[32];
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(20000);
        var states = new List<string?>();
        var link = new Link(() => new LinkSettings(secret, "", ["127.0.0.1"], port));
        link.StateChanged += states.Add;
        var run = link.RunAsync(stop.Token);

        for (var i = 0; i < 2; i++)
        {
            using var client = await listener.AcceptTcpClientAsync(stop.Token);
            using var phone = new SecureChannel(new StreamTransport(client.GetStream()), secret, false);
            await phone.HandshakeAsync(stop.Token);
            Assert.Contains("hello", await phone.ReceiveAsync(stop.Token));
            await phone.SendAsync("""{"t":"hello","ips":[]}""", stop.Token);
            while (!link.Connected) await Task.Delay(20, stop.Token);
            Assert.True(await link.SendAsync(new JsonObject { ["t"] = "clip", ["text"] = "a" }));
            Assert.Contains("clip", await phone.ReceiveAsync(stop.Token));
        }

        stop.Cancel();
        await run;
        Assert.Equal("Wi-Fi", states[0]);
    }

    [Fact]
    public async Task FindsThePhoneAmongNeighbours()
    {
        var secret = new byte[32];
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource(20000);
        var link = new Link(() => new LinkSettings(secret, "", [], port) { Neighbours = ["127.0.0.2", "127.0.0.1"] });
        var run = link.RunAsync(stop.Token);

        // The first connection is the probe, the second the session.
        using (await listener.AcceptTcpClientAsync(stop.Token)) { }
        using var client = await listener.AcceptTcpClientAsync(stop.Token);
        using var phone = new SecureChannel(new StreamTransport(client.GetStream()), secret, false);
        await phone.HandshakeAsync(stop.Token);
        Assert.Contains("hello", await phone.ReceiveAsync(stop.Token));
        await phone.SendAsync("""{"t":"hello","ips":[]}""", stop.Token);
        while (!link.Connected) await Task.Delay(20, stop.Token);

        stop.Cancel();
        await run;
    }

    [Fact]
    public async Task GoesThroughARealRelay()
    {
        var url = Environment.GetEnvironmentVariable("DOCKLINE_RELAY");
        if (url == null) return;
        var secret = Enumerable.Repeat((byte)7, 32).ToArray();
        using var stop = new CancellationTokenSource(20000);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + Crypto.RelayToken(secret));
        await socket.ConnectAsync(new Uri($"{url.Replace("http://", "ws://")}/room/{Crypto.RoomId(secret)}?role=phone"), stop.Token);
        var connecting = RelayTransport.ConnectAsync(url, secret, stop.Token);
        var buffer = new byte[2048];
        await socket.ReceiveAsync(buffer, stop.Token);
        using var pc = new SecureChannel(await connecting, secret, true);
        var shaking = pc.HandshakeAsync(stop.Token);
        var r = await socket.ReceiveAsync(buffer, stop.Token);
        Assert.Equal(19, r.Count);
        await socket.SendAsync(buffer.AsMemory(0, 19), System.Net.WebSockets.WebSocketMessageType.Binary, true, stop.Token);
        await shaking;
    }

    [Fact]
    public async Task FindsThePhoneOnTheLanWhileTheRelayHangs()
    {
        var secret = new byte[32];
        var relay = new TcpListener(IPAddress.Loopback, 0);
        relay.Start();
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        using var stop = new CancellationTokenSource(20000);
        var link = new Link(() => new LinkSettings(secret, $"http://127.0.0.1:{((IPEndPoint)relay.LocalEndpoint).Port}", ["127.0.0.1"], port));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var run = link.RunAsync(stop.Token);

        await Task.Delay(1000, stop.Token);
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        using var client = await listener.AcceptTcpClientAsync(stop.Token);
        using var phone = new SecureChannel(new StreamTransport(client.GetStream()), secret, false);
        await phone.HandshakeAsync(stop.Token);
        await phone.ReceiveAsync(stop.Token);
        await phone.SendAsync("""{"t":"hello","ips":[]}""", stop.Token);
        while (!link.Connected) await Task.Delay(20, stop.Token);
        Console.WriteLine($"connected after {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.ElapsedMilliseconds < 8000);

        stop.Cancel();
        await run;
    }
}
