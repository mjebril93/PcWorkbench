using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class RemapEngineTests
{
    private static RemapEngine EngineWith(MouseButton button, ButtonAction action, bool enabled = true)
    {
        var engine = new RemapEngine();
        engine.Update(new MappingSet { Enabled = enabled, Buttons = { [button] = action } });
        return engine;
    }

    [Fact]
    public void NoMappings_PassesThrough()
    {
        var engine = new RemapEngine();
        Assert.Equal(RemapResult.PassThrough, engine.Handle(MouseButton.Back, true));
        Assert.Equal(RemapResult.PassThrough, engine.Handle(MouseButton.Back, false));
    }

    [Fact]
    public void Disabled_Set_PassesThrough()
    {
        var engine = EngineWith(MouseButton.Back, new ButtonAction(ActionKind.Disabled), enabled: false);
        Assert.False(engine.Handle(MouseButton.Back, true).Suppress);
    }

    [Fact]
    public void DisabledButton_IsSuppressedWithNoOutput()
    {
        var engine = EngineWith(MouseButton.Middle, new ButtonAction(ActionKind.Disabled));
        var down = engine.Handle(MouseButton.Middle, true);
        var up = engine.Handle(MouseButton.Middle, false);
        Assert.True(down.Suppress);
        Assert.Empty(down.Steps);
        Assert.True(up.Suppress);
        Assert.Empty(up.Steps);
    }

    [Fact]
    public void Keys_PressOnDown_ReleaseInReverseOnUp()
    {
        var engine = EngineWith(MouseButton.Back, new ButtonAction(ActionKind.Keys, "Ctrl+T"));

        var down = engine.Handle(MouseButton.Back, true);
        var up = engine.Handle(MouseButton.Back, false);

        Assert.Equal(new[] { OutputStep.KeyDown(0x11), OutputStep.KeyDown(0x54) }, down.Steps);
        Assert.Equal(new[] { OutputStep.KeyUp(0x54), OutputStep.KeyUp(0x11) }, up.Steps);
    }

    [Fact]
    public void Click_MapsDownAndUp()
    {
        var engine = EngineWith(MouseButton.Forward, new ButtonAction(ActionKind.Click, "Middle"));
        Assert.Equal(new[] { OutputStep.MouseDown(MouseButton.Middle) }, engine.Handle(MouseButton.Forward, true).Steps);
        Assert.Equal(new[] { OutputStep.MouseUp(MouseButton.Middle) }, engine.Handle(MouseButton.Forward, false).Steps);
    }

    [Fact]
    public void Text_TypesOnDownOnly()
    {
        var engine = EngineWith(MouseButton.Back, new ButtonAction(ActionKind.Text, "hi"));
        Assert.Equal(new[] { OutputStep.Type("hi") }, engine.Handle(MouseButton.Back, true).Steps);
        var up = engine.Handle(MouseButton.Back, false);
        Assert.True(up.Suppress);
        Assert.Empty(up.Steps);
    }

    [Fact]
    public void ChangingMappingsWhileHeld_StillReleasesOriginalKeys()
    {
        var engine = EngineWith(MouseButton.Back, new ButtonAction(ActionKind.Keys, "Shift"));
        engine.Handle(MouseButton.Back, true);

        engine.Update(new MappingSet()); // remapping turned off mid-press

        var up = engine.Handle(MouseButton.Back, false);
        Assert.True(up.Suppress);
        Assert.Equal(new[] { OutputStep.KeyUp(0x10) }, up.Steps);
    }

    [Fact]
    public void ReleaseOfPassedThroughPress_PassesThrough()
    {
        var engine = new RemapEngine();
        engine.Handle(MouseButton.Back, true);
        engine.Update(new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Disabled) } });

        Assert.False(engine.Handle(MouseButton.Back, false).Suppress);
    }

    [Fact]
    public void LeftButton_IsNeverRemapped()
    {
        var engine = new RemapEngine();
        engine.Update(new MappingSet { Enabled = true });
        Assert.False(engine.Handle(MouseButton.Left, true).Suppress);
    }

    [Fact]
    public void Update_Invalid_Throws() =>
        Assert.Throws<ArgumentException>(() =>
            new RemapEngine().Update(new MappingSet { Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Keys, "Nope") } }));
}

public class RemapEngineMacroTests
{
    private static readonly Macro Copy = Macro.Parse("down Ctrl\npress C\nup Ctrl");

    [Fact]
    public void Macro_PlaysOnPress_NothingOnRelease()
    {
        var engine = new RemapEngine();
        engine.SetMacros(new Dictionary<string, Macro> { ["Copy"] = Copy });
        engine.Update(new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Macro, "copy") } });

        Assert.Equal(Copy.Steps, engine.Handle(MouseButton.Back, true).Steps);
        var up = engine.Handle(MouseButton.Back, false);
        Assert.True(up.Suppress);
        Assert.Empty(up.Steps);
    }

    [Fact]
    public void Update_UnknownMacro_Throws() =>
        Assert.Throws<ArgumentException>(() => new RemapEngine().Update(
            new MappingSet { Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Macro, "Missing") } }));

    [Fact]
    public void DeletedMacro_ButtonWorksNormally()
    {
        var engine = new RemapEngine();
        engine.SetMacros(new Dictionary<string, Macro> { ["Copy"] = Copy });
        engine.Update(new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Macro, "Copy") } });

        engine.SetMacros(new Dictionary<string, Macro>());

        Assert.False(engine.Handle(MouseButton.Back, true).Suppress);
    }
}
