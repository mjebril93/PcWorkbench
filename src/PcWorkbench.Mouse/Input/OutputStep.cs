namespace PcWorkbench.Mouse.Input;

public enum StepKind { KeyDown, KeyUp, MouseDown, MouseUp, Text, Delay }

/// <summary>One piece of input to send. <see cref="Key"/> is a virtual-key code.</summary>
public sealed record OutputStep(StepKind Kind, ushort Key = 0, MouseButton Button = MouseButton.Left, string Text = "", int DelayMs = 0)
{
    public static OutputStep KeyDown(ushort vk) => new(StepKind.KeyDown, Key: vk);
    public static OutputStep KeyUp(ushort vk) => new(StepKind.KeyUp, Key: vk);
    public static OutputStep MouseDown(MouseButton b) => new(StepKind.MouseDown, Button: b);
    public static OutputStep MouseUp(MouseButton b) => new(StepKind.MouseUp, Button: b);
    public static OutputStep Type(string text) => new(StepKind.Text, Text: text);
    public static OutputStep Wait(int ms) => new(StepKind.Delay, DelayMs: ms);
}

/// <summary>Sends input to Windows. <see cref="StepKind.Delay"/> steps are ignored; see <see cref="StepRunner"/>.</summary>
public interface IInputSender
{
    void Send(IReadOnlyList<OutputStep> steps);
}
