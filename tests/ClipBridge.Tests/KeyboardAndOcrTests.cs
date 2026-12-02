using System.Drawing;
using System.Drawing.Imaging;
using ClipBridge.Services;
using Xunit;

namespace ClipBridge.Tests;

public class KeyboardAndOcrTests
{
    [Fact]
    public void PrepareText_NormalizesCrlfAndOptionalTrailingNewlines()
    {
        var input = "line1\r\nline2\rline3\r\n\n";
        var normalized = KeyboardTyperService.PrepareText(input, normalizeNewlines: true, trimTrailingNewlines: false);
        Assert.Equal("line1\nline2\nline3\n\n", normalized);

        var trimmed = KeyboardTyperService.PrepareText(input, normalizeNewlines: true, trimTrailingNewlines: true);
        Assert.Equal("line1\nline2\nline3", trimmed);
    }

    [Fact]
    public void FormatRecognizedLines_JoinsWrappedAndHyphenatedLines()
    {
        var lines = new[] { "Hello", "remote-", "world" };

        Assert.Equal($"Hello{Environment.NewLine}remote-{Environment.NewLine}world",
            WindowsOcrService.FormatRecognizedLines(lines, cleanLineBreaks: false));

        Assert.Equal("Hello remoteworld",
            WindowsOcrService.FormatRecognizedLines(lines, cleanLineBreaks: true));
    }

    [Fact]
    public async Task WindowsOcrService_RecognizesRenderedTextBitmap()
    {
        var service = new WindowsOcrService();
        if (service.GetAvailableLanguages().Count == 0)
        {
            return;
        }

        using var bitmap = new Bitmap(520, 120, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            using var font = new Font("Consolas", 26, FontStyle.Bold);
            g.DrawString("ClipBridge 2026", font, Brushes.Black, new PointF(20, 30));
        }

        var text = await service.RecognizeAsync(bitmap, "en-US");
        Assert.Contains("ClipBridge", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2026", text);
    }
}
