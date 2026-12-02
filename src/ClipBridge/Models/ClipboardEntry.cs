using System.IO;

namespace ClipBridge.Models;

public enum ClipboardEntrySource
{
    LocalClipboard,
    OcrCapture,
    DropzoneReceived
}

/// <summary>
/// Represents a recent text or file entry tracked in ClipBridge history.
/// </summary>
public sealed class ClipboardEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public ClipboardEntrySource Source { get; init; }
    public string Text { get; init; } = string.Empty;
    public IReadOnlyList<string> FilePaths { get; init; } = Array.Empty<string>();

    public bool HasFiles => FilePaths.Count > 0;

    public string Summary
    {
        get
        {
            if (HasFiles)
            {
                return FilePaths.Count == 1
                    ? $"[File] {Path.GetFileName(FilePaths[0])}"
                    : $"[{FilePaths.Count} Files] {Path.GetFileName(FilePaths[0])}...";
            }

            var singleLine = Text.Replace("\r", " ").Replace("\n", " ").Trim();
            if (singleLine.Length > 72)
            {
                singleLine = singleLine[..72] + "...";
            }
            return string.IsNullOrEmpty(singleLine) ? "(empty)" : singleLine;
        }
    }

    public string TimeLabel => Timestamp.ToLocalTime().ToString("HH:mm:ss");
}
