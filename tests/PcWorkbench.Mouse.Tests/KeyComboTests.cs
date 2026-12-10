using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class KeyComboTests
{
    [Fact]
    public void Parse_Combo_ReturnsKeysInOrder() =>
        Assert.Equal(new ushort[] { 0x11, 0x10, 0x54 }, KeyCombo.Parse("Ctrl+Shift+T"));

    [Theory]
    [InlineData("ctrl + t", new ushort[] { 0x11, 0x54 })]
    [InlineData("F5", new ushort[] { 0x74 })]
    [InlineData("F24", new ushort[] { 0x87 })]
    [InlineData("PlayPause", new ushort[] { 0xB3 })]
    [InlineData("Alt+4", new ushort[] { 0x12, 0x34 })]
    public void Parse_IsCaseInsensitiveAndTrims(string text, ushort[] expected) =>
        Assert.Equal(expected, KeyCombo.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+Control+T")]
    public void TryParse_Invalid_ReturnsError(string text)
    {
        Assert.False(KeyCombo.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }
}
