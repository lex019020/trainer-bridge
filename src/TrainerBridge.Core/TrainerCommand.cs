namespace TrainerBridge.Core;

/// <summary>What the trainer should be doing. The trainer link sends the latest one and re-sends it after a reconnect.</summary>
public abstract record TrainerCommand
{
    public sealed record Power(int Watts) : TrainerCommand;
    public sealed record Simulation(SimParams Sim) : TrainerCommand;
    public sealed record Resistance(double Level) : TrainerCommand;

    /// <summary>The FTMS control point write for this command.</summary>
    public byte[] Encode() => this switch
    {
        Power p => Ftms.SetTargetPower(p.Watts),
        Simulation s => s.Sim.Encode(),
        Resistance r => Ftms.SetTargetResistance(r.Level),
        _ => throw new InvalidOperationException(),
    };
}
