using ClipBridge.Native;
using Xunit;

namespace ClipBridge.Tests;

public class GlobalHotkeyManagerTests
{
    [Theory]
    [InlineData("Ctrl+Alt+V", "Ctrl+Alt+V")]
    [InlineData("control + alt + v", "Ctrl+Alt+V")]
    [InlineData("Ctrl+Shift+F9", "Ctrl+Shift+F9")]
    [InlineData("Win+Alt+Insert", "Win+Alt+Insert")]
    public void TryParse_ValidShortcuts_ReturnCanonicalFormat(string input, string expected)
    {
        var ok = GlobalHotkeyManager.TryParse(input, out var spec, out var error);
        Assert.True(ok, error);
        Assert.Equal(expected, spec.CanonicalText);
        Assert.NotEqual(0u, spec.Modifiers);
        Assert.NotEqual(0u, spec.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("V")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+UnknownKey")]
    public void TryParse_InvalidShortcuts_ReturnFalseWithError(string input)
    {
        var ok = GlobalHotkeyManager.TryParse(input, out _, out var error);
        Assert.False(ok);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
