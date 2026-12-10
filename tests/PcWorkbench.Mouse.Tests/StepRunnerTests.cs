using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public class StepRunnerTests
{
    private sealed class RecordingSender : IInputSender
    {
        public List<IReadOnlyList<OutputStep>> Batches { get; } = [];
        public Action? OnSend { get; set; }

        public void Send(IReadOnlyList<OutputStep> steps)
        {
            Batches.Add(steps);
            OnSend?.Invoke();
        }
    }

    [Fact]
    public async Task SendsBatchesSplitByWaits()
    {
        var sender = new RecordingSender();
        var steps = Macro.Parse("press A\nwait 1\npress B").Steps;

        await StepRunner.RunAsync(steps, sender, CancellationToken.None);

        Assert.Equal(2, sender.Batches.Count);
        Assert.Equal(new[] { OutputStep.KeyDown(0x41), OutputStep.KeyUp(0x41) }, sender.Batches[0]);
        Assert.Equal(new[] { OutputStep.KeyDown(0x42), OutputStep.KeyUp(0x42) }, sender.Batches[1]);
    }

    [Fact]
    public async Task Cancelled_ReleasesHeldKeys()
    {
        using var cts = new CancellationTokenSource();
        var sender = new RecordingSender { OnSend = cts.Cancel }; // cancel right after the first batch
        var steps = Macro.Parse("down Ctrl\nwait 10000\nup Ctrl").Steps;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StepRunner.RunAsync(steps, sender, cts.Token));

        Assert.Equal(new[] { OutputStep.KeyDown(0x11) }, sender.Batches[0]);
        Assert.Equal(new[] { OutputStep.KeyUp(0x11) }, sender.Batches[^1]);
    }
}
