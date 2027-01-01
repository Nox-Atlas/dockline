using System.Text.Json.Nodes;

namespace Dockline.Core;

/// <summary>Sends files to the phone in small pieces, a few ahead of what it has confirmed.</summary>
public sealed class FileOutbox(Func<JsonObject, Task<bool>> send)
{
    public const int Chunk = 48 * 1024;
    private const int Ahead = 8 * Chunk;

    private readonly SemaphoreSlim turn = new(1);
    private readonly SemaphoreSlim news = new(0);
    private volatile string id = "";
    private long confirmed;
    private bool? done; // written before news is released, read after

    public async Task<bool> SendAsync(Stream source, string name, long size, Action<long>? progress = null)
    {
        await turn.WaitAsync();
        try
        {
            id = Guid.NewGuid().ToString("N");
            Interlocked.Exchange(ref confirmed, 0);
            done = null;
            if (!await send(Message("file.start", ("name", name), ("size", size)))) return false;
            var buffer = new byte[Chunk];
            long sent = 0;
            while (true)
            {
                var read = await source.ReadAtLeastAsync(buffer, Chunk, false);
                if (read == 0) break;
                if (!await WaitAsync(() => sent - Interlocked.Read(ref confirmed) < Ahead)) return false;
                if (!await send(Message("file.chunk", ("data", Convert.ToBase64String(buffer, 0, read))))) return false;
                sent += read;
                progress?.Invoke(Interlocked.Read(ref confirmed));
            }
            if (!await send(Message("file.end"))) return false;
            return await WaitAsync(() => done != null) && done == true;
        }
        finally { id = ""; turn.Release(); }
    }

    /// <summary>Takes the phone's "file.ack" and "file.done".</summary>
    public void Handle(JsonObject message)
    {
        if (message["id"]?.GetValue<string>() != id) return;
        if (message["t"]?.GetValue<string>() == "file.done") done = message["ok"]?.GetValue<bool>() == true;
        else Interlocked.Exchange(ref confirmed, message["got"]?.GetValue<long>() ?? 0);
        news.Release();
    }

    // False when the phone refuses the file or stays silent.
    private async Task<bool> WaitAsync(Func<bool> ready)
    {
        while (!ready())
        {
            if (done == false || !await news.WaitAsync(TimeSpan.FromSeconds(30))) return false;
        }
        return true;
    }

    private JsonObject Message(string type, params (string Key, JsonNode Value)[] fields)
    {
        var message = new JsonObject { ["t"] = type, ["id"] = id };
        foreach (var (key, value) in fields) message[key] = value;
        return message;
    }
}

/// <summary>Writes the files the phone sends into one folder.</summary>
public sealed class FileInbox(string folder, Action<JsonObject> reply)
{
    private FileStream? file;
    private string id = "";
    private string name = "";
    private long size;

    public event Action<string>? Saved;
    public event Action? Failed;

    public static string SafeName(string name)
    {
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        name = string.Concat(name.Select(c => c < 32 || "<>:\"|?*".Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (name.Length == 0) return "fichier";
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[3]))) name = "_" + name;
        return name.Length <= 120 ? name : name[^120..];
    }

    public void Handle(JsonObject message)
    {
        lock (this)
        {
            var type = message["t"]?.GetValue<string>();
            var from = message["id"]?.GetValue<string>() ?? "";
            if (type == "file.start") Abort();
            else if (from != id) return;
            try
            {
                if (type == "file.start")
                {
                    id = from;
                    name = SafeName(message["name"]?.GetValue<string>() ?? "");
                    size = message["size"]?.GetValue<long>() ?? -1;
                    Directory.CreateDirectory(folder);
                    file = new FileStream(Path.Combine(folder, id.Length is > 0 and <= 64 && id.All(char.IsLetterOrDigit) ? id + ".part" : "reception.part"), FileMode.Create);
                }
                else if (type == "file.chunk" && file != null)
                {
                    var data = Convert.FromBase64String(message["data"]!.GetValue<string>());
                    if (size >= 0 && file.Length + data.Length > size) throw new IOException("too long");
                    file.Write(data);
                    reply(new JsonObject { ["t"] = "file.ack", ["id"] = id, ["got"] = file.Length });
                }
                else if (type == "file.end" && file != null)
                {
                    if (size >= 0 && file.Length != size) throw new IOException("incomplete");
                    var part = file.Name;
                    file.Dispose();
                    file = null;
                    var path = Free(name);
                    File.Move(part, path);
                    reply(new JsonObject { ["t"] = "file.done", ["id"] = id, ["ok"] = true });
                    Saved?.Invoke(path);
                }
                else if (type == "file.cancel") Abort();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
            {
                Abort();
                reply(new JsonObject { ["t"] = "file.done", ["id"] = from, ["ok"] = false });
                Failed?.Invoke();
            }
        }
    }

    /// <summary>Drops a file that is only partly there.</summary>
    public void Abort()
    {
        lock (this)
        {
            if (file == null) return;
            var part = file.Name;
            file.Dispose();
            file = null;
            try { File.Delete(part); } catch (IOException) { }
        }
    }

    private string Free(string wanted)
    {
        var path = Path.Combine(folder, wanted);
        for (var i = 2; File.Exists(path) || Directory.Exists(path); i++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(wanted)} ({i}){Path.GetExtension(wanted)}");
        return path;
    }
}
