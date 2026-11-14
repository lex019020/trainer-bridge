using System.Text.Json;

namespace TrainerBridge.Core;

/// <summary>What survives a restart of the bridge: the gear and the ERG intensity (%APPDATA%\TrainerBridge\state.json).</summary>
public sealed class BridgeState
{
    public int Gear { get; set; }
    public int ErgIntensity { get; set; } = 100;
    public DateTime SavedUtc { get; set; }

    public static string DefaultPath => Path.Combine(BridgeConfig.DataDirectory, "state.json");

    public static BridgeState? Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            return File.Exists(path) ? JsonSerializer.Deserialize<BridgeState>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            SavedUtc = DateTime.UtcNow;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"state: {ex.Message}"); }
    }

    /// <summary>True when saved no longer than <paramref name="maxAge"/> ago.</summary>
    public bool IsFresh(TimeSpan maxAge) => DateTime.UtcNow - SavedUtc <= maxAge;
}
