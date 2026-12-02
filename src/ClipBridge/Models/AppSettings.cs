using ClipBridge.Models;

namespace ClipBridge.Models;

/// <summary>
/// Persistent user preferences for ClipBridge.
/// </summary>
public sealed class AppSettings
{
    public string PasteHotkey { get; set; } = "Ctrl+Alt+V";
    public string OcrSnipHotkey { get; set; } = "Ctrl+Alt+C";
    public string AbortHotkey { get; set; } = "Ctrl+Alt+X";

    public TypingMode TypingMode { get; set; } = TypingMode.SmartHybrid;

    /// <summary>Delay in milliseconds between simulated keystrokes.</summary>
    public int KeystrokeDelayMs { get; set; } = 10;

    /// <summary>Extra delay in milliseconds after Enter/Return so remote shells/editors keep up.</summary>
    public int NewlineDelayMs { get; set; } = 25;

    /// <summary>Normalize CRLF (\r\n) to LF (\n) before typing to avoid double newlines in remote terminals.</summary>
    public bool NormalizeNewlines { get; set; } = true;

    /// <summary>Trim leading/trailing newlines from clipboard text before typing.</summary>
    public bool TrimTrailingNewline { get; set; } = false;

    /// <summary>Join single line breaks produced by OCR wrapping when appropriate.</summary>
    public bool CleanOcrWhitespace { get; set; } = false;

    /// <summary>Preferred OCR language tag (e.g. "en-US"). Empty uses system/first available.</summary>
    public string OcrLanguageTag { get; set; } = "en-US";

    /// <summary>Preferred remote shell when typing a copied file.</summary>
    public TargetShellType DefaultFileShell { get; set; } = TargetShellType.PowerShell;

    /// <summary>Maximum text length before prompting/guarding accidental multi-page typing.</summary>
    public int MaxAutoTypeLength { get; set; } = 25000;

    /// <summary>Minimize to system tray instead of exiting when closing the main window.</summary>
    public bool MinimizeToTrayOnClose { get; set; } = true;

    /// <summary>Port used by the optional local web dropzone.</summary>
    public int DropzonePort { get; set; } = 47890;

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
