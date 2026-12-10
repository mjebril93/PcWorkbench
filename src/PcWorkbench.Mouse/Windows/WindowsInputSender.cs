using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PcWorkbench.Mouse.Input;
using static PcWorkbench.Mouse.Windows.InputNativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>Sends keyboard and mouse input with SendInput.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsInputSender : IInputSender
{
    private const ushort VK_RETURN = 0x0D;

    // Keys that need the "extended" flag, or Windows may treat them as numpad keys.
    private static readonly HashSet<ushort> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, // PageUp/Down, End, Home, arrows
        0x2C, 0x2D, 0x2E, // PrintScreen, Insert, Delete
        0x5B, 0x5C, 0x5D, // Win, RWin, Apps
        0xA3, 0xA5, // RCtrl, RAlt
    ];

    public void Send(IReadOnlyList<OutputStep> steps)
    {
        var inputs = steps.SelectMany(s => ToInputs(s)).ToArray();
        if (inputs.Length == 0)
            return;
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows blocked some of the input (is the target app running as admin?).");
    }

    private static IEnumerable<INPUT> ToInputs(OutputStep step) => step.Kind switch
    {
        StepKind.KeyDown => [Key(step.Key, up: false)],
        StepKind.KeyUp => [Key(step.Key, up: true)],
        StepKind.MouseDown => [Mouse(step.Button, up: false)],
        StepKind.MouseUp => [Mouse(step.Button, up: true)],
        StepKind.Text => TextInputs(step.Text),
        _ => [],
    };

    private static IEnumerable<INPUT> TextInputs(string text)
    {
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            if (c == '\n')
            {
                yield return Key(VK_RETURN, up: false);
                yield return Key(VK_RETURN, up: true);
                continue;
            }
            yield return Unicode(c, up: false);
            yield return Unicode(c, up: true);
        }
    }

    private static INPUT Key(ushort vk, bool up) => new()
    {
        Type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            Keyboard = new KEYBDINPUT
            {
                Vk = vk,
                Flags = (up ? KEYEVENTF_KEYUP : 0) | (ExtendedKeys.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0),
            },
        },
    };

    private static INPUT Unicode(char c, bool up) => new()
    {
        Type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            Keyboard = new KEYBDINPUT { Scan = c, Flags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) },
        },
    };

    private static INPUT Mouse(MouseButton button, bool up)
    {
        var (flags, data) = button switch
        {
            MouseButton.Left => (up ? MOUSEEVENTF_LEFTUP : MOUSEEVENTF_LEFTDOWN, 0u),
            MouseButton.Right => (up ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_RIGHTDOWN, 0u),
            MouseButton.Middle => (up ? MOUSEEVENTF_MIDDLEUP : MOUSEEVENTF_MIDDLEDOWN, 0u),
            MouseButton.Back => (up ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN, (uint)XBUTTON1),
            MouseButton.Forward => (up ? MOUSEEVENTF_XUP : MOUSEEVENTF_XDOWN, (uint)XBUTTON2),
            _ => throw new ArgumentOutOfRangeException(nameof(button)),
        };
        return new INPUT
        {
            Type = INPUT_MOUSE,
            U = new InputUnion { Mouse = new MOUSEINPUT { Flags = flags, MouseData = data } },
        };
    }
}
