using System.Text.Json;

namespace TrainerBridge.Core;

/// <summary>
/// What survives a restart of the bridge (%APPDATA%\TrainerBridge\state.json): the gear, the ERG intensity, and the
/// riders seen in MyWhoosh (their weight and last gear) with the one riding last, and when the left Click was last
/// enabled through the Zwift app or seen not enabled.
/// </summary>
public sealed class BridgeState
{
    public int Gear { get; set; }
    /// <summary>The ratio of <see cref="Gear"/>: after a change of the gear table the gear nearest it (0: an older state.json).</summary>
    public double GearRatio { get; set; }
    public int ErgIntensity { get; set; } = 100;
    /// <summary>The last power of the bridge's own ERG (B held in free ride); 0 = never used.</summary>
    public int OwnErgW { get; set; }
    public string? Rider { get; set; }
    /// <summary>The ride modes chosen last while no rider was known (the riders have their own).</summary>
    public Dictionary<RideContext, RideMode> Modes { get; set; } = [];
    public List<RiderState> Riders { get; set; } = [];
    /// <summary>When the bridge last had the Zwift app pair the left Click (<see cref="ClickUnlockMethod.Zwift"/>).</summary>
    public DateTime LeftZwiftUtc { get; set; }
    /// <summary>When the bridge last saw the left Click not enabled (its unlock challenge repeated).</summary>
    public DateTime LeftNotEnabledUtc { get; set; }
    /// <summary>When the ride going on started (the cinema badge's time); null: none.</summary>
    public DateTime? RideStartUtc { get; set; }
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
