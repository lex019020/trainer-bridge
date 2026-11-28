namespace TrainerBridge.Core;

public enum HoldStage { Started, Fired, Released }

/// <summary>
/// A Click button held for an action (the hints fill a ring around its badge while it is held): started at
/// <see cref="StartUtc"/>, it fires after <see cref="DurationMs"/>; or it fired; or it was let go too early.
/// </summary>
public sealed record HoldProgress(string Letter, HoldStage Stage, DateTime StartUtc, int DurationMs, string What);
