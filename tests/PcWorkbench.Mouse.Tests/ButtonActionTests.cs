using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class ButtonActionTests
{
    [Theory]
    [InlineData(ActionKind.Default, "")]
    [InlineData(ActionKind.Disabled, "")]
    [InlineData(ActionKind.Keys, "Ctrl+C")]
    [InlineData(ActionKind.Click, "right")]
    [InlineData(ActionKind.Text, "hello")]
    public void Valid_Actions(ActionKind kind, string value) =>
        Assert.Null(new ButtonAction(kind, value).Validate());

    [Theory]
    [InlineData(ActionKind.Keys, "")]
    [InlineData(ActionKind.Click, "Thumb")]
    [InlineData(ActionKind.Click, "7")]
    [InlineData(ActionKind.Text, "")]
    public void Invalid_Actions(ActionKind kind, string value) =>
        Assert.NotNull(new ButtonAction(kind, value).Validate());

    [Fact]
    public void MappingSet_RejectsRemappingLeftButton()
    {
        var set = new MappingSet { Buttons = { [MouseButton.Left] = new ButtonAction(ActionKind.Disabled) } };
        Assert.Single(set.Validate());
    }
}
