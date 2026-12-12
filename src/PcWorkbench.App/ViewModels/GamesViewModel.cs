using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public sealed record ReportStat(string Label, string Value);

/// <summary>One session in the list; expands to the full report.</summary>
public sealed partial class GameReportItem : ObservableObject
{
    public const double ChartWidth = 640, ChartHeight = 120;

    public GameReportItem(GameReport r)
    {
        Report = r;
        When = Day(r.Start) + " " + r.Start.ToString("HH:mm", CultureInfo.CurrentCulture);
        Duration = GameReportBuilder.Duration(r.Duration);
        Line = string.Join("  ·  ", new[]
        {
            r.AvgFps is { } f ? $"{f:0} FPS" : null,
            r.GpuTempMax is { } g ? $"graphics card {g:0} °C" : null,
            r.CpuTempMax is { } c ? $"processor {c:0} °C" : null,
            r.Throttled ? "slowed down by heat" : null,
        }.Where(x => x is not null));
        Stats =
        [
            new("Played", Duration),
            new("Average FPS", r.AvgFps is { } a ? $"{a:0}" : "–"),
            new("1% low FPS", r.LowFps is { } l ? $"{l:0}" : "–"),
            new("Stutters", r.Frames >= 100 ? r.Stutters.ToString(CultureInfo.CurrentCulture) : "–"),
            new("Graphics card", r.GpuTempMax is { } gt ? $"{gt:0} °C peak" : "–"),
            new("Processor", r.CpuTempMax is { } ct ? $"{ct:0} °C peak" : "–"),
        ];
        Background = r.Background.Select(b => new ReportStat(GameReportBuilder.AppName(b.Name), $"{b.Cpu:0.#}%")).ToList();

        // Chart: temperatures on a 20–100 °C scale, FPS on its own scale (0 to the highest point).
        double maxMin = Math.Max(0.1, r.Chart.Count > 0 ? r.Chart[^1].Minutes : 1);
        double maxFps = Math.Max(30, r.Chart.Max(p => p.Fps ?? 0) * 1.1);
        CpuLine = Points(r.Chart, p => p.CpuTemp is { } t ? (t - 20) / 80.0 : null, maxMin);
        GpuLine = Points(r.Chart, p => p.GpuTemp is { } t ? (t - 20) / 80.0 : null, maxMin);
        FpsLine = Points(r.Chart, p => p.Fps is { } f ? f / maxFps : null, maxMin);
        HasFps = r.Chart.Any(p => p.Fps is not null);
        FpsScale = $"FPS up to {maxFps:0}";
        ChartEnd = GameReportBuilder.Duration(r.Duration);
    }

    public GameReport Report { get; }
    public string Name => Report.Name;
    public string When { get; }
    public string Duration { get; }
    public string Line { get; }
    public bool Auto => Report.AutoDetected;
    public bool Throttled => Report.Throttled;
    public IReadOnlyList<ReportStat> Stats { get; }
    public IReadOnlyList<string> Findings => Report.Findings;
    public IReadOnlyList<ReportStat> Background { get; }
    public bool HasBackground => Background.Count > 0;
    public PointCollection CpuLine { get; }
    public PointCollection GpuLine { get; }
    public PointCollection FpsLine { get; }
    public bool HasFps { get; }
    public string FpsScale { get; }
    public string ChartEnd { get; }

    [ObservableProperty] private bool _isExpanded;

    private static PointCollection Points(IReadOnlyList<ChartPoint> chart, Func<ChartPoint, double?> value, double maxMinutes)
    {
        var pts = new PointCollection();
        foreach (var p in chart)
            if (value(p) is { } v)
                pts.Add(new Point(p.Minutes / maxMinutes * ChartWidth, ChartHeight - Math.Clamp(v, 0, 1) * ChartHeight));
        pts.Freeze();
        return pts;
    }

    private static string Day(DateTime t) =>
        t.Date == DateTime.Today ? "Today" : t.Date == DateTime.Today.AddDays(-1) ? "Yesterday"
        : t.ToString(t.Year == DateTime.Today.Year ? "ddd d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
}

/// <summary>Game session reports: every game session, with FPS, temperatures, throttling and what ran in the background.</summary>
public partial class GamesViewModel : ObservableObject
{
    private readonly GameWatcher _watcher;
    private readonly ISettingsStore _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? _selectId;

    public GamesViewModel(GameWatcher watcher, ISettingsStore settings)
    {
        _watcher = watcher;
        _settings = settings;
        _watcher.StateChanged += (_, _) => UpdateNow();
        _watcher.Store.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        _timer.Tick += (_, _) => UpdateNow();
        _enabled = settings.Current.GameReportsEnabled;
        _notify = settings.Current.GameReportNotify;
    }

    public bool IsElevated { get; } = Elevation.IsElevated;
    public ObservableCollection<GameReportItem> Reports { get; } = [];

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _nowPlaying;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _notify;

    partial void OnEnabledChanged(bool value) => _settings.Update(s => s.GameReportsEnabled = value);
    partial void OnNotifyChanged(bool value) => _settings.Update(s => s.GameReportNotify = value);

    public void Activate()
    {
        Refresh();
        UpdateNow();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    /// <summary>Opens one report (from the notification).</summary>
    public void Select(string id)
    {
        _selectId = id;
        Refresh();
    }

    private void UpdateNow()
    {
        NowPlaying = _watcher.NowPlaying is { } n
            ? $"Recording {n} now ({GameReportBuilder.Duration(DateTime.Now - (_watcher.PlayingSince ?? DateTime.Now))}){(_watcher.MeasuringFps ? ", with FPS" : "")}. The report appears here when it closes."
            : null;
        Note = !IsElevated
            ? "Restart as administrator to also measure frames per second (FPS), 1% lows and stutters. Temperatures and throttling are recorded either way."
            : null;
    }

    [RelayCommand]
    private void Refresh()
    {
        var all = _watcher.Store.All;
        var month = all.Where(r => r.Start >= DateTime.Now.AddDays(-30)).ToList();
        var hours = month.Sum(r => r.Duration.TotalHours);
        Summary = all.Count == 0
            ? $"Reports appear here after you play: PcWorkbench watches in the background (the tray is fine) and recognises {(_watcher.KnownGames > 0 ? "your installed games" : "games")} and anything full screen that keeps the graphics card busy."
            : $"{month.Count} session{(month.Count == 1 ? "" : "s")} in the last 30 days, {(hours < 1 ? $"{hours * 60:0} min" : $"{hours:0.#} h")} played"
              + (month.Count(r => r.Throttled) is var t and > 0 ? $", {t} slowed down by heat." : ".");

        var expanded = Reports.Where(r => r.IsExpanded).Select(r => r.Report.Id).ToHashSet();
        if (_selectId is not null) expanded.Add(_selectId);
        else if (Reports.Count == 0 && all.Count > 0) expanded.Add(all[0].Id);   // the newest report starts open
        _selectId = null;
        Reports.Clear();
        foreach (var r in all)
            Reports.Add(new GameReportItem(r) { IsExpanded = expanded.Contains(r.Id) });
        IsEmpty = Reports.Count == 0;
    }

    [RelayCommand]
    private static void Toggle(GameReportItem item) => item.IsExpanded = !item.IsExpanded;

    [RelayCommand]
    private void AddGame()
    {
        var d = new OpenFileDialog { Title = "Choose the game's program (.exe)", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (d.ShowDialog() != true) return;
        string path = d.FileName;
        _settings.Update(s =>
        {
            s.GamesIncluded = [.. s.GamesIncluded.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)), path];
            s.GamesExcluded = [.. s.GamesExcluded.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase))];
        });
        Status = $"{GameCatalog.FriendlyName(path)} will be recorded as a game from now on.";
    }

    [RelayCommand]
    private async Task NotAGameAsync(GameReportItem item)
    {
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"{item.Name} isn't a game?",
            Content = $"PcWorkbench will stop recording it and remove its {item.Name} reports.\n\n{item.Report.Path}",
            PrimaryButtonText = "Not a game",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        string path = item.Report.Path;
        _settings.Update(s =>
        {
            s.GamesExcluded = [.. s.GamesExcluded.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)), path];
            s.GamesIncluded = [.. s.GamesIncluded.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase))];
        });
        _watcher.Store.RemoveProgram(path);
        Status = $"{item.Name} won't be recorded any more.";
    }

    [RelayCommand]
    private async Task DeleteAsync(GameReportItem item)
    {
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Delete this report?",
            Content = $"{item.Name}, {item.When} ({item.Duration}). This can't be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        _watcher.Store.Remove(item.Report.Id);
    }

    [RelayCommand]
    private static void OpenLocation(GameReportItem item)
    {
        if (File.Exists(item.Report.Path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.Report.Path}\"") { UseShellExecute = true });
    }
}
