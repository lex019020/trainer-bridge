namespace TrainerBridge.Ui;

/// <summary>
/// A window's fonts, each made once per family, size, style and unit (the windows over the game repaint up to 60 times a
/// second and made new ones on every paint). The window owns them: it clears the cache when the displays change (the
/// sizes follow the screen) and disposes it with itself. UI thread only.
/// </summary>
sealed class FontCache : IDisposable
{
    readonly Dictionary<(string Family, float Size, FontStyle Style, GraphicsUnit Unit), Font> _fonts = [];

    /// <summary>The font, kept for the next paint: never dispose it.</summary>
    public Font Get(string family, float size, FontStyle style, GraphicsUnit unit)
    {
        var key = (family, size, style, unit);
        if (!_fonts.TryGetValue(key, out var font)) _fonts[key] = font = new Font(family, size, style, unit);
        return font;
    }

    public void Clear()
    {
        foreach (var f in _fonts.Values) f.Dispose();
        _fonts.Clear();
    }

    public void Dispose() => Clear();
}
