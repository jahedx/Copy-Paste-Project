using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using ClipBridge.Native;
using Point = System.Windows.Point;

namespace ClipBridge.Views;

/// <summary>
/// Full-virtual-screen snipping overlay that displays a frozen screenshot and returns the cropped region.
/// </summary>
public partial class SnipOverlayWindow : Window
{
    private readonly Bitmap _fullScreenBitmap;
    private readonly Rectangle _virtualBounds;
    private Point _startPoint;
    private bool _isDragging;

    public Bitmap? CapturedRegion { get; private set; }

    public SnipOverlayWindow(Bitmap fullScreenBitmap)
    {
        InitializeComponent();
        _fullScreenBitmap = fullScreenBitmap;
        _virtualBounds = SystemInformation.VirtualScreen;

        ScreenshotImage.Source = ToBitmapImage(fullScreenBitmap);

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        KeyDown += OnKeyDown;
        MouseRightButtonDown += (_, _) => CancelAndClose();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HWND_TOPMOST,
            _virtualBounds.Left,
            _virtualBounds.Top,
            _virtualBounds.Width,
            _virtualBounds.Height,
            NativeMethods.SWP_SHOWWINDOW);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        FullDimMask.Width = OverlayCanvas.ActualWidth;
        FullDimMask.Height = OverlayCanvas.ActualHeight;
        Canvas.SetLeft(FullDimMask, 0);
        Canvas.SetTop(FullDimMask, 0);
        Activate();
        Focus();
    }

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelAndClose();
        }
    }

    private void RootGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _startPoint = e.GetPosition(RootGrid);
        _isDragging = true;
        RootGrid.CaptureMouse();

        FullDimMask.Visibility = Visibility.Collapsed;
        SelectionRect.Visibility = Visibility.Visible;
        UpdateSelectionVisual(_startPoint, _startPoint);
    }

    private void RootGrid_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDragging) return;
        UpdateSelectionVisual(_startPoint, e.GetPosition(RootGrid));
    }

    private void RootGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;
        _isDragging = false;
        RootGrid.ReleaseMouseCapture();

        var endPoint = e.GetPosition(RootGrid);
        var x = Math.Min(_startPoint.X, endPoint.X);
        var y = Math.Min(_startPoint.Y, endPoint.Y);
        var w = Math.Abs(endPoint.X - _startPoint.X);
        var h = Math.Abs(endPoint.Y - _startPoint.Y);

        var canvasW = Math.Max(1.0, RootGrid.ActualWidth);
        var canvasH = Math.Max(1.0, RootGrid.ActualHeight);

        var pxX = Math.Clamp((int)Math.Round(x / canvasW * _fullScreenBitmap.Width), 0, _fullScreenBitmap.Width - 1);
        var pxY = Math.Clamp((int)Math.Round(y / canvasH * _fullScreenBitmap.Height), 0, _fullScreenBitmap.Height - 1);
        var pxW = Math.Clamp((int)Math.Round(w / canvasW * _fullScreenBitmap.Width), 0, _fullScreenBitmap.Width - pxX);
        var pxH = Math.Clamp((int)Math.Round(h / canvasH * _fullScreenBitmap.Height), 0, _fullScreenBitmap.Height - pxY);

        if (pxW < 8 || pxH < 8)
        {
            CancelAndClose();
            return;
        }

        CapturedRegion = _fullScreenBitmap.Clone(
            new Rectangle(pxX, pxY, pxW, pxH),
            PixelFormat.Format32bppArgb);
        DialogResult = true;
        Close();
    }

    private void UpdateSelectionVisual(Point a, Point b)
    {
        var canvasW = OverlayCanvas.ActualWidth;
        var canvasH = OverlayCanvas.ActualHeight;

        var left = Math.Clamp(Math.Min(a.X, b.X), 0, canvasW);
        var top = Math.Clamp(Math.Min(a.Y, b.Y), 0, canvasH);
        var right = Math.Clamp(Math.Max(a.X, b.X), 0, canvasW);
        var bottom = Math.Clamp(Math.Max(a.Y, b.Y), 0, canvasH);
        var width = right - left;
        var height = bottom - top;

        Canvas.SetLeft(SelectionRect, left);
        Canvas.SetTop(SelectionRect, top);
        SelectionRect.Width = width;
        SelectionRect.Height = height;

        // 4 surrounding dim masks leave the selected region bright and unobstructed
        SetMask(TopMask, 0, 0, canvasW, top);
        SetMask(BottomMask, 0, bottom, canvasW, Math.Max(0, canvasH - bottom));
        SetMask(LeftMask, 0, top, left, height);
        SetMask(RightMask, right, top, Math.Max(0, canvasW - right), height);

        HintText.Text = $"{(int)width} × {(int)height} — release to OCR (Esc to cancel)";
    }

    private static void SetMask(System.Windows.Shapes.Rectangle mask, double x, double y, double w, double h)
    {
        Canvas.SetLeft(mask, x);
        Canvas.SetTop(mask, y);
        mask.Width = Math.Max(0, w);
        mask.Height = Math.Max(0, h);
    }

    private void CancelAndClose()
    {
        DialogResult = false;
        Close();
    }

    private static BitmapImage ToBitmapImage(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        ms.Position = 0;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
