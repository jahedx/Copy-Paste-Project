using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace ClipBridge.Services;

/// <summary>
/// Captures desktop screen regions across all monitors in physical pixel coordinates.
/// </summary>
public sealed class ScreenCaptureService
{
    public Bitmap CaptureVirtualScreen()
    {
        var bounds = SystemInformation.VirtualScreen;
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }

    public Bitmap CaptureRegion(Rectangle physicalRect)
    {
        if (physicalRect.Width <= 0 || physicalRect.Height <= 0)
        {
            throw new ArgumentException("Capture region must have positive width and height.", nameof(physicalRect));
        }

        var bitmap = new Bitmap(physicalRect.Width, physicalRect.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.CopyFromScreen(physicalRect.Left, physicalRect.Top, 0, 0, physicalRect.Size, CopyPixelOperation.SourceCopy);
        return bitmap;
    }
}
