using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse.Input;

namespace PcWorkbench.App.Mouse;

/// <summary>Backs the Buttons tab. Saving validates, stores, and makes the mappings live.</summary>
public sealed class ButtonsViewModel : INotifyPropertyChanged
{
    private readonly MappingStore _store;
    private readonly RemapEngine _engine;
    private bool _enabled;
    private string _status = "";

    public ButtonsViewModel(MappingStore store, RemapEngine engine)
    {
        _store = store;
        _engine = engine;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ButtonMappingRow> Rows { get; } = [];

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Loads the saved mappings into the editor and makes them live.</summary>
    public void Load()
    {
        var mappings = _store.Load();
        Enabled = mappings.Enabled;
        Rows.Clear();
        foreach (var button in MouseButtons.Remappable)
            Rows.Add(new ButtonMappingRow(button, mappings.For(button)));
        _engine.Update(mappings);
        Status = mappings.Enabled ? "Remapping is on." : "Remapping is off.";
    }

    public void Save()
    {
        var mappings = new MappingSet
        {
            Enabled = Enabled,
            Buttons = Rows.ToDictionary(r => r.Button, r => r.ToAction()),
        };
        if (!mappings.Enabled)
            _engine.Update(new MappingSet()); // switching off always works, even if a row is invalid
        _engine.Update(mappings); // throws with a readable message if anything is invalid
        _store.Save(mappings);
        Status = Enabled ? "Saved. Remapping is on." : "Saved. Remapping is off.";
    }

    /// <summary>Turns remapping on or off using the saved mappings (not unsaved edits). Used by the tray.</summary>
    public void SetEnabled(bool enabled)
    {
        var mappings = _store.Load() with { Enabled = enabled };
        if (!enabled)
            _engine.Update(new MappingSet()); // switching off always works
        _engine.Update(mappings);
        _store.Save(mappings);
        Enabled = enabled;
        Status = enabled ? "Remapping is on." : "Remapping is off.";
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
