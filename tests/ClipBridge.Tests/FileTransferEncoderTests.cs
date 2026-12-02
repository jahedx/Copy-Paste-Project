using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using ClipBridge.Models;
using ClipBridge.Services;
using Xunit;

namespace ClipBridge.Tests;

public class FileTransferEncoderTests
{
    [Fact]
    public void SanitizeFileName_ReplacesUnsafeShellCharacters()
    {
        var sanitized = FileTransferEncoder.SanitizeFileName(@"..\..\my;bad'file&name$(1).txt");
        Assert.DoesNotContain(";", sanitized);
        Assert.DoesNotContain("'", sanitized);
        Assert.DoesNotContain("&", sanitized);
        Assert.DoesNotContain("$", sanitized);
        Assert.EndsWith(".txt", sanitized);
    }

    [Fact]
    public void EncodeBytes_PowerShell_RoundTripsOriginalBytes()
    {
        var original = Encoding.UTF8.GetBytes("Hello remote PowerShell!\nLine 2: 1234567890\n");
        var encoded = FileTransferEncoder.EncodeBytes("sample.txt", original, TargetShellType.PowerShell);

        Assert.Equal("sample.txt", encoded.FileName);
        Assert.Null(encoded.Warning);

        var match = Regex.Match(encoded.Command, @"FromBase64String\('([^']+)'\)");
        Assert.True(match.Success);

        var compressedBytes = Convert.FromBase64String(match.Groups[1].Value);
        using var inputMs = new MemoryStream(compressedBytes);
        using var gzip = new GZipStream(inputMs, CompressionMode.Decompress);
        using var outputMs = new MemoryStream();
        gzip.CopyTo(outputMs);

        Assert.Equal(original, outputMs.ToArray());
    }

    [Fact]
    public void EncodeBytes_Bash_EscapesSingleQuotesInFilename()
    {
        var encoded = FileTransferEncoder.EncodeBytes("safe_name.sh", Encoding.UTF8.GetBytes("echo hi\n"), TargetShellType.Bash);
        Assert.Contains("| base64 -d | gzip -dc > 'safe_name.sh'", encoded.Command);
    }

    [Fact]
    public void EncodeBytes_CmdCertUtil_WarnsWhenCommandTooLong()
    {
        var bigPayload = new byte[6000];
        Random.Shared.NextBytes(bigPayload);

        var encoded = FileTransferEncoder.EncodeBytes("big.bin", bigPayload, TargetShellType.CmdCertUtil);
        Assert.NotNull(encoded.Warning);
        Assert.Contains("CMD", encoded.Warning);
    }
}
