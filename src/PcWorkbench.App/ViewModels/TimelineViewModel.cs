using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.ViewModels;

public sealed class DayChip(DateTime day)
{
    public DateTime Day { get; } = day;
    public string Label => Day == DateTime.Today ? "Today" : Day == DateTime.Today.AddDays(-1) ? "Yesterday" : Day.ToString("ddd d MMM");
}

public sealed class ProgramLine(TopProcess p)
{
    public string Name { get; } = TimelineAnalysis.Friendly(p.Name);
    public string Exe { get; } = p.Name;
    public string Cpu { get; } = p.Cpu >= 0.5 ? $"{p.Cpu:0.#}% CPU" : "";
    public string Memory { get; } = ByteSize.Format((long)(p.MemMb * 1048576));
    public double Bar { get; } = Math.Clamp(p.Cpu, 0, 100);
}

public sealed class MomentItem(BusyMoment m)
{
    public BusyMoment Moment { get; } = m;
    public string When { get; } = $"{m.Start:HH:mm}–{m.End:HH:mm}  ·  {(int)Math.Round(m.Duration.TotalMinutes)} min";
    public string Reason { get; } = m.Reason;
    public string Peaks { get; } = string.Join("  ·  ", new[]
    {
        $"CPU up to {m.PeakCpuLoad:0}%",
        m.PeakCpuTemp is { } t ? $"{t:0} °C" : null,
        m.PeakGpuLoad is >= 50 ? $"GPU up to {m.PeakGpuLoad:0}%" : null,
    }.Where(s => s is not null));
    public string Culprits { get; } = m.Culprits.Count == 0
        ? "No single program stood out"
        : string.Join(",  ", m.Culprits.Select(c => $"{TimelineAnalysis.Friendly(c.Name)} {c.Cpu:0}%"));
}

public partial class TimelineViewModel : ObservableObject
{
    private readonly TimelineStore _store;
    private readonly ISettingsStore _settings;
    private List<TimelineSample> _samples = [];
    private bool _loading;

    public TimelineViewModel(TimelineStore store, TimelineRecorder recorder, ISettingsStore settings)
    {
        _store = store;
        _settings = settings;
        _loading = true;
        Enabled = settings.Current.TimelineEnabled;
        _loading = false;
        recorder.Recorded += (_, s) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => OnRecorded(s));
    }

    public ObservableCollection<DayChip> Days { get; } = [];
    public ObservableCollection<MomentItem> Moments { get; } = [];
    public ObservableCollection<ProgramLine> SelectedPrograms { get; } = [];

    [ObservableProperty] private DayChip? _selectedDay;
    [ObservableProperty] private IReadOnlyList<TimelineSample>? _samplesView;
    [ObservableProperty] private IReadOnlyList<BusyMoment>? _momentsView;
    [ObservableProperty] private int _version;
    [ObservableProperty] private DateTime _chartDay = DateTime.Today;
    [ObservableProperty] private DateTime? _selectedTime;
    [ObservableProperty] private string _daySummary = "";
    [ObservableProperty] private string _selectedTitle = "";
    [ObservableProperty] private string _selectedStats = "";
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _hasMoments;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _storageText = "";

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading) _settings.Update(s => s.TimelineEnabled = value);
    }

    public void Activate(DateTime? focus = null)
    {
        LoadDays();
        var target = focus?.Date ?? SelectedDay?.Day ?? DateTime.Today;
        SelectedDay = Days.FirstOrDefault(d => d.Day == target) ?? Days.FirstOrDefault();
        if (focus is not null) SelectedTime = focus;
    }

    private void LoadDays()
    {
        var days = _store.Days().ToList();
        if (!days.Contains(DateTime.Today)) days.Insert(0, DateTime.Today);
        var keep = SelectedDay?.Day;
        Days.Clear();
        foreach (var d in days.OrderByDescending(d => d)) Days.Add(new DayChip(d));
        if (keep is not null) _selectedDay = Days.FirstOrDefault(d => d.Day == keep);
        StorageText = $"History uses {ByteSize.Format(_store.SizeBytes())} and keeps the last {TimelineStore.KeepDays} days.";
    }

    partial void OnSelectedDayChanged(DayChip? value)
    {
        if (value is null) return;
        _samples = _store.ReadDay(value.Day).ToList();
        ChartDay = value.Day;
        if (SelectedTime?.Date != value.Day) SelectedTime = null;
        Refresh();
    }

    private void Refresh()
    {
        SamplesView = _samples;
        var moments = TimelineAnalysis.BusyMoments(_samples);
        MomentsView = moments;
        Moments.Clear();
        foreach (var m in moments) Moments.Add(new MomentItem(m));
        HasMoments = Moments.Count > 0;
        IsEmpty = _samples.Count == 0;
        Version++;

        if (_samples.Count == 0)
        {
            DaySummary = SelectedDay?.Day == DateTime.Today
                ? "Nothing recorded yet today. A sample is taken every minute while PcWorkbench runs (also in the tray)."
                : "Nothing recorded on this day.";
        }
        else
        {
            var loads = _samples.Where(s => s.CpuLoad is not null).Select(s => s.CpuLoad!.Value).ToList();
            var hot = _samples.Where(s => s.CpuTemp is not null).MaxBy(s => s.CpuTemp);
            var gpuHot = _samples.Where(s => s.GpuTemp is not null).MaxBy(s => s.GpuTemp);
            var span = _samples[^1].Time - _samples[0].Time;
            DaySummary = string.Join("  ·  ", new[]
            {
                $"{_samples.Count} minutes recorded",
                loads.Count > 0 ? $"CPU average {loads.Average():0}%" : null,
                hot is not null ? $"hottest CPU {hot.CpuTemp:0} °C at {hot.Time:HH:mm}" : null,
                gpuHot is not null ? $"hottest GPU {gpuHot.GpuTemp:0} °C at {gpuHot.Time:HH:mm}" : null,
            }.Where(s => s is not null));
        }
        ShowSelected();
    }

    partial void OnSelectedTimeChanged(DateTime? value) => ShowSelected();

    private void ShowSelected()
    {
        SelectedPrograms.Clear();
        if (SelectedTime is not { } t || _samples.Count == 0)
        {
            HasSelection = false;
            return;
        }
        // Nearest recorded minute, if within 3 minutes of where you clicked.
        var s = _samples.MinBy(x => Math.Abs((x.Time - t).TotalMinutes));
        if (s is null || Math.Abs((s.Time - t).TotalMinutes) > 3)
        {
            HasSelection = true;
            SelectedTitle = $"{t:HH:mm}: nothing recorded";
            SelectedStats = "PcWorkbench wasn't running, or the PC was off or asleep.";
            return;
        }
        HasSelection = true;
        SelectedTitle = $"{s.Time:dddd HH:mm}";
        SelectedStats = string.Join("   ·   ", new[]
        {
            s.CpuLoad is { } c ? $"CPU {c:0}%" : null,
            s.CpuTemp is { } ct ? $"{ct:0} °C" : null,
            s.GpuLoad is { } g ? $"GPU {g:0}%" : null,
            s.GpuTemp is { } gt ? $"{gt:0} °C" : null,
            s.RamPercent is { } r ? $"RAM {r:0}%" : null,
            s.NetDownKBs is { } d ? $"↓ {Rate(d)}  ↑ {Rate(s.NetUpKBs ?? 0)}" : null,
        }.Where(x => x is not null));
        foreach (var p in s.Top.OrderByDescending(p => p.Cpu)) SelectedPrograms.Add(new ProgramLine(p));
    }

    private static string Rate(double kbs) => kbs >= 1024 ? $"{kbs / 1024:0.#} MB/s" : $"{kbs:0} KB/s";

    private void OnRecorded(TimelineSample s)
    {
        if (SelectedDay?.Day != s.Time.Date)
        {
            if (!Days.Any(d => d.Day == s.Time.Date)) LoadDays();
            return;
        }
        _samples.Add(s);
        Refresh();
    }

    [RelayCommand]
    private void SelectMoment(MomentItem m) => SelectedTime = m.Moment.Start + TimeSpan.FromTicks(m.Moment.Duration.Ticks / 2);

    [RelayCommand]
    private async Task DeleteHistoryAsync()
    {
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Delete all history?",
            Content = "Removes every recorded day. Recording carries on from now if it's switched on.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        _store.DeleteAll();
        _samples.Clear();
        LoadDays();
        SelectedDay = Days.FirstOrDefault();
        Refresh();
    }
}
