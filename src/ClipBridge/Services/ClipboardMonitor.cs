using System.Windows;
using System.Windows.Interop;
using ClipBridge.Native;

namespace ClipBridge.Services;

/// <summary>
/// Listens for Windows clipboard changes via AddClipboardFormatListener on a WPF Window.
/// </summary>
public sealed class ClipboardMonitor : IDisposable
{
    private HwndSource? _hwndSource;
    private nint _hwnd;
    private bool _disposed;

    public event EventHandler? ClipboardChanged;

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var helper = new WindowInteropHelper(window);
        _hwnd = helper.EnsureHandle();
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        NativeMethods.AddClipboardFormatListener(_hwnd);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            ClipboardChanged?.Invoke(this, EventArgs.Empty);
        }
        return nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwnd != nint.Zero)
        {
            NativeMethods.RemoveClipboardFormatListener(_hwnd);
        }
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
