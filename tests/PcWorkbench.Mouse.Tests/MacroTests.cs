using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class MacroTests
{
    [Fact]
    public void Parse_AllCommands()
    {
        var macro = Macro.Parse("""
            # copy
            down Ctrl
            press C
            wait 50
            up Ctrl
            type hello world
            """);

        Assert.Equal(new[]
        {
            OutputStep.KeyDown(0x11),
            OutputStep.KeyDown(0x43),
            OutputStep.KeyUp(0x43),
            OutputStep.Wait(50),
            OutputStep.KeyUp(0x11),
            OutputStep.Type("hello world"),
        }, macro.Steps);
    }

    [Fact]
    public void Parse_HexKeyCode() =>
        Assert.Equal(new[] { OutputStep.KeyDown(0xBA), OutputStep.KeyUp(0xBA) }, Macro.Parse("press 0xBA").Steps);

    [Theory]
    [InlineData("", "no steps")]
    [InlineData("# only a comment", "no steps")]
    [InlineData("jump 5", "Line 1")]
    [InlineData("press Banana", "Unknown key")]
    [InlineData("wait 0", "milliseconds")]
    [InlineData("wait 60001", "milliseconds")]
    [InlineData("wait abc", "milliseconds")]
    [InlineData("type", "needs some text")]
    [InlineData("down Ctrl", "never released")]
    [InlineData("up Ctrl", "without being pressed")]
    [InlineData("down Ctrl\ndown Ctrl\nup Ctrl", "pressed twice")]
    [InlineData("press A\nbad", "Line 2")]
    public void TryParse_Invalid_ExplainsWhy(string script, string expectedInError)
    {
        Assert.False(Macro.TryParse(script, out _, out var error));
        Assert.Contains(expectedInError, error);
    }

    [Fact]
    public void Format_ThenParse_RoundTrips()
    {
        var steps = new[]
        {
            OutputStep.KeyDown(0x11),
            OutputStep.Wait(30),
            OutputStep.KeyDown(0x56),
            OutputStep.KeyUp(0x56),
            OutputStep.KeyUp(0x11),
            OutputStep.Type("done"),
        };

        var script = Macro.Format(steps);

        Assert.Equal("down Ctrl\nwait 30\npress V\nup Ctrl\ntype done\n", script.Replace("\r\n", "\n"));
        Assert.Equal(steps, Macro.Parse(script).Steps);
    }
}
