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
    private sealed record Found(SecureChannel Channel, JsonObject Hello, bool Lan);

    private SecureChannel? channel;
    private CancellationTokenSource? session;

    public event Action<JsonObject>? Received;
    public event Action<string?>? StateChanged;
    /// <summary>Why a connection attempt failed, for the log.</summary>
    public event Action<string>? Trace;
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
            catch (Exception e)
            {
                if (channel != null && !current.IsCancellationRequested) Trace?.Invoke($"Liaison perdue ({e.GetType().Name})");
            }
            channel?.Dispose();
            channel = null;
            StateChanged?.Invoke(null);
            try { await Task.Delay(500, ct); } catch (OperationCanceledException) { }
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

    private static async Task<(SecureChannel, JsonObject)?> TryLanAsync(LinkSettings s, IEnumerable<string> hosts, CancellationToken ct)
    {
        foreach (var host in hosts.Where(h => h.Length > 0).Distinct())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(2500);
                var tcp = await StreamTransport.ConnectAsync(host, s.Port, timeout.Token);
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

    private static async Task<Found> SearchLanAsync(LinkSettings s, CancellationToken ct)
    {
        while (true)
        {
            var found = await TryLanAsync(s, s.PhoneHosts, ct)
                ?? await TryLanAsync(s, await ScanAsync(s.Neighbours, s.Port, ct), ct);
            if (found != null) return new Found(found.Value.Item1, found.Value.Item2, true);
            await Task.Delay(4000, ct);
        }
    }

    private async Task<Found> SearchRelayAsync(LinkSettings s, CancellationToken ct)
    {
        while (true)
        {
            var joined = false;
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(60000);
                var relay = await RelayTransport.ConnectAsync(s.Relay, s.Secret, wait.Token);
                joined = true;
                var (opened, hello) = await OpenAsync(relay, s.Secret, ct);
                return new Found(opened, hello, false);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                Trace?.Invoke(joined ? "Relais : le téléphone est inscrit mais ne répond pas"
                    : e is OperationCanceledException ? "Relais : le téléphone n'y est pas"
                    : $"Relais injoignable ({e.GetType().Name})");
            }
            await Task.Delay(1000, ct);
        }
    }

    /// <summary>Searches the local network and the relay at once; a local answer wins if it comes soon enough.</summary>
    private async Task<Found> FindAsync(LinkSettings s, CancellationToken ct)
    {
        using var search = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var lan = SearchLanAsync(s, search.Token);
        var relay = s.Relay.Length > 0 ? SearchRelayAsync(s, search.Token) : null;
        Found? found = null;
        try
        {
            var first = relay == null ? lan : await Task.WhenAny(lan, relay);
            found = await first;
            if (!found.Lan)
            {
                // The phone just said where it is: prefer that over the relay.
                var ips = found.Hello["ips"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];
                var direct = await TryLanAsync(s, ips, ct);
                if (direct != null)
                {
                    found.Channel.Dispose();
                    found = new Found(direct.Value.Item1, direct.Value.Item2, true);
                }
            }
            return found;
        }
        finally
        {
            search.Cancel();
            foreach (var task in new[] { lan, relay })
            {
                if (task == null) continue;
                try
                {
                    var other = await task;
                    if (other.Channel != found?.Channel) other.Channel.Dispose();
                }
                catch (Exception) { }
            }
        }
    }

    private async Task SessionAsync(LinkSettings s, CancellationToken ct)
    {
        var (opened, hello, viaLan) = await FindAsync(s, ct);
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
                idle.CancelAfter(40000);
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
                await Task.Delay(15000, ct);
                await SendAsync(new JsonObject { ["t"] = "ping" });
            }
        }
        catch (OperationCanceledException) { }
    }
}
