using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse.Input;

namespace PcWorkbench.App.Mouse;

/// <summary>One editable line on the Buttons tab.</summary>
public sealed class ButtonMappingRow : INotifyPropertyChanged
{
    private ActionKind _kind;
    private string _value;

    public ButtonMappingRow(MouseButton button, ButtonAction action)
    {
        Button = button;
        _kind = action.Kind;
        _value = action.Value;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static IReadOnlyList<ActionKind> AllKinds { get; } = Enum.GetValues<ActionKind>();

    public MouseButton Button { get; }

    public ActionKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value)
                return;
            _kind = value;
            Notify();
            Notify(nameof(NeedsValue));
            Notify(nameof(Hint));
        }
    }

    public string Value
    {
        get => _value;
        set
        {
            if (_value == value)
                return;
            _value = value;
            Notify();
        }
    }

    public bool NeedsValue => Kind is ActionKind.Keys or ActionKind.Click or ActionKind.Text or ActionKind.Macro;

    public string Hint => Kind switch
    {
        ActionKind.Keys => "Key combo, e.g. Ctrl+Shift+T",
        ActionKind.Click => "Left, Right, Middle, Back or Forward",
        ActionKind.Text => "Text to type",
        ActionKind.Macro => "Name of a macro from the Macros tab",
        _ => "",
    };

    public ButtonAction ToAction() => new(Kind, NeedsValue ? Value.Trim() : "");

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
