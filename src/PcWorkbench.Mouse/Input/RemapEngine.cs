namespace PcWorkbench.Mouse.Input;

/// <summary>What to do with one button event.</summary>
public sealed record RemapResult(bool Suppress, IReadOnlyList<OutputStep> Steps)
{
    public static RemapResult PassThrough { get; } = new(false, []);
}

/// <summary>
/// Decides what each physical button press does. Pure logic with no Windows calls, so it can be tested.
/// Not thread-safe: call it from one thread (the hook thread).
/// </summary>
public sealed class RemapEngine
{
    // For each button whose press we replaced: the steps to run on release.
    // Remembered at press time, so changing mappings mid-press can't leave keys stuck down.
    private readonly Dictionary<MouseButton, IReadOnlyList<OutputStep>> _held = [];
    private MappingSet _mappings = new();
    private IReadOnlyDictionary<string, Macro> _macros = new Dictionary<string, Macro>();

    /// <summary>Replaces the mappings. Throws if they are invalid or name a macro that doesn't exist.</summary>
    public void Update(MappingSet mappings)
    {
        var errors = mappings.Validate().ToList();
        foreach (var (button, action) in mappings.Buttons)
        {
            if (action.Kind == ActionKind.Macro && action.Validate() is null && !_macros.ContainsKey(action.Value))
                errors.Add($"{button}: there is no macro called '{action.Value}'.");
        }
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors), nameof(mappings));
        _mappings = mappings;
    }

    /// <summary>
    /// Replaces the available macros (looked up by name, ignoring case). A button whose macro has been
    /// deleted goes back to its normal behaviour.
    /// </summary>
    public void SetMacros(IReadOnlyDictionary<string, Macro> macros)
    {
        _macros = new Dictionary<string, Macro>(macros, StringComparer.OrdinalIgnoreCase);
    }

    public RemapResult Handle(MouseButton button, bool isDown) =>
        isDown ? Press(button) : Release(button);

    private RemapResult Press(MouseButton button)
    {
        if (!_mappings.Enabled || !MouseButtons.Remappable.Contains(button))
            return RemapResult.PassThrough;

        var action = _mappings.For(button);
        IReadOnlyList<OutputStep> down, up;
        switch (action.Kind)
        {
            case ActionKind.Disabled:
                down = [];
                up = [];
                break;
            case ActionKind.Keys:
                var keys = KeyCombo.Parse(action.Value);
                down = keys.Select(OutputStep.KeyDown).ToList();
                up = keys.Reverse().Select(OutputStep.KeyUp).ToList();
                break;
            case ActionKind.Click:
                var target = Enum.Parse<MouseButton>(action.Value, ignoreCase: true);
                down = [OutputStep.MouseDown(target)];
                up = [OutputStep.MouseUp(target)];
                break;
            case ActionKind.Text:
                down = [OutputStep.Type(action.Value)];
                up = [];
                break;
            case ActionKind.Macro:
                if (!_macros.TryGetValue(action.Value, out var macro))
                    return RemapResult.PassThrough;
                down = macro.Steps; // played once per press; the release does nothing
                up = [];
                break;
            default:
                return RemapResult.PassThrough;
        }

        _held[button] = up;
        return new RemapResult(true, down);
    }

    private RemapResult Release(MouseButton button) =>
        _held.Remove(button, out var up) ? new RemapResult(true, up) : RemapResult.PassThrough;
}
