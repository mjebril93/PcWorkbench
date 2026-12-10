using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse;

namespace PcWorkbench.App.Mouse;

/// <summary>One editable "app → profile" rule on the Profiles tab.</summary>
public sealed class AppRuleRow : INotifyPropertyChanged
{
    private string _app;
    private string _profile;

    public AppRuleRow(string app = "", string profile = "")
    {
        _app = app;
        _profile = profile;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string App { get => _app; set => Set(ref _app, value); }
    public string Profile { get => _profile; set => Set(ref _profile, value); }

    public AppRule ToRule() => new(App.Trim(), Profile.Trim());

    private void Set(ref string field, string value, [CallerMemberName] string? name = null)
    {
        if (field == value)
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
