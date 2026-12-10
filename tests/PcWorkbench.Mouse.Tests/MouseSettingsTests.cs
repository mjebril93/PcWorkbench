using PcWorkbench.Mouse;

namespace PcWorkbench.Mouse.Tests;

public class MouseSettingsTests
{
    [Fact]
    public void Defaults_AreValid() => Assert.Empty(new MouseSettings().Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void PointerSpeed_OutOfRange_IsInvalid(int speed) =>
        Assert.Single(new MouseSettings { PointerSpeed = speed }.Validate());

    [Theory]
    [InlineData(MouseSettings.ScrollOneScreen)]
    [InlineData(1)]
    [InlineData(100)]
    public void ScrollLines_AllowedValues_AreValid(int lines) =>
        Assert.Empty(new MouseSettings { ScrollLines = lines }.Validate());

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(101)]
    public void ScrollLines_OutOfRange_IsInvalid(int lines) =>
        Assert.Single(new MouseSettings { ScrollLines = lines }.Validate());

    [Theory]
    [InlineData(199)]
    [InlineData(901)]
    public void DoubleClickTime_OutOfRange_IsInvalid(int ms) =>
        Assert.Single(new MouseSettings { DoubleClickTimeMs = ms }.Validate());
}
