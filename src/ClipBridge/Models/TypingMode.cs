namespace ClipBridge.Models;

/// <summary>
/// Controls how clipboard characters are injected into the active window.
/// </summary>
public enum TypingMode
{
    /// <summary>
    /// Uses real virtual keys and scan codes for standard keyboard characters so HTML5 canvas
    /// remote desktops (noVNC, Guacamole, Citrix, Horizon) receive key/code events, and
    /// falls back to Unicode packet events for non-keyboard characters.
    /// </summary>
    SmartHybrid = 0,

    /// <summary>
    /// Sends only hardware-style Virtual Key + ScanCode events (skips unmappable Unicode characters).
    /// Best for strict VDI/KVM portals that ignore VK_PACKET.
    /// </summary>
    ScanCodeOnly = 1,

    /// <summary>
    /// Sends every character via KEYEVENTF_UNICODE (VK_PACKET).
    /// Best for non-English scripts and emojis when the browser honors e.key.
    /// </summary>
    UnicodeOnly = 2
}

/// <summary>
/// Target shell syntax for encoding small files into keystroke-friendly commands.
/// </summary>
public enum TargetShellType
{
    PowerShell = 0,
    Bash = 1,
    CmdCertUtil = 2
}
