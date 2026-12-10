using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class HotkeyTests
{
    [Fact]
    public void Parse_CtrlAltP()
    {
        Assert.True(Hotkey.TryParse("Ctrl+Alt+P", out var hotkey, out _));
        Assert.Equal(new Hotkey(Hotkey.ModControl | Hotkey.ModAlt, 0x50), hotkey);
    }

    [Fact]
    public void Parse_WinShiftF9()
    {
        Assert.True(Hotkey.TryParse("Win+Shift+F9", out var hotkey, out _));
        Assert.Equal(new Hotkey(Hotkey.ModWin | Hotkey.ModShift, 0x78), hotkey);
    }

    [Theory]
    [InlineData("P")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Banana")]
    [InlineData("")]
    public void Invalid(string text)
    {
        Assert.False(Hotkey.TryParse(text, out var hotkey, out var error));
        Assert.Null(hotkey);
        Assert.False(string.IsNullOrEmpty(error));
    }
}
