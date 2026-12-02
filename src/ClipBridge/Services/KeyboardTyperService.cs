using System.Runtime.InteropServices;
using ClipBridge.Models;
using ClipBridge.Native;

namespace ClipBridge.Services;

public readonly record struct TypingProgress(int TypedCharacters, int TotalCharacters);

public sealed record TypingResult(bool Completed, bool Cancelled, int TypedCharacters, int TotalCharacters, string Message);

/// <summary>
/// Simulates keyboard input into the currently focused window (e.g., a browser remote desktop tab)
/// using hybrid ScanCode/VirtualKey + Unicode keystroke injection.
/// </summary>
public sealed class KeyboardTyperService
{
    private readonly SemaphoreSlim _typingGate = new(1, 1);
    private CancellationTokenSource? _activeCts;

    public bool IsTyping => _typingGate.CurrentCount == 0;

    public void CancelCurrent()
    {
        try
        {
            _activeCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Normalizes text according to user settings before sending keystrokes.
    /// </summary>
    public static string PrepareText(string? rawText, bool normalizeNewlines, bool trimTrailingNewlines)
    {
        if (string.IsNullOrEmpty(rawText))
        {
            return string.Empty;
        }

        var text = rawText;
        if (normalizeNewlines)
        {
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                       .Replace('\r', '\n');
        }

        if (trimTrailingNewlines)
        {
            text = text.TrimEnd('\r', '\n');
        }

        return text;
    }

    public async Task<TypingResult> TypeTextAsync(
        string rawText,
        AppSettings settings,
        IProgress<TypingProgress>? progress = null,
        CancellationToken externalToken = default)
    {
        var prepared = PrepareText(rawText, settings.NormalizeNewlines, settings.TrimTrailingNewline);
        if (string.IsNullOrEmpty(prepared))
        {
            return new TypingResult(false, false, 0, 0, "Clipboard text is empty.");
        }

        if (prepared.Length > settings.MaxAutoTypeLength)
        {
            return new TypingResult(
                false,
                false,
                0,
                prepared.Length,
                $"Text length ({prepared.Length:N0} chars) exceeds limit ({settings.MaxAutoTypeLength:N0}). Increase limit in Settings or use Dropzone.");
        }

        if (!await _typingGate.WaitAsync(0, externalToken))
        {
            return new TypingResult(false, false, 0, prepared.Length, "Auto-type is already in progress.");
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
        _activeCts = linkedCts;
        var ct = linkedCts.Token;

        var typed = 0;
        var total = prepared.Length;

        try
        {
            await WaitForModifiersReleasedAsync(TimeSpan.FromMilliseconds(1400), ct);

            var foregroundWindow = NativeMethods.GetForegroundWindow();
            var threadId = foregroundWindow != nint.Zero
                ? NativeMethods.GetWindowThreadProcessId(foregroundWindow, out _)
                : 0;
            var keyboardLayout = NativeMethods.GetKeyboardLayout(threadId);

            for (var i = 0; i < total; i++)
            {
                if (ct.IsCancellationRequested || IsKeyPressed(NativeMethods.VK_ESCAPE))
                {
                    return new TypingResult(false, true, typed, total, $"Typing cancelled at {typed}/{total} chars.");
                }

                var ch = prepared[i];

                // Handle UTF-16 surrogate pairs together as one character unit
                if (char.IsHighSurrogate(ch) && i + 1 < total && char.IsLowSurrogate(prepared[i + 1]))
                {
                    if (settings.TypingMode != TypingMode.ScanCodeOnly)
                    {
                        SendUnicodeSurrogatePair(ch, prepared[i + 1]);
                    }
                    i++;
                    typed += 2;
                }
                else
                {
                    SendCharacter(ch, settings.TypingMode, keyboardLayout);
                    typed++;
                }

                progress?.Report(new TypingProgress(typed, total));

                var delayMs = ch == '\n'
                    ? Math.Max(settings.KeystrokeDelayMs, settings.NewlineDelayMs)
                    : settings.KeystrokeDelayMs;

                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, ct);
                }
            }

            return new TypingResult(true, false, typed, total, $"Typed {typed:N0} characters.");
        }
        catch (OperationCanceledException)
        {
            return new TypingResult(false, true, typed, total, $"Typing cancelled at {typed}/{total} chars.");
        }
        finally
        {
            _activeCts = null;
            _typingGate.Release();
        }
    }

    private static async Task WaitForModifiersReleasedAsync(TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!AnyModifierHeld())
            {
                // Small settle pause so the target browser tab finishes processing the hotkey release
                await Task.Delay(45, ct);
                return;
            }
            await Task.Delay(20, ct);
        }

        // Force-release logical modifier states if user is still holding them
        ushort[] modifiers =
        [
            NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL,
            NativeMethods.VK_LMENU, NativeMethods.VK_RMENU,
            NativeMethods.VK_LSHIFT, NativeMethods.VK_RSHIFT
        ];

        foreach (var mod in modifiers)
        {
            if (IsKeyPressed(mod))
            {
                SendVirtualKey(mod, keyUp: true);
            }
        }
    }

    private static bool AnyModifierHeld() =>
        IsKeyPressed(NativeMethods.VK_CONTROL) ||
        IsKeyPressed(NativeMethods.VK_MENU) ||
        IsKeyPressed(NativeMethods.VK_SHIFT) ||
        IsKeyPressed(NativeMethods.VK_LWIN) ||
        IsKeyPressed(NativeMethods.VK_RWIN);

    private static bool IsKeyPressed(ushort vk) =>
        (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static void SendCharacter(char ch, TypingMode mode, nint keyboardLayout)
    {
        if (ch == '\n')
        {
            SendKeyPress(NativeMethods.VK_RETURN, keyboardLayout);
            return;
        }

        if (ch == '\r')
        {
            // Ignore bare \r when CRLF wasn't normalized
            return;
        }

        if (ch == '\t')
        {
            SendKeyPress(NativeMethods.VK_TAB, keyboardLayout);
            return;
        }

        if (mode == TypingMode.UnicodeOnly)
        {
            SendUnicodeChar(ch);
            return;
        }

        // SmartHybrid or ScanCodeOnly: try hardware VK + ScanCode mapping first
        var vkResult = NativeMethods.VkKeyScanExW(ch, keyboardLayout);
        if (vkResult != -1)
        {
            var vk = (ushort)(vkResult & 0xFF);
            var shiftState = (vkResult >> 8) & 0xFF;

            // Only use pure VK+Shift when Ctrl/Alt/AltGr aren't required;
            // AltGr/Ctrl combinations can trigger browser shortcuts in remote tabs.
            if ((shiftState & 6) == 0)
            {
                var needsShift = (shiftState & 1) != 0;
                SendKeyPress(vk, keyboardLayout, needsShift);
                return;
            }
        }

        if (mode == TypingMode.SmartHybrid)
        {
            SendUnicodeChar(ch);
        }
    }

    private static void SendKeyPress(ushort vk, nint keyboardLayout, bool withShift = false)
    {
        var scanCode = (ushort)NativeMethods.MapVirtualKeyExW(vk, NativeMethods.MAPVK_VK_TO_VSC, keyboardLayout);
        var inputs = new List<NativeMethods.INPUT>(4);

        if (withShift)
        {
            var shiftScan = (ushort)NativeMethods.MapVirtualKeyExW(NativeMethods.VK_LSHIFT, NativeMethods.MAPVK_VK_TO_VSC, keyboardLayout);
            inputs.Add(CreateKeyInput(NativeMethods.VK_LSHIFT, shiftScan, 0));
        }

        inputs.Add(CreateKeyInput(vk, scanCode, 0));
        inputs.Add(CreateKeyInput(vk, scanCode, NativeMethods.KEYEVENTF_KEYUP));

        if (withShift)
        {
            var shiftScan = (ushort)NativeMethods.MapVirtualKeyExW(NativeMethods.VK_LSHIFT, NativeMethods.MAPVK_VK_TO_VSC, keyboardLayout);
            inputs.Add(CreateKeyInput(NativeMethods.VK_LSHIFT, shiftScan, NativeMethods.KEYEVENTF_KEYUP));
        }

        var arr = inputs.ToArray();
        NativeMethods.SendInput((uint)arr.Length, arr, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendVirtualKey(ushort vk, bool keyUp)
    {
        var flags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0u;
        var input = new[] { CreateKeyInput(vk, 0, flags) };
        NativeMethods.SendInput(1, input, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendUnicodeChar(char ch)
    {
        var inputs = new[]
        {
            CreateUnicodeInput(ch, 0),
            CreateUnicodeInput(ch, NativeMethods.KEYEVENTF_KEYUP)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static void SendUnicodeSurrogatePair(char high, char low)
    {
        var inputs = new[]
        {
            CreateUnicodeInput(high, 0),
            CreateUnicodeInput(low, 0),
            CreateUnicodeInput(high, NativeMethods.KEYEVENTF_KEYUP),
            CreateUnicodeInput(low, NativeMethods.KEYEVENTF_KEYUP)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT CreateKeyInput(ushort vk, ushort scanCode, uint flags) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                wScan = scanCode,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = nint.Zero
            }
        }
    };

    private static NativeMethods.INPUT CreateUnicodeInput(ushort utf16Unit, uint extraFlags) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = 0,
                wScan = utf16Unit,
                dwFlags = NativeMethods.KEYEVENTF_UNICODE | extraFlags,
                time = 0,
                dwExtraInfo = nint.Zero
            }
        }
    };
}
