using System.Diagnostics;
using TrainerBridge.Core.Platform;

namespace TrainerBridge.Core;

/// <summary>
/// Chooses the road at a MyWhoosh junction: finds the direction tiles on the screen (<see cref="JunctionDetector"/>)
/// and clicks the wanted one (MyWhoosh has no key or network command for it). Coordinates are <see cref="IScreen"/> pixels.
/// </summary>
public sealed class JunctionChooser(IScreen screen, IPointer pointer, IForegroundApp foreground, int verifyDelayMs = 300)
{
    readonly object _gate = new();

    public bool MyWhooshInFront => foreground.ProcessName.Contains("whoosh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Junction tiles on the screen now, empty when there are none.</summary>
    public IReadOnlyList<JunctionTile> Find()
    {
        var (w, h) = screen.Size;
        var band = JunctionDetector.Band(w, h);
        var bytes = screen.Capture(band.X, band.Y, band.Width, band.Height, out int stride);
        return JunctionDetector.Detect(bytes, band.Width, band.Height, stride, band.X, band.Y, w, h);
    }

    /// <summary>Tiles on the screen now, e.g. "[straight] right" (the chosen one in brackets), or "none".</summary>
    public string Describe()
    {
        var tiles = Find();
        return tiles.Count == 0 ? "none" : List(tiles);
    }

    /// <summary>
    /// Clicks the tile for <paramref name="dir"/> if MyWhoosh shows junction tiles, then checks that it became the
    /// chosen one. TilesShown is false when there are none (the button can then do something else).
    /// </summary>
    public (bool TilesShown, string Result) Choose(TurnDirection dir)
    {
        lock (_gate)
        {
            var tiles = Find();
            if (tiles.Count == 0) return (false, "no junction tiles");
            string list = List(tiles);
            var want = tiles.FirstOrDefault(t => t.Direction == dir);
            if (want is null) return (true, $"{list}: no {dir} here");
            if (want.Selected) return (true, $"{list}: {dir} already chosen");
            if (!MyWhooshInFront) return (true, $"{list}: not clicked, {foreground.ProcessName} is in front");

            var sw = Stopwatch.StartNew();
            pointer.Click(want.X, want.Y);
            if (verifyDelayMs > 0) Thread.Sleep(verifyDelayMs);
            var after = Find();
            bool ok = after.Any(t => t.Selected && t.Direction == dir);
            return (true, $"{list}: clicked {dir} at {want.X},{want.Y} -> " +
                          $"{(ok ? "chosen" : $"not confirmed ({(after.Count == 0 ? "tiles gone" : List(after))})")} in {sw.ElapsedMilliseconds} ms");
        }
    }

    /// <summary>Plain ASCII (the log goes through consoles): "[straight] right".</summary>
    public static string List(IReadOnlyList<JunctionTile> tiles) =>
        string.Join(" ", tiles.Select(t =>
        {
            string a = t.Direction.ToString().ToLowerInvariant();
            return t.Selected ? $"[{a}]" : a;
        }));
}
