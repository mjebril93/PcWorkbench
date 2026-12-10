using System.Text;

namespace PcWorkbench.Mouse.Input;

/// <summary>
/// A sequence of key presses, waits and typed text. Stored as a small text script, one step per line:
/// <code>
/// down Ctrl
/// press C
/// wait 50
/// up Ctrl
/// type hello
/// </code>
/// Blank lines and lines starting with # are ignored.
/// </summary>
public sealed record Macro(IReadOnlyList<OutputStep> Steps)
{
    public const int MaxSteps = 1000;
    public const int MaxWaitMs = 60_000;

    public static bool TryParse(string script, out Macro? macro, out string? error)
    {
        macro = null;
        error = null;
        var steps = new List<OutputStep>();
        var lines = script.Replace("\r\n", "\n").Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var space = line.IndexOf(' ');
            var command = (space < 0 ? line : line[..space]).ToLowerInvariant();
            var arg = space < 0 ? "" : line[(space + 1)..];
            var lineError = command switch
            {
                "down" or "up" or "press" => AddKey(steps, command, arg),
                "wait" => AddWait(steps, arg),
                "type" => AddText(steps, arg),
                _ => $"Unknown command '{command}'. Use down, up, press, wait or type.",
            };
            if (lineError is not null)
            {
                error = $"Line {i + 1}: {lineError}";
                return false;
            }
        }

        if (steps.Count == 0)
        {
            error = "The macro has no steps.";
            return false;
        }
        if (steps.Count > MaxSteps)
        {
            error = $"The macro has more than {MaxSteps} steps.";
            return false;
        }
        if (CheckBalanced(steps) is { } balanceError)
        {
            error = balanceError;
            return false;
        }

        macro = new Macro(steps);
        return true;
    }

    public static Macro Parse(string script) =>
        TryParse(script, out var macro, out var error) ? macro! : throw new FormatException(error);

    /// <summary>Writes steps as a script. A key pressed and released with nothing between becomes "press".</summary>
    public static string Format(IReadOnlyList<OutputStep> steps)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            switch (step.Kind)
            {
                case StepKind.KeyDown when i + 1 < steps.Count && steps[i + 1] == OutputStep.KeyUp(step.Key):
                    sb.Append("press ").AppendLine(KeyCombo.NameOf(step.Key));
                    i++;
                    break;
                case StepKind.KeyDown:
                    sb.Append("down ").AppendLine(KeyCombo.NameOf(step.Key));
                    break;
                case StepKind.KeyUp:
                    sb.Append("up ").AppendLine(KeyCombo.NameOf(step.Key));
                    break;
                case StepKind.Delay:
                    sb.Append("wait ").AppendLine(step.DelayMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case StepKind.Text:
                    sb.Append("type ").AppendLine(step.Text);
                    break;
                default:
                    throw new NotSupportedException($"Macros can't contain {step.Kind} steps.");
            }
        }
        return sb.ToString();
    }

    private static string? AddKey(List<OutputStep> steps, string command, string arg)
    {
        if (!KeyCombo.TryParseKey(arg, out var vk))
            return arg.Trim().Length == 0 ? $"'{command}' needs a key." : $"Unknown key '{arg.Trim()}'.";
        if (command != "up")
            steps.Add(OutputStep.KeyDown(vk));
        if (command != "down")
            steps.Add(OutputStep.KeyUp(vk));
        return null;
    }

    private static string? AddWait(List<OutputStep> steps, string arg)
    {
        if (!int.TryParse(arg.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms)
            || ms is < 1 or > MaxWaitMs)
            return $"'wait' needs milliseconds from 1 to {MaxWaitMs}.";
        steps.Add(OutputStep.Wait(ms));
        return null;
    }

    private static string? AddText(List<OutputStep> steps, string text)
    {
        if (text.Length == 0)
            return "'type' needs some text.";
        steps.Add(OutputStep.Type(text));
        return null;
    }

    // Every key pressed must be released, and only pressed keys released, so a macro can't leave keys stuck.
    private static string? CheckBalanced(List<OutputStep> steps)
    {
        var down = new HashSet<ushort>();
        foreach (var step in steps)
        {
            if (step.Kind == StepKind.KeyDown && !down.Add(step.Key))
                return $"'{KeyCombo.NameOf(step.Key)}' is pressed twice without being released.";
            if (step.Kind == StepKind.KeyUp && !down.Remove(step.Key))
                return $"'{KeyCombo.NameOf(step.Key)}' is released without being pressed.";
        }
        return down.Count == 0 ? null : $"'{KeyCombo.NameOf(down.First())}' is pressed but never released. Add 'up {KeyCombo.NameOf(down.First())}'.";
    }
}
