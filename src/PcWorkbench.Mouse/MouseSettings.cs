namespace PcWorkbench.Mouse;

/// <summary>Windows-level mouse settings that work with any mouse.</summary>
public sealed record MouseSettings
{
    /// <summary>Value of <see cref="ScrollLines"/> meaning "scroll one screen at a time".</summary>
    public const int ScrollOneScreen = -1;

    public const int MinPointerSpeed = 1;
    public const int MaxPointerSpeed = 20;
    public const int MaxScrollLines = 100;
    public const int MinDoubleClickTimeMs = 200;
    public const int MaxDoubleClickTimeMs = 900;

    /// <summary>Pointer speed, 1 (slowest) to 20 (fastest). Windows default is 10.</summary>
    public int PointerSpeed { get; init; } = 10;

    /// <summary>"Enhance pointer precision" (mouse acceleration).</summary>
    public bool EnhancePointerPrecision { get; init; } = true;

    /// <summary>Lines per wheel notch (1-100), or <see cref="ScrollOneScreen"/>.</summary>
    public int ScrollLines { get; init; } = 3;

    /// <summary>Swap primary and secondary buttons (left-handed mode).</summary>
    public bool SwapButtons { get; init; }

    /// <summary>Maximum time between clicks of a double-click, in milliseconds.</summary>
    public int DoubleClickTimeMs { get; init; } = 500;

    /// <summary>Returns the problems with these settings; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (PointerSpeed is < MinPointerSpeed or > MaxPointerSpeed)
            errors.Add($"Pointer speed must be {MinPointerSpeed}-{MaxPointerSpeed}.");
        if (ScrollLines != ScrollOneScreen && ScrollLines is < 1 or > MaxScrollLines)
            errors.Add($"Scroll lines must be 1-{MaxScrollLines}, or one screen at a time.");
        if (DoubleClickTimeMs is < MinDoubleClickTimeMs or > MaxDoubleClickTimeMs)
            errors.Add($"Double-click time must be {MinDoubleClickTimeMs}-{MaxDoubleClickTimeMs} ms.");
        return errors;
    }
}
