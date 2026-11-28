namespace TrainerBridge.Core;

/// <summary>Link state shown as a coloured dot: green on, amber reconnecting, red off.</summary>
public enum LinkDot { Off, Reconnecting, On }

/// <summary>What the gear overlay shows; filled by the engine, drawn by the platform's window.</summary>
/// <param name="CanSwitch">B held switches ERG / SIM now (MyWhoosh is connected): the switch in the window is live.</param>
public sealed record OverlayState(
    int Gear, int GearCount, string Mode, string Detail,
    LinkDot Trainer, LinkDot Click, LinkDot App, string? Warning, bool CanSwitch = false);
