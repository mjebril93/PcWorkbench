using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Crashes;
using System.Windows;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Weekly;

namespace PcWorkbench.App.ViewModels;

public sealed record DriveItem(string Name, string Detail, double UsedPercent, bool IsLow);

/// <summary>One line of the weekly summary card.</summary>
public sealed record WeekLineItem(WeekLine Line)
{
    public string Text => Line.Text;
    public bool IsProblem => Line.IsProblem;
    public bool HasPage => Line.Page is not null;
    public Wpf.Ui.Controls.SymbolRegular Icon => Line.IsProblem ? Wpf.Ui.Controls.SymbolRegular.Warning24 : Line.Section switch
    {
        WeekSection.Problems => Line.Text.StartsWith("No ") || Line.Text.Contains("all normal") ? Wpf.Ui.Controls.SymbolRegular.CheckmarkCircle24 : Wpf.Ui.Controls.SymbolRegular.Info24,
        WeekSection.Hardware => Wpf.Ui.Controls.SymbolRegular.Temperature24,
        WeekSection.PowerAndGames => Line.Page == "Games" ? Wpf.Ui.Controls.SymbolRegular.Games24 : Wpf.Ui.Controls.SymbolRegular.Flash24,
        _ => Wpf.Ui.Controls.SymbolRegular.Clock24,
    };
}

public partial class DashboardViewModel : ObservableObject
{
    private readonly ISystemInfoService _systemInfo;
    private readonly IHardwareMonitorService _monitor;
    private readonly CrashService _crashes;
    private readonly WeeklyService _weekly;
    private readonly ISettingsStore _settings;
    private DateTime _weekShown = DefaultWeek();

    /// <summary>On Monday and Tuesday the new week has barely started, so the card shows the week just past.</summary>
    private static DateTime DefaultWeek() => WeeklySummary.DefaultWeek(DateTime.Now);
    private bool _active;
    private readonly DispatcherTimer _timer;
    private SystemSnapshot? _snapshot;
    private bool _refreshing;

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string _machineName = "";
    [ObservableProperty] private string _osName = "";
    [ObservableProperty] private string _osVersion = "";
    [ObservableProperty] private string _uptime = "";
    [ObservableProperty] private string _cpuName = "";
    [ObservableProperty] private string _cpuDetail = "";
    [ObservableProperty] private string _gpuNames = "";
    [ObservableProperty] private string _motherboard = "";
    [ObservableProperty] private string _bios = "";
    [ObservableProperty] private string _memoryDetail = "";
    [ObservableProperty] private double _memoryUsedPercent;
    [ObservableProperty] private string _cpuTemp = "…";
    [ObservableProperty] private string _gpuTemp = "…";
    [ObservableProperty] private string _loads = "";
    /// <summary>Shown only after a blue screen, sudden restart or graphics reset this week.</summary>
    [ObservableProperty] private string? _crashNote;

    public ObservableCollection<DriveItem> Drives { get; } = [];

    // ---- weekly summary card
    public ObservableCollection<WeekLineItem> WeekLines { get; } = [];
    [ObservableProperty] private string _weekTitle = "This week";
    [ObservableProperty] private string _weekHeadline = "";
    [ObservableProperty] private bool _weekHasProblems;
    [ObservableProperty] private bool _isThisWeek = true;

    public bool WeeklyNotify
    {
        get => _settings.Current.WeeklySummaryEnabled;
        set { _settings.Update(s => s.WeeklySummaryEnabled = value); OnPropertyChanged(); }
    }

    public DashboardViewModel(ISystemInfoService systemInfo, IHardwareMonitorService monitor, CrashService crashes, WeeklyService weekly, ISettingsStore settings)
    {
        _weekly = weekly;
        _settings = settings;
        _systemInfo = systemInfo;
        _monitor = monitor;
        _crashes = crashes;
        _crashes.Updated += (_, _) => Application.Current?.Dispatcher.BeginInvoke(UpdateCrashNote);
        _monitor.Updated += (_, s) => Application.Current?.Dispatcher.InvokeAsync(() => { if (_active) ApplyTemps(s.Headline); });
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    /// <summary>Called when the page is shown. Loads once, then refreshes live values while visible.</summary>
    public async Task ActivateAsync()
    {
        if (!_active)
        {
            _active = true;
            _monitor.Acquire();
        }
        if (_snapshot is null)
        {
            _snapshot = await Task.Run(_systemInfo.GetSnapshot);
            Apply(_snapshot);
            IsLoading = false;
        }
        _timer.Start();
        _ = _crashes.RefreshAsync();
        _ = LoadWeekAsync(_weekShown);
    }

    /// <summary>Back to the default week when the Dashboard is left, so it doesn't stay on an old week.</summary>
    private void ResetWeek() => _weekShown = DefaultWeek();

    /// <summary>Shows a week's summary on the card (the notification opens the Dashboard on the week it was about).</summary>
    public async Task LoadWeekAsync(DateTime monday)
    {
        _weekShown = monday;
        var thisWeek = WeeklySummary.WeekStart(DateTime.Now);
        IsThisWeek = monday >= thisWeek;
        try
        {
            var r = await _weekly.BuildAsync(monday);
            if (_weekShown != monday) return;
            WeekTitle = IsThisWeek ? $"This week · {monday:ddd d MMM} – today" : $"Week of {r.Range}";
            WeekHeadline = r.Headline;
            WeekHasProblems = r.ProblemCount > 0;
            WeekLines.Clear();
            foreach (var l in r.Lines.OrderByDescending(l => l.IsProblem)) WeekLines.Add(new WeekLineItem(l));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            WeekHeadline = "Couldn't read this week's records: " + e.Message;
        }
    }

    [RelayCommand]
    private Task ShowLastWeek() => LoadWeekAsync(WeeklySummary.WeekStart(DateTime.Now).AddDays(-7));

    [RelayCommand]
    private Task ShowThisWeek() => LoadWeekAsync(WeeklySummary.WeekStart(DateTime.Now));

    [RelayCommand]
    private static void OpenWeekPage(WeekLineItem? item)
    {
        if (item?.Line.Page is { } page && Views.MainWindow.PageType(page) is { } type)
            ((App)Application.Current).ShowMainWindow(type);
    }

    private void UpdateCrashNote()
    {
        var week = _crashes.Since(DateTime.Now.AddDays(-7));
        CrashNote = week.Any(r => r.Kind is CrashKind.BlueScreen or CrashKind.SuddenRestart or CrashKind.GraphicsReset)
            ? CrashExplainer.Summarize(week, "this week", _crashes.GraphicsDriver).Headline
            : null;
    }

    [RelayCommand]
    private static void OpenCrashes() => ((App)Application.Current).ShowMainWindow(typeof(Views.Pages.CrashesPage));

    public void Deactivate()
    {
        _timer.Stop();
        ResetWeek();
        if (!_active) return;
        _active = false;
        _monitor.Release();
    }

    private void ApplyTemps(HeadlineReadings h)
    {
        CpuTemp = h.CpuTemp is float c ? $"{c:0} °C" : "n/a";
        GpuTemp = h.GpuTemp is float g ? $"{g:0} °C" : "n/a";
        Loads = $"Load: CPU {(h.CpuLoad is float cl ? $"{cl:0}%" : "n/a")} · GPU {(h.GpuLoad is float gl ? $"{gl:0}%" : "n/a")}";
    }

    private async Task RefreshAsync()
    {
        if (_snapshot is null || _refreshing) return;
        _refreshing = true;
        try
        {
            var previous = _snapshot;
            _snapshot = await Task.Run(() => _systemInfo.Refresh(previous));
            Apply(_snapshot);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Apply(SystemSnapshot s)
    {
        MachineName = s.MachineName;
        OsName = s.OsName;
        OsVersion = s.OsVersion;
        Uptime = FormatUptime(s.Uptime);
        CpuName = s.CpuName;
        CpuDetail = $"{s.CpuCores} cores · {s.CpuThreads} threads";
        GpuNames = s.Gpus.Count == 0 ? "Unknown" : string.Join(Environment.NewLine, s.Gpus);
        Motherboard = s.Motherboard;
        Bios = s.Bios;
        MemoryUsedPercent = s.MemoryUsedPercent;
        MemoryDetail = $"{ByteSize.Format(s.UsedMemoryBytes)} of {ByteSize.Format(s.TotalMemoryBytes)} used ({s.MemoryUsedPercent:0}%)";

        Drives.Clear();
        foreach (var d in s.Drives)
        {
            string label = string.IsNullOrWhiteSpace(d.Label) ? "Local Disk" : d.Label;
            Drives.Add(new DriveItem(
                $"{label} ({d.Name})",
                $"{ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)} · {d.FileSystem}",
                d.UsedPercent,
                IsLow: d.UsedPercent >= 90));
        }
    }

    private static string FormatUptime(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m" : $"{t.Hours}h {t.Minutes}m";
}
