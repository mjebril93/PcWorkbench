namespace PcWorkbench.Mouse.Input;

/// <summary>The button mappings and the master on/off switch.</summary>
public sealed record MappingSet
{
    public bool Enabled { get; init; }

    public Dictionary<MouseButton, ButtonAction> Buttons { get; init; } = [];

    public ButtonAction For(MouseButton button) =>
        Buttons.TryGetValue(button, out var action) ? action : ButtonAction.Default;

    /// <summary>Returns the problems with these mappings; empty when valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        foreach (var (button, action) in Buttons)
        {
            if (!MouseButtons.Remappable.Contains(button) && action.Kind != ActionKind.Default)
                errors.Add($"{button} can't be remapped.");
            else if (action.Validate() is { } error)
                errors.Add($"{button}: {error}");
        }
        return errors;
    }
}
