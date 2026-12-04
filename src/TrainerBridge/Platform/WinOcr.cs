using TrainerBridge.Core;
using TrainerBridge.Core.Platform;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;

namespace TrainerBridge.Platform;

/// <summary>
/// Text on the screen through the OCR built into Windows (Windows.Media.Ocr, English when installed: MyWhoosh's
/// interface is English). Used for the rider's name and weight (a region is a few hundred pixels, read in ~100 ms) and
/// to find the Zwift launcher's start button by its words.
/// </summary>
sealed class WinOcr(IScreen screen) : ITextReader
{
    readonly OcrEngine? _engine = Create();
    readonly Lock _gate = new();

    static OcrEngine? Create()
    {
        try
        {
            var en = new Language("en-US");
            var engine = OcrEngine.IsLanguageSupported(en) ? OcrEngine.TryCreateFromLanguage(en) : OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null) Log.Warn("ocr: no OCR language installed in Windows");
            return engine;
        }
        catch (Exception ex)
        {
            Log.Warn($"ocr: {ex.Message}");
            return null;
        }
    }

    public string Read(int x, int y, int width, int height) =>
        Recognize(x, y, width, height) is { } result ? string.Join('\n', result.Lines.Select(l => l.Text)) : "";

    public IReadOnlyList<TextLine> Lines(int x, int y, int width, int height) =>
        Recognize(x, y, width, height) is { } result
            ? result.Lines.Select(l => new TextLine(l.Text, l.Words.Select(w => new TextWord(w.Text,
                x + (int)w.BoundingRect.X, y + (int)w.BoundingRect.Y, (int)w.BoundingRect.Width, (int)w.BoundingRect.Height)).ToList())).ToList()
            : [];

    OcrResult? Recognize(int x, int y, int width, int height)
    {
        if (_engine is null || width < 8 || height < 8) return null;
        var px = screen.Capture(x, y, width, height, out int stride);
        if (stride != width * 4)
        {
            var packed = new byte[width * height * 4];
            for (int row = 0; row < height; row++) Buffer.BlockCopy(px, row * stride, packed, row * width * 4, width * 4);
            px = packed;
        }
        using var bmp = SoftwareBitmap.CreateCopyFromBuffer(CryptographicBuffer.CreateFromByteArray(px), BitmapPixelFormat.Bgra8,
            width, height, BitmapAlphaMode.Premultiplied);
        lock (_gate) return _engine.RecognizeAsync(bmp).AsTask().GetAwaiter().GetResult();
    }
}
