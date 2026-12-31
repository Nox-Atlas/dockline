using System.Text.Json.Nodes;

namespace Dockline.Core;

public sealed record LinkSettings(byte[] Secret, string Relay, IReadOnlyList<string> PhoneHosts, int Port = 47800)
{
    /// <summary>Addresses to probe when none of the known ones answers.</summary>
    public IReadOnlyList<string> Neighbours { get; init; } = [];
}

/// <summary>Keeps one authenticated session with the phone, on the local network when possible, else through the relay.</summary>
public sealed class Link(Func<LinkSettings?> settings)
{
    private SecureChannel? channel;
    private CancellationTokenSource? session;

    public event Action<JsonObject>? Received;
    public event Action<string?>? StateChanged;
    /// <summary>A binary video frame: 0, flags, sequence number on 4 bytes, then H.264 data.</summary>
    public event Action<byte[]>? Video;

    public bool Connected => channel != null;

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            using var current = CancellationTokenSource.CreateLinkedTokenSource(ct);
            session = current;
            try
            {
                var s = settings();
                if (s != null) await SessionAsync(s, current.Token);
            }
            catch (Exception) { }
            channel?.Dispose();
            channel = null;
            StateChanged?.Invoke(null);
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>Drops the current session so that new settings apply.</summary>
    public void Reconnect()
    {
        try { session?.Cancel(); } catch (ObjectDisposedException) { }
    }

    public async Task<bool> SendAsync(JsonObject message)
    {
        var current = channel;
        if (current == null) return false;
        try
        {
            using var timeout = new CancellationTokenSource(15000);
            await current.SendAsync(message.ToJsonString(), timeout.Token);
            return true;
        }
        catch (ArgumentException) { return false; }
        catch (Exception) { Reconnect(); return false; }
    }

    private static async Task<(SecureChannel, JsonObject)> OpenAsync(ITransport transport, byte[] secret, CancellationToken ct)
    {
        var opened = new SecureChannel(transport, secret, true);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(10000);
            await opened.HandshakeAsync(timeout.Token);
            await opened.SendAsync(new JsonObject { ["t"] = "hello", ["name"] = Environment.MachineName }.ToJsonString(), timeout.Token);
            var hello = JsonNode.Parse(await opened.ReceiveAsync(timeout.Token))!.AsObject();
            return (opened, hello);
        }
        catch { opened.Dispose(); throw; }
    }

    private static async Task<(SecureChannel, JsonObject)?> TryLanAsync(LinkSettings s, IEnumerable<string> hosts, int port, CancellationToken ct)
    {
        foreach (var host in hosts.Where(h => h.Length > 0).Distinct())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(2500);
                var tcp = await StreamTransport.ConnectAsync(host, port, timeout.Token);
                return await OpenAsync(tcp, s.Secret, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { }
        }
        return null;
    }

    private static async Task<List<string>> ScanAsync(IReadOnlyList<string> hosts, int port, CancellationToken ct)
    {
        var probes = hosts.Select(async host =>
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(1500);
                using var client = new System.Net.Sockets.TcpClient();
                await client.ConnectAsync(host, port, timeout.Token);
                return host;
            }
            catch (Exception) { return null; }
        });
        var found = (await Task.WhenAll(probes)).OfType<string>().ToList();
        ct.ThrowIfCancellationRequested();
        return found;
    }

    private async Task SessionAsync(LinkSettings s, CancellationToken ct)
    {
        var local = await TryLanAsync(s, s.PhoneHosts, s.Port, ct)
            ?? await TryLanAsync(s, await ScanAsync(s.Neighbours, s.Port, ct), s.Port, ct);
        var viaLan = local != null;
        if (local == null)
        {
            if (s.Relay.Length == 0) return;
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(60000);
            var relay = await RelayTransport.ConnectAsync(s.Relay, s.Secret, wait.Token);
            var remote = await OpenAsync(relay, s.Secret, ct);
            var ips = remote.Item2["ips"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
            local = await TryLanAsync(s, ips, s.Port, ct);
            viaLan = local != null;
            if (local == null) local = remote;
            else remote.Item1.Dispose();
        }

        var (opened, hello) = local.Value;
        channel = opened;
        StateChanged?.Invoke(viaLan ? "Wi-Fi" : "relais");
        Received?.Invoke(hello);

        using var pinging = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ping = PingAsync(pinging.Token);
        try
        {
            while (true)
            {
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
                idle.CancelAfter(75000);
                var data = await opened.ReceiveBytesAsync(idle.Token);
                if (data.Length > 6 && data[0] == 0) Video?.Invoke(data);
                else Received?.Invoke(JsonNode.Parse(System.Text.Encoding.UTF8.GetString(data))!.AsObject());
            }
        }
        finally
        {
            pinging.Cancel();
            await ping;
        }
    }

    private async Task PingAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(30000, ct);
                await SendAsync(new JsonObject { ["t"] = "ping" });
            }
        }
        catch (OperationCanceledException) { }
    }
}
