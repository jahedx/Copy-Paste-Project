using System.Windows.Forms;
using ClipBridge.Native;

namespace ClipBridge.Native;

/// <summary>
/// Parsed keyboard shortcut specification.
/// </summary>
public readonly record struct HotkeySpec(uint Modifiers, uint VirtualKey, string CanonicalText);

/// <summary>
/// Registers system-wide hotkeys using a hidden Win32 message window.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private readonly HotkeyMessageWindow _window;
    private readonly Dictionary<int, Action> _callbacks = new();
    private int _nextId = 100;
    private bool _disposed;

    public GlobalHotkeyManager()
    {
        _window = new HotkeyMessageWindow(OnHotkeyTriggered);
    }

    public static bool TryParse(string? shortcut, out HotkeySpec spec, out string error)
    {
        spec = default;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(shortcut))
        {
            error = "Shortcut cannot be empty.";
            return false;
        }

        uint modifiers = 0;
        uint? virtualKey = null;
        var parts = shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var modLabels = new List<string>();
        string? keyLabel = null;

        foreach (var raw in parts)
        {
            var token = raw.ToUpperInvariant();
            switch (token)
            {
                case "CTRL":
                case "CONTROL":
                    if ((modifiers & NativeMethods.MOD_CONTROL) == 0)
                    {
                        modifiers |= NativeMethods.MOD_CONTROL;
                        modLabels.Add("Ctrl");
                    }
                    break;
                case "ALT":
                    if ((modifiers & NativeMethods.MOD_ALT) == 0)
                    {
                        modifiers |= NativeMethods.MOD_ALT;
                        modLabels.Add("Alt");
                    }
                    break;
                case "SHIFT":
                    if ((modifiers & NativeMethods.MOD_SHIFT) == 0)
                    {
                        modifiers |= NativeMethods.MOD_SHIFT;
                        modLabels.Add("Shift");
                    }
                    break;
                case "WIN":
                case "WINDOWS":
                    if ((modifiers & NativeMethods.MOD_WIN) == 0)
                    {
                        modifiers |= NativeMethods.MOD_WIN;
                        modLabels.Add("Win");
                    }
                    break;
                default:
                    if (virtualKey is not null)
                    {
                        error = $"Multiple main keys specified in '{shortcut}'.";
                        return false;
                    }

                    if (!TryParseMainKey(token, out var vk, out var normalizedName))
                    {
                        error = $"Unrecognized key '{raw}'.";
                        return false;
                    }

                    virtualKey = vk;
                    keyLabel = normalizedName;
                    break;
            }
        }

        if (virtualKey is null || keyLabel is null)
        {
            error = "Shortcut must include a main key (for example V, C, F9, Insert).";
            return false;
        }

        if (modifiers == 0)
        {
            error = "Shortcut must include at least one modifier (Ctrl, Alt, Shift, or Win).";
            return false;
        }

        var canonical = string.Join('+', modLabels.Append(keyLabel));
        spec = new HotkeySpec(modifiers, virtualKey.Value, canonical);
        return true;
    }

    public bool TryRegister(string shortcut, Action callback, out string error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!TryParse(shortcut, out var spec, out error))
        {
            return false;
        }

        var id = ++_nextId;
        if (!NativeMethods.RegisterHotKey(_window.Handle, id, spec.Modifiers | NativeMethods.MOD_NOREPEAT, spec.VirtualKey))
        {
            error = $"Could not register '{spec.CanonicalText}'. It may already be in use by another app.";
            return false;
        }

        _callbacks[id] = callback;
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _callbacks.Keys.ToList())
        {
            NativeMethods.UnregisterHotKey(_window.Handle, id);
        }
        _callbacks.Clear();
    }

    private void OnHotkeyTriggered(int id)
    {
        if (_callbacks.TryGetValue(id, out var callback))
        {
            callback();
        }
    }

    private static bool TryParseMainKey(string token, out uint vk, out string normalizedName)
    {
        vk = 0;
        normalizedName = token;

        if (token.Length == 1)
        {
            var ch = token[0];
            if (ch is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = ch;
                normalizedName = ch.ToString();
                return true;
            }
        }

        if (token.StartsWith('F') && int.TryParse(token[1..], out var fNum) && fNum is >= 1 and <= 24)
        {
            vk = (uint)(0x70 + (fNum - 1));
            normalizedName = $"F{fNum}";
            return true;
        }

        switch (token)
        {
            case "INSERT":
            case "INS":
                vk = 0x2D;
                normalizedName = "Insert";
                return true;
            case "DELETE":
            case "DEL":
                vk = 0x2E;
                normalizedName = "Delete";
                return true;
            case "HOME":
                vk = 0x24;
                normalizedName = "Home";
                return true;
            case "END":
                vk = 0x23;
                normalizedName = "End";
                return true;
            case "PAGEUP":
            case "PGUP":
                vk = 0x21;
                normalizedName = "PageUp";
                return true;
            case "PAGEDOWN":
            case "PGDN":
                vk = 0x22;
                normalizedName = "PageDown";
                return true;
            case "SPACE":
                vk = 0x20;
                normalizedName = "Space";
                return true;
            case "PAUSE":
                vk = 0x13;
                normalizedName = "Pause";
                return true;
            default:
                return false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        _window.DestroyHandle();
    }

    private sealed class HotkeyMessageWindow : NativeWindow
    {
        private readonly Action<int> _onHotkey;

        public HotkeyMessageWindow(Action<int> onHotkey)
        {
            _onHotkey = onHotkey;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                _onHotkey(m.WParam.ToInt32());
            }
            base.WndProc(ref m);
        }
    }
}
