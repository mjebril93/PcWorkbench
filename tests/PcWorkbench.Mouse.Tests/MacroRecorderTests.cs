using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class MacroRecorderTests
{
    [Fact]
    public void Records_KeysAndGaps()
    {
        var r = new MacroRecorder();
        r.Start();
        r.OnKey(0x41, true, 1000);
        r.OnKey(0x41, false, 1005); // 5 ms gap: dropped
        r.OnKey(0x42, true, 1105);  // 100 ms gap: kept
        r.OnKey(0x42, false, 9000); // long gap: capped

        Assert.Equal(new[]
        {
            OutputStep.KeyDown(0x41),
            OutputStep.KeyUp(0x41),
            OutputStep.Wait(100),
            OutputStep.KeyDown(0x42),
            OutputStep.Wait(MacroRecorder.MaxRecordedWaitMs),
            OutputStep.KeyUp(0x42),
        }, r.Stop());
    }

    [Fact]
    public void Ignores_AutoRepeat_And_ReleaseOfKeysHeldBeforeStart()
    {
        var r = new MacroRecorder();
        r.Start();
        r.OnKey(0x10, false, 0);   // Shift was down before recording
        r.OnKey(0x41, true, 0);
        r.OnKey(0x41, true, 0);    // auto-repeat
        r.OnKey(0x41, false, 0);

        Assert.Equal(new[] { OutputStep.KeyDown(0x41), OutputStep.KeyUp(0x41) }, r.Stop());
    }

    [Fact]
    public void Stop_ReleasesHeldKeysInReverseOrder()
    {
        var r = new MacroRecorder();
        r.Start();
        r.OnKey(0x11, true, 0);
        r.OnKey(0x10, true, 0);

        var steps = r.Stop();

        Assert.Equal(new[] { OutputStep.KeyDown(0x11), OutputStep.KeyDown(0x10), OutputStep.KeyUp(0x10), OutputStep.KeyUp(0x11) }, steps);
        Assert.True(Macro.TryParse(Macro.Format(steps), out _, out _));
    }

    [Fact]
    public void NotRecording_IgnoresKeys()
    {
        var r = new MacroRecorder();
        r.OnKey(0x41, true, 0);
        r.Start();
        Assert.Empty(r.Stop());
    }

    [Fact]
    public void TimeWraparound_IsHandled()
    {
        var r = new MacroRecorder();
        r.Start();
        r.OnKey(0x41, true, uint.MaxValue - 49);
        r.OnKey(0x41, false, 50); // 100 ms later, after the counter wrapped
        Assert.Contains(OutputStep.Wait(100), r.Stop());
    }
}
