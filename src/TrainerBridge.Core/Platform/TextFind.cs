namespace TrainerBridge.Core.Platform;

/// <summary>A word read on the screen and its box (<see cref="IScreen"/> pixels).</summary>
public readonly record struct TextWord(string Text, int X, int Y, int Width, int Height);

/// <summary>A line read on the screen: its text and its words, left to right.</summary>
public sealed record TextLine(string Text, IReadOnlyList<TextWord> Words);

/// <summary>Finds a button on the screen by its words (OCR), not by where it was last time.</summary>
public static class TextFind
{
    /// <summary>Letters and digits only, upper case: "Let's Go", "LETS GO" and "LET'S GO" read alike.</summary>
    public static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>
    /// The box around the words of <paramref name="phrase"/>, one right after the other on a line (or read as one word),
    /// or null when they are not on the screen.
    /// </summary>
    public static TextWord? Phrase(IEnumerable<TextLine> lines, string phrase)
    {
        var want = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Key).Where(k => k.Length > 0).ToArray();
        if (want.Length == 0) return null;
        var joined = string.Concat(want);
        foreach (var line in lines)
        {
            var words = line.Words;
            for (int i = 0; i + want.Length <= words.Count; i++)
            {
                int j = 0;
                while (j < want.Length && Key(words[i + j].Text) == want[j]) j++;
                if (j == want.Length) return Box(words.Skip(i).Take(want.Length), phrase);
            }
            foreach (var w in words)
                if (Key(w.Text) == joined) return w with { Text = phrase };
        }
        return null;
    }

    static TextWord Box(IEnumerable<TextWord> words, string text)
    {
        var ws = words.ToList();
        int x0 = ws.Min(w => w.X), y0 = ws.Min(w => w.Y);
        int x1 = ws.Max(w => w.X + w.Width), y1 = ws.Max(w => w.Y + w.Height);
        return new TextWord(text, x0, y0, x1 - x0, y1 - y0);
    }
}
