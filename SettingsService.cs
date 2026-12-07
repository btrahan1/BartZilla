using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BartZilla;

public enum ConflictPolicy
{
    SkipSame,
    Overwrite,
    Rename
}

public class AppSettings
{
    public int Port { get; set; } = 8765;

    /// <summary>Home PIN required by remote /api/fs/* endpoints. Empty string disables PIN.</summary>
    public string Pin { get; set; } = "1234";

    /// <summary>peerId (or host) -> PIN previously entered by the user.</summary>
    public Dictionary<string, string> RememberedPeerPins { get; set; } = new();

    public bool StartMinimized { get; set; } = false;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ConflictPolicy ConflictPolicy { get; set; } = ConflictPolicy.SkipSame;

    public bool MinimizeToTray { get; set; } = true;
}

public static class SettingsService
{
    private static readonly object Sync = new();
    public static AppSettings Current { get; private set; } = new();

    public static string Dir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BartZilla");

    public static string FilePath => Path.Combine(Dir, "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppSettings Load()
    {
        lock (Sync)
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var json = File.ReadAllText(FilePath);
                    Current = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                }
                else
                {
                    Current = new AppSettings();
                    Save();
                }
            }
            catch
            {
                Current = new AppSettings();
            }

            if (Current.Port <= 0 || Current.Port > 65535) Current.Port = 8765;
            Current.Pin ??= string.Empty;
            Current.RememberedPeerPins ??= new Dictionary<string, string>();
            return Current;
        }
    }

    public static void Save()
    {
        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOpts));
            }
            catch
            {
                // Best effort; never crash the app over settings persistence.
            }
        }
    }

    public static void RememberPeerPin(string peerId, string pin)
    {
        lock (Sync)
        {
            if (!string.IsNullOrEmpty(peerId))
            {
                Current.RememberedPeerPins[peerId] = pin ?? string.Empty;
                Save();
            }
        }
    }

    public static string? GetPeerPin(string peerId)
    {
        lock (Sync)
        {
            return Current.RememberedPeerPins.TryGetValue(peerId ?? string.Empty, out var pin) ? pin : null;
        }
    }
}