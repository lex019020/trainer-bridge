using System.Drawing.Imaging;

namespace TrainerBridge.Ui;

/// <summary>JPEG of the whole screen (to see what MyWhoosh shows when a Click button is pressed).</summary>
static class ScreenShot
{
    public static string Save(string dir, string tag)
    {
        var r = SystemInformation.VirtualScreen;
        using var bmp = new Bitmap(r.Width, r.Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss.fff}-{tag}.jpg");
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg");
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 70L);
        bmp.Save(path, codec, ep);
        return path;
    }
}
