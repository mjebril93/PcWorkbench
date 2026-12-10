using System.Text.Json.Serialization;

namespace PcWorkbench.Mouse.Input;

[JsonConverter(typeof(JsonStringEnumConverter<MouseButton>))]
public enum MouseButton
{
    Left,
    Right,
    Middle,
    /// <summary>Side button XButton1.</summary>
    Back,
    /// <summary>Side button XButton2.</summary>
    Forward,
}

public static class MouseButtons
{
    /// <summary>Buttons that can be remapped. Left and right stay untouched so the mouse can't be locked out.</summary>
    public static IReadOnlyList<MouseButton> Remappable { get; } = [MouseButton.Middle, MouseButton.Back, MouseButton.Forward];
}
