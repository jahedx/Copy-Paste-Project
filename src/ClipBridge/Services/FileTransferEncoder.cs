using System.IO;
using System.IO.Compression;
using System.Text;
using ClipBridge.Models;

namespace ClipBridge.Services;

public sealed record EncodedFileCommand(
    string FileName,
    long OriginalBytes,
    int CompressedBase64Length,
    string Command,
    string? Warning);

/// <summary>
/// Encodes a local file into a self-extracting shell command that can be typed into a remote
/// terminal when clipboard/network file transfer is unavailable.
/// </summary>
public static class FileTransferEncoder
{
    public const int RecommendedMaxFileBytes = 100 * 1024; // 100 KB

    public static EncodedFileCommand EncodeFile(string filePath, TargetShellType shellType)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("File not found.", filePath);
        }

        var bytes = File.ReadAllBytes(filePath);
        var fileName = SanitizeFileName(Path.GetFileName(filePath));
        return EncodeBytes(fileName, bytes, shellType);
    }

    public static EncodedFileCommand EncodeBytes(string fileName, byte[] rawBytes, TargetShellType shellType)
    {
        var safeName = SanitizeFileName(fileName);
        string command;
        int payloadLength;
        string? warning = null;

        if (shellType == TargetShellType.CmdCertUtil)
        {
            var base64 = Convert.ToBase64String(rawBytes);
            payloadLength = base64.Length;
            command = BuildCmdCertUtilCommand(safeName, base64);
            if (command.Length > 7500)
            {
                warning = "CMD line length exceeds ~7,500 chars and may fail in cmd.exe. Prefer PowerShell or Dropzone.";
            }
        }
        else
        {
            var gzipBase64 = CompressToBase64(rawBytes);
            payloadLength = gzipBase64.Length;
            command = shellType == TargetShellType.PowerShell
                ? BuildPowerShellCommand(safeName, gzipBase64)
                : BuildBashCommand(safeName, gzipBase64);
        }

        if (rawBytes.Length > RecommendedMaxFileBytes && warning is null)
        {
            warning = $"File is {rawBytes.Length / 1024.0:F1} KB; typing {command.Length:N0} chars via keystrokes may take a while. Consider Local Dropzone if network allows.";
        }

        return new EncodedFileCommand(safeName, rawBytes.Length, payloadLength, command, warning);
    }

    public static string SanitizeFileName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
        {
            return "transferred_file.bin";
        }

        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            // Keep safe filename characters only to avoid shell injection or quoting edge cases
            if (char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_' or ' ')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('_');
            }
        }

        var cleaned = sb.ToString().Trim();
        return string.IsNullOrEmpty(cleaned) || cleaned is "." or ".."
            ? "transferred_file.bin"
            : cleaned;
    }

    private static string CompressToBase64(byte[] rawBytes)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            gzip.Write(rawBytes, 0, rawBytes.Length);
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    private static string BuildPowerShellCommand(string safeFileName, string gzipBase64)
    {
        var escaped = safeFileName.Replace("'", "''", StringComparison.Ordinal);
        return $"$m=[IO.MemoryStream]::new([Convert]::FromBase64String('{gzipBase64}'));" +
               "$g=[IO.Compression.GZipStream]::new($m,[IO.Compression.CompressionMode]::Decompress);" +
               $"$o=[IO.File]::Create('{escaped}');$g.CopyTo($o);$o.Close();$g.Close();$m.Close()";
    }

    private static string BuildBashCommand(string safeFileName, string gzipBase64)
    {
        var escaped = safeFileName.Replace("'", "'\\''", StringComparison.Ordinal);
        return $"printf '%s' '{gzipBase64}' | base64 -d | gzip -dc > '{escaped}'";
    }

    private static string BuildCmdCertUtilCommand(string safeFileName, string rawBase64)
    {
        var tempB64 = safeFileName + ".b64";
        return $"echo {rawBase64}>\"{tempB64}\" & certutil -f -decode \"{tempB64}\" \"{safeFileName}\" & del \"{tempB64}\"";
    }
}
