using TrainerBridge.Core;

namespace TrainerBridge;

/// <summary>The bridge with its overlay (filled in by later stages).</summary>
static class BridgeApp
{
    public static int Run(string[] args)
    {
        Log.Init(Path.Combine(BridgeConfig.DataDirectory, "logs"), "bridge", console: false);
        Log.Info($"TrainerBridge {Program.Version} (not implemented yet)");
        return 0;
    }
}
