namespace TrainerBridge.Core.Setup;

/// <summary>
/// What choosing the cadence's device in Settings changes about the power meter. A power meter usually takes one
/// connection and stops advertising once connected: while the bridge holds it for the cadence MyWhoosh cannot find it,
/// so its power goes to MyWhoosh through the bridge too (<see cref="PowerSource.Auto"/>). Choosing another cadence
/// again gives it back to MyWhoosh.
/// </summary>
public static class CadenceChoice
{
    /// <param name="cadence">The cadence's device chosen (empty: the trainer's).</param>
    /// <param name="powerMeter">The scan saw it as a power meter.</param>
    public static IEnumerable<KeyValuePair<string, object?>> PowerFor(BridgeConfig cfg, string cadence, bool powerMeter)
    {
        if (cadence.Length > 0 && (powerMeter || Same(cadence, cfg.PowerMeterAddress)))
        {
            yield return new("PowerMeterAddress", cadence);
            if (cfg.PowerSource == PowerSource.Trainer) yield return new("PowerSource", PowerSource.Auto);
        }
        else if (Same(cfg.CadenceAddress, cfg.PowerMeterAddress) && !Same(cadence, cfg.CadenceAddress) && cfg.PowerSource == PowerSource.Auto)
            yield return new("PowerSource", PowerSource.Trainer);
    }

    static bool Same(string a, string b) => DeviceScan.Parse(a) is { } x && x == DeviceScan.Parse(b);
}
