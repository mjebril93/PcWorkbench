namespace PcWorkbench.Mouse.Input;

/// <summary>
/// Turns key events into macro steps, with the waits between them. Pure logic; the keyboard hook feeds it.
/// Keys are kept in memory only, and only between <see cref="Start"/> and <see cref="Stop"/>.
/// </summary>
public sealed class MacroRecorder
{
    /// <summary>Shorter gaps are dropped.</summary>
    public const int MinWaitMs = 10;
    /// <summary>Longer gaps are shortened to this.</summary>
    public const int MaxRecordedWaitMs = 5000;

    private readonly List<OutputStep> _steps = [];
    private readonly List<ushort> _held = [];
    private uint? _lastTime;

    public bool IsRecording { get; private set; }

    public void Start()
    {
        _steps.Clear();
        _held.Clear();
        _lastTime = null;
        IsRecording = true;
    }

    /// <param name="timeMs">Event time in milliseconds, as Windows reports it (wraps around).</param>
    public void OnKey(ushort vk, bool isDown, uint timeMs)
    {
        if (!IsRecording)
            return;
        if (isDown && _held.Contains(vk))
            return; // auto-repeat while held
        if (!isDown && !_held.Contains(vk))
            return; // released a key that was down before recording started

        if (_lastTime is { } last)
        {
            var gap = unchecked(timeMs - last);
            if (gap >= MinWaitMs)
                _steps.Add(OutputStep.Wait((int)Math.Min(gap, MaxRecordedWaitMs)));
        }
        _lastTime = timeMs;

        if (isDown)
        {
            _held.Add(vk);
            _steps.Add(OutputStep.KeyDown(vk));
        }
        else
        {
            _held.Remove(vk);
            _steps.Add(OutputStep.KeyUp(vk));
        }
    }

    /// <summary>Stops recording and returns the steps. Keys still held are released at the end.</summary>
    public IReadOnlyList<OutputStep> Stop()
    {
        IsRecording = false;
        for (var i = _held.Count - 1; i >= 0; i--)
            _steps.Add(OutputStep.KeyUp(_held[i]));
        _held.Clear();
        var result = _steps.ToList();
        _steps.Clear();
        return result;
    }
}
