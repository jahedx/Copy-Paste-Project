using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ClipBridge.Services;

/// <summary>
/// Runs offline OCR on captured screen regions using the built-in Windows.Media.Ocr engine.
/// </summary>
public sealed class WindowsOcrService
{
    public IReadOnlyList<(string Tag, string DisplayName)> GetAvailableLanguages()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(lang => (lang.LanguageTag, lang.DisplayName))
            .ToList();
    }

    public async Task<string> RecognizeAsync(Bitmap bitmap, string? preferredLanguageTag = null, bool cleanLineBreaks = false)
    {
        ArgumentNullException.ThrowIfNull(bitmap);

        var engine = CreateEngine(preferredLanguageTag)
            ?? throw new InvalidOperationException("No Windows OCR language pack is installed on this system.");

        using var prepared = UpscaleIfSmall(bitmap);
        using var softwareBitmap = ConvertToSoftwareBitmap(prepared);

        var result = await engine.RecognizeAsync(softwareBitmap);
        var lines = result.Lines.Select(l => l.Text.Trim()).Where(l => l.Length > 0).ToList();

        if (lines.Count == 0)
        {
            return string.Empty;
        }

        return FormatRecognizedLines(lines, cleanLineBreaks);
    }

    public static string FormatRecognizedLines(IReadOnlyList<string> lines, bool cleanLineBreaks)
    {
        if (lines.Count == 0) return string.Empty;

        if (!cleanLineBreaks)
        {
            return string.Join(Environment.NewLine, lines);
        }

        var sb = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (i > 0)
            {
                var prev = lines[i - 1];
                if (prev.EndsWith('-'))
                {
                    sb.Length--;
                }
                else
                {
                    sb.Append(' ');
                }
            }
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static OcrEngine? CreateEngine(string? preferredLanguageTag)
    {
        if (!string.IsNullOrWhiteSpace(preferredLanguageTag))
        {
            try
            {
                var lang = new Language(preferredLanguageTag);
                if (OcrEngine.IsLanguageSupported(lang))
                {
                    return OcrEngine.TryCreateFromLanguage(lang);
                }
            }
            catch
            {
                // Fall back to user profile / first available language
            }
        }

        var userProfileEngine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (userProfileEngine is not null)
        {
            return userProfileEngine;
        }

        var firstAvailable = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
        return firstAvailable is not null ? OcrEngine.TryCreateFromLanguage(firstAvailable) : null;
    }

    private static Bitmap UpscaleIfSmall(Bitmap source)
    {
        // Upscaling small UI screen captures 2x significantly improves OCR accuracy on small fonts
        var scale = (source.Width < 900 || source.Height < 450) ? 2 : 1;
        var targetWidth = Math.Min(source.Width * scale, (int)OcrEngine.MaxImageDimension);
        var targetHeight = Math.Min(source.Height * scale, (int)OcrEngine.MaxImageDimension);

        var dest = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(dest);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(source, 0, 0, targetWidth, targetHeight);
        return dest;
    }

    private static SoftwareBitmap ConvertToSoftwareBitmap(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var byteCount = Math.Abs(data.Stride) * bitmap.Height;
            var buffer = new byte[byteCount];
            Marshal.Copy(data.Scan0, buffer, 0, byteCount);
            return SoftwareBitmap.CreateCopyFromBuffer(
                buffer.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                bitmap.Width,
                bitmap.Height,
                BitmapAlphaMode.Premultiplied);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
