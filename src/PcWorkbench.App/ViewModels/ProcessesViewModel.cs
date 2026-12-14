using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Processes;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class ProcessItem : ObservableObject
{
    public ProcessItem(ProcessSample sample, string? path, string? description, bool critical)
    {
        CanEnd = !critical && sample.Pid != Environment.ProcessId;
        Sample = sample;
        Path = path;
        ExeName = sample.Name;
        Name = string.IsNullOrWhiteSpace(description) ? sample.Name : description;
        Subtitle = $"{ExeName}  ·  PID {sample.Pid}" + (sample.SessionId == 0 ? "  ·  Windows / service" : "");
    }

    public ProcessSample Sample { get; set; }
    public string Name { get; }
    public string ExeName { get; }
    public string Subtitle { get; }
    public string? Path { get; }
    public int Pid => Sample.Pid;
    public bool CanEnd { get; }
    public string EndTooltip => CanEnd ? "End this process" : "Critical Windows process: can't be ended safely";

    [ObservableProperty] private double _cpu;
    [ObservableProperty] private long _memory;
    [ObservableProperty] private ImageSource? _icon;

    /// <summary>Matches the search. The list re-filters live on this, so typing only adds or removes the rows that changed.</summary>
    [ObservableProperty] private bool _shown = true;

    public string CpuText => Cpu < 0.05 ? "0%" : Cpu < 10 ? $"{Cpu:0.0}%" : $"{Cpu:0}%";
    public string MemoryText => ByteSize.Format(Memory);
    partial void OnCpuChanged(double value) => OnPropertyChanged(nameof(CpuText));
    partial void OnMemoryChanged(long value) => OnPropertyChanged(nameof(MemoryText));
}

public partial class ProcessesViewModel : ObservableObject
{
    private readonly ProcessService _service;
    private readonly CpuUsageTracker _cpu = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<(int, long), ProcessItem> _byKey = [];
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private bool _busy;

    public ObservableCollection<ProcessItem> Items { get; } = [];
    public ICollectionView View { get; }
    public string[] SortOptions { get; } = ["CPU", "Memory", "Name"];

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _sortBy = "CPU";
    [ObservableProperty] private string _summary = "Loading…";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    public ProcessesViewModel(IProcessService service)
    {
        _service = (ProcessService)service;
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(Items);
        view.Filter = o => o is ProcessItem { Shown: true };
        view.IsLiveFiltering = true;
        view.LiveFilteringProperties.Add(nameof(ProcessItem.Shown));
        view.IsLiveSorting = true;
        view.LiveSortingProperties.Add(nameof(ProcessItem.Cpu));
        view.LiveSortingProperties.Add(nameof(ProcessItem.Memory));
        View = view;
        ApplySort();
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    partial void OnSearchChanged(string value)
    {
        foreach (var item in Items) item.Shown = Matches(item);
    }

    private bool Matches(ProcessItem p) => string.IsNullOrWhiteSpace(Search)
        || p.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || p.ExeName.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || p.Pid.ToString() == Search.Trim();
    partial void OnSortByChanged(string value) => ApplySort();

    private void ApplySort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            switch (SortBy)
            {
                case "Memory": View.SortDescriptions.Add(new(nameof(ProcessItem.Memory), ListSortDirection.Descending)); break;
                case "Name": View.SortDescriptions.Add(new(nameof(ProcessItem.Name), ListSortDirection.Ascending)); break;
                default:
                    View.SortDescriptions.Add(new(nameof(ProcessItem.Cpu), ListSortDirection.Descending));
                    View.SortDescriptions.Add(new(nameof(ProcessItem.Memory), ListSortDirection.Descending));
                    break;
            }
        }
    }

    public async Task ActivateAsync()
    {
        await RefreshAsync();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    private sealed record Batch(IReadOnlyList<ProcessSample> Samples, Dictionary<(int, long), double> Cpu,
        Dictionary<(int, long), (string? Path, string? Description, bool Critical)> NewInfo);

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var known = _byKey.Keys.ToHashSet();
            var batch = await Task.Run(() =>
            {
                var samples = _service.Sample().Where(s => s.Pid != 0).ToList(); // skip "System Idle Process"
                var cpu = _cpu.Update(samples, DateTime.UtcNow.ToFileTimeUtc(), Environment.ProcessorCount);
                var info = new Dictionary<(int, long), (string?, string?, bool)>();
                foreach (var s in samples.Where(s => !known.Contains(s.Key)))
                {
                    string? path = _service.GetImagePathCached(s);
                    info[s.Key] = (path, Describe(path), _service.IsCritical(s.Pid, s.Name));
                }
                return new Batch(samples, cpu, info);
            });
            Apply(batch);
        }
        finally
        {
            _busy = false;
        }
    }

    private string? Describe(string? path)
    {
        if (path is null) return null;
        lock (_descriptions)
        {
            if (_descriptions.TryGetValue(path, out var d)) return d;
        }
        string? desc = null;
        try { desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        lock (_descriptions) _descriptions[path] = desc;
        return desc;
    }

    private void Apply(Batch batch)
    {
        var alive = new HashSet<(int, long)>();
        var added = new List<ProcessItem>();
        foreach (var s in batch.Samples)
        {
            alive.Add(s.Key);
            if (!_byKey.TryGetValue(s.Key, out var item))
            {
                var (path, desc, critical) = batch.NewInfo.TryGetValue(s.Key, out var i) ? i : (null, null, false);
                item = new ProcessItem(s, path, desc, critical);
                item.Shown = Matches(item);
                _byKey[s.Key] = item;
                Items.Add(item);
                added.Add(item);
            }
            item.Sample = s;
            item.Cpu = batch.Cpu.GetValueOrDefault(s.Key);
            item.Memory = s.PrivateWorkingSet;
        }
        foreach (var gone in _byKey.Keys.Where(k => !alive.Contains(k)).ToList())
        {
            Items.Remove(_byKey[gone]);
            _byKey.Remove(gone);
        }

        double totalCpu = Math.Min(100, batch.Cpu.Values.Sum());
        long totalMem = batch.Samples.Sum(s => s.PrivateWorkingSet);
        Summary = $"{batch.Samples.Count} processes  ·  CPU {totalCpu:0}%  ·  {ByteSize.Format(totalMem)} memory in use by processes";

        foreach (var item in added) item.Icon = FileIcons.Get(item.Path);
    }

    [RelayCommand]
    private async Task EndAsync(ProcessItem item)
    {
        var s = item.Sample;
        if (_service.IsCritical(s.Pid, s.Name) || s.Pid == Environment.ProcessId)
        {
            var refusal = _service.End(s, false);
            Show(InfoBarSeverity.Warning, $"Can't end {item.Name}", refusal.Message);
            return;
        }

        string warning = s.SessionId == 0
            ? "This is a Windows background process or service. Ending it can make parts of Windows stop working until you restart."
            : "Anything unsaved in it will be lost.";
        var children = Items.Count(i => i.Sample.ParentPid == s.Pid);
        var dialog = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"End {item.Name}?",
            Content = $"{item.ExeName} (PID {s.Pid}). {warning}" +
                      (children > 0 ? $"\n\n\"End process tree\" also ends the {children} process{(children == 1 ? "" : "es")} it started." : ""),
            PrimaryButtonText = "End task",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            SecondaryButtonText = children > 0 ? "End process tree" : "",
            IsSecondaryButtonEnabled = children > 0,
            CloseButtonText = "Cancel",
        };
        var choice = await dialog.ShowDialogAsync();
        if (choice == Wpf.Ui.Controls.MessageBoxResult.None) return;

        var outcome = await Task.Run(() => _service.End(s, tree: choice == Wpf.Ui.Controls.MessageBoxResult.Secondary));
        Show(outcome.Result == EndResult.Ended ? InfoBarSeverity.Success
            : outcome.Result == EndResult.NotRunning ? InfoBarSeverity.Informational : InfoBarSeverity.Error,
            outcome.Result == EndResult.Ended ? $"Ended {item.Name}" : $"Couldn't end {item.Name}", outcome.Message);
        await RefreshAsync();
    }

    [RelayCommand]
    private static void OpenLocation(ProcessItem item)
    {
        if (item.Path is { } p && File.Exists(p))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p}\"") { UseShellExecute = true });
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
