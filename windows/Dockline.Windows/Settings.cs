using System.Security.Cryptography;
using System.Text.Json;

namespace Dockline;

public sealed class Settings
{
    public string Secret { get; set; } = "";
    public string Relay { get; set; } = "";
    public string PhoneIp { get; set; } = "";
    public List<string> KnownIps { get; set; } = [];
    public bool SyncClipboard { get; set; } = true;

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "DocklineData");
    private static readonly string File_ = Path.Combine(Folder, "settings.dat");
    private static readonly string Log_ = Path.Combine(Folder, "dockline.log");

    public static Settings Load()
    {
        Settings? s = null;
        try
        {
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(File_), null, DataProtectionScope.CurrentUser);
            s = JsonSerializer.Deserialize<Settings>(clear);
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException) { }
        s ??= new Settings();
        if (s.Secret.Length == 0) s.NewSecret();
        return s;
    }

    public void NewSecret()
    {
        Secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        KnownIps = [];
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        var data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(File_, data);
    }

    public string PairingCode()
    {
        var secret = Secret.Replace('+', '-').Replace('/', '_');
        var relay = Relay.Length > 0 ? "&r=" + Uri.EscapeDataString(Relay) : "";
        return $"dockline://pair?s={Uri.EscapeDataString(secret)}{relay}";
    }

    // Connection events only, never message content.
    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            if (File.Exists(Log_) && new FileInfo(Log_).Length > 200_000) File.Delete(Log_);
            File.AppendAllText(Log_, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}");
        }
        catch (IOException) { }
    }
}
