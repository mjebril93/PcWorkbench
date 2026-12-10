using System.Text.Json.Serialization;

namespace PcWorkbench.Mouse.Input;

[JsonConverter(typeof(JsonStringEnumConverter<ActionKind>))]
public enum ActionKind
{
    /// <summary>The button does what it normally does.</summary>
    Default,
    /// <summary>The button does nothing.</summary>
    Disabled,
    /// <summary>Press a key combo, e.g. "Ctrl+Shift+T" or "PlayPause". Held while the button is held.</summary>
    Keys,
    /// <summary>Act as another mouse button. Value is a <see cref="MouseButton"/> name.</summary>
    Click,
    /// <summary>Type the text in Value.</summary>
    Text,
    /// <summary>Play the macro named in Value.</summary>
    Macro,
}

/// <summary>What one mouse button does. <see cref="Value"/> depends on <see cref="Kind"/>.</summary>
public sealed record ButtonAction(ActionKind Kind, string Value = "")
{
    public static ButtonAction Default { get; } = new(ActionKind.Default);

    /// <summary>Returns the problem with this action, or null when valid.</summary>
    public string? Validate() => Kind switch
    {
        ActionKind.Default or ActionKind.Disabled => null,
        ActionKind.Keys => KeyCombo.TryParse(Value, out _, out var error) ? null : error,
        ActionKind.Click => Enum.TryParse<MouseButton>(Value, ignoreCase: true, out var b) && Enum.IsDefined(b)
            ? null
            : $"'{Value}' is not a mouse button. Use one of: {string.Join(", ", Enum.GetNames<MouseButton>())}.",
        ActionKind.Text => string.IsNullOrEmpty(Value) ? "Text to type is empty." : null,
        ActionKind.Macro => string.IsNullOrWhiteSpace(Value) ? "Macro name is empty." : null,
        _ => $"Unknown action '{Kind}'.",
    };
}
