namespace TrainerBridge.Core.Menus;

/// <summary>
/// A colour 0xRRGGBB (<see cref="ProbeReader.Rgb"/>, <see cref="ProbeReader.Row"/>) taken apart for the shape finders;
/// the thresholds stay with the UI element they were measured on.
/// </summary>
static class Rgb
{
    public static int R(int c) => (c >> 16) & 0xFF;
    public static int G(int c) => (c >> 8) & 0xFF;
    public static int B(int c) => c & 0xFF;

    /// <summary>The brightest channel.</summary>
    public static int Max(int c) => Math.Max(R(c), Math.Max(G(c), B(c)));

    /// <summary>The darkest channel.</summary>
    public static int Min(int c) => Math.Min(R(c), Math.Min(G(c), B(c)));

    /// <summary>Every channel under <paramref name="limit"/>.</summary>
    public static bool IsDark(int c, int limit) => Max(c) < limit;

    /// <summary>Every channel at least <paramref name="limit"/>.</summary>
    public static bool IsWhite(int c, int limit) => Min(c) >= limit;
}
