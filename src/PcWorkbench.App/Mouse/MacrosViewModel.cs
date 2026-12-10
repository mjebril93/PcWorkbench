using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse.Input;

namespace PcWorkbench.App.Mouse;

/// <summary>Backs the Macros tab: record, edit, save and delete macro scripts.</summary>
public sealed class MacrosViewModel : INotifyPropertyChanged
{
    private readonly MacroStore _store;
    private readonly MacroRecorder _recorder = new();
    private string _name = "";
    private string _script = "";
    private string _status = "";

    public MacrosViewModel(MacroStore store)
    {
        _store = store;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a macro is saved or deleted, so button mappings can pick up the change.</summary>
    public event Action? MacrosChanged;

    public ObservableCollection<string> Names { get; } = [];

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Script { get => _script; set => Set(ref _script, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool IsRecording => _recorder.IsRecording;
    public string RecordButtonText => IsRecording ? "Stop recording" : "Record";

    public void Refresh()
    {
        Names.Clear();
        foreach (var name in _store.List())
            Names.Add(name);
    }

    public void StartRecording()
    {
        _recorder.Start();
        Script = "";
        Status = "Recording keys... Press Stop recording when done.";
        NotifyRecording();
    }

    public void OnKey(ushort vk, bool isDown, uint timeMs) => _recorder.OnKey(vk, isDown, timeMs);

    public void StopRecording()
    {
        var steps = _recorder.Stop();
        Script = Macro.Format(steps);
        Status = steps.Count == 0 ? "Nothing was recorded." : "Recorded. Edit if you like, give it a name, then Save.";
        NotifyRecording();
    }

    public void Load()
    {
        Script = _store.LoadScript(Name);
        Status = $"Loaded macro '{Name}'.";
    }

    public void Save()
    {
        _store.Save(Name, Script); // throws with the line number if the script is invalid
        Refresh();
        Status = $"Saved macro '{Name}'. Pick it as a button's Macro action on the Buttons tab.";
        MacrosChanged?.Invoke();
    }

    public void Delete()
    {
        var name = Name;
        _store.Delete(name);
        Refresh();
        Name = "";
        Script = "";
        Status = $"Deleted macro '{name}'.";
        MacrosChanged?.Invoke();
    }

    private void NotifyRecording()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRecording)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RecordButtonText)));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
