namespace PcWorkbench.Mouse.Input;

/// <summary>Plays steps that include waits, without blocking the caller.</summary>
public static class StepRunner
{
    /// <summary>
    /// Sends the steps in order, waiting where the steps say to. If cancelled, or if sending fails,
    /// every key this run pressed is released so nothing is left stuck down.
    /// </summary>
    public static async Task RunAsync(IReadOnlyList<OutputStep> steps, IInputSender sender, CancellationToken cancellationToken)
    {
        var held = new List<ushort>();
        var batch = new List<OutputStep>();
        try
        {
            foreach (var step in steps)
            {
                if (step.Kind == StepKind.Delay)
                {
                    Flush(batch, held, sender);
                    await Task.Delay(step.DelayMs, cancellationToken);
                }
                else
                {
                    batch.Add(step);
                }
            }
            Flush(batch, held, sender);
        }
        finally
        {
            if (held.Count > 0)
                sender.Send(held.AsEnumerable().Reverse().Select(OutputStep.KeyUp).ToList());
        }
    }

    private static void Flush(List<OutputStep> batch, List<ushort> held, IInputSender sender)
    {
        if (batch.Count == 0)
            return;
        sender.Send(batch.ToList());
        foreach (var step in batch)
        {
            if (step.Kind == StepKind.KeyDown)
                held.Add(step.Key);
            else if (step.Kind == StepKind.KeyUp)
                held.Remove(step.Key);
        }
        batch.Clear();
    }
}
