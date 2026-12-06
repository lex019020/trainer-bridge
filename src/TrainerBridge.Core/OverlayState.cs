namespace TrainerBridge.Core;

/// <summary>Link state shown as a coloured dot: green on, amber reconnecting, red off.</summary>
public enum LinkDot { Off, Reconnecting, On }

/// <summary>What the gear overlay shows; filled by the engine, drawn by the platform's window.</summary>
/// <param name="CanSwitch">B held switches ERG / SIM now (MyWhoosh is connected): the switch in the window is live.</param>
/// <param name="Value">The big number: what "+" / B change now (the gear; the workout's intensity in ERG; the own ERG's
/// power). Null: the gear.</param>
/// <param name="Unit">Under the big number: "/ 24" for the gear, "%" or "W".</param>
/// <param name="LeftClick">The left Click's link (null: there is none, the dot is not drawn).</param>
/// <param name="DownLetter">The button that steps down: B, or "−" while the left Click is in use.</param>
/// <param name="SimAvailable">SIM can be chosen now (MyWhoosh sends grades; not during its ERG workout).</param>
/// <param name="NextMode">Where B held goes: SIM, FLAT or ERG.</param>
/// <param name="RideTime">The ride's or the workout's time while the bike moved (<see cref="RideClock"/>; null: none yet).</param>
public sealed record OverlayState(
    int Gear, int GearCount, string Mode, string Detail,
    LinkDot Trainer, LinkDot Click, LinkDot App, string? Warning, bool CanSwitch = false, string? Value = null, string? Unit = null,
    LinkDot? LeftClick = null, string DownLetter = "B", bool SimAvailable = true, string? NextMode = null, string? RideTime = null)
{
    public string BigText => Value ?? Gear.ToString();
    public string UnitText => Unit ?? $"/ {GearCount}";
}
