using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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

    public GameReportItem(GameReport r, GameTrend? trend = null)
    {
        Report = r;
        Trend = trend;
        When = Day(r.Start) + " " + r.Start.ToString("HH:mm", CultureInfo.CurrentCulture);
        Duration = GameReportBuilder.Duration(r.Duration);
        Line = string.Join("  ·  ", new[]
        {
            r.AvgFps is { } f ? $"{f:0} FPS" : null,
            r.GpuTempMax is { } g ? $"graphics card {g:0} °C" : null,
            r.CpuTempMax is { } c ? $"processor {c:0} °C" : null,
            r.Throttled ? "slowed down by heat" : null,
            trend is { Lines.Count: > 0 } ? (trend.IsWorse ? "worse than usual" : "different from usual") : null,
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
    public GameTrend? Trend { get; }
    public bool TrendIsWorse => Trend?.IsWorse == true;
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

    public static string Day(DateTime t, bool inSentence = false) =>
        t.Date == DateTime.Today ? (inSentence ? "today" : "Today") : t.Date == DateTime.Today.AddDays(-1) ? (inSentence ? "yesterday" : "Yesterday")
        : t.ToString(t.Year == DateTime.Today.Year ? "ddd d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture);
}

/// <summary>A game's card; opens its reports.</summary>
public sealed class GameCard
{
    public GameCard(GameEntry entry, ImageSource? picture, string? ownName = null, bool ownPicture = false)
    {
        Entry = entry;
        Name = ownName ?? entry.Game.Name;
        HasOwnPicture = ownPicture;
        Picture = picture;
        Icon = picture is null ? FileIcons.Get(entry.Game.Exe) : null;
        int n = entry.Reports.Count;
        ReportsText = n == 0 ? "No reports yet" : $"{n} report{(n == 1 ? "" : "s")}, {GameReportBuilder.Duration(TimeSpan.FromTicks(entry.Reports.Sum(r => r.Duration.Ticks)))}";
        PlayedText = entry.LastPlayed is { } p ? "Last played " + GameReportItem.Day(p, inSentence: true) : "";
        Details = string.Join("  ·  ", new[]
        {
            entry.Game.Source, entry.Game.SizeBytes is { } b ? $"{b / 1073741824.0:0.#} GB" : "", PlayedText, ReportsText,
        }.Where(x => x.Length > 0));
    }

    public GameEntry Entry { get; }
    public string Name { get; }
    public bool HasOwnPicture { get; }
    public string Source => Entry.Game.Source;
    public ImageSource? Picture { get; }
    public ImageSource? Icon { get; }
    public bool HasReports => Entry.Reports.Count > 0;
    public string ReportsText { get; }
    public string PlayedText { get; }
    public string Details { get; }
    public string? Location => Entry.Game.Folder ?? Entry.Game.Exe;
    public string Spoken => $"{Name}, {ReportsText}";
}

/// <summary>A game the user said isn't one.</summary>
public sealed record HiddenGame(string Key, string Name);

/// <summary>A folder the user added to the scan.</summary>
public sealed record GameFolder(string Location);

/// <summary>Installed games as cards, and each game's session reports: every game session, with FPS, temperatures, throttling and what ran in the background.</summary>
public partial class GamesViewModel : ObservableObject
{
    private readonly GameWatcher _watcher;
    private readonly ISettingsStore _settings;
    private readonly GamePictures _own = new(GamePictures.DefaultFolder);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Dictionary<string, ImageSource?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<InstalledGame> _games = [];
    private bool _scanned;
    private string? _selectId;
    private string? _openKey;   // the open game: its folder or program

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
    public ObservableCollection<GameCard> Games { get; } = [];
    public ObservableCollection<GameReportItem> Reports { get; } = [];
    public ObservableCollection<HiddenGame> Hidden { get; } = [];
    public ObservableCollection<GameFolder> Folders { get; } = [];

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _nowPlaying;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private bool _noReports;
    [ObservableProperty] private string? _trendNote;
    [ObservableProperty] private bool _hasHidden;
    [ObservableProperty] private bool _hasFolders;
    [ObservableProperty] private GameCard? _open;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(AddFolderCommand), nameof(RemoveFolderCommand))] private bool _isScanning;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _notify;

    partial void OnEnabledChanged(bool value) => _settings.Update(s => s.GameReportsEnabled = value);
    partial void OnNotifyChanged(bool value) => _settings.Update(s => s.GameReportNotify = value);

    public void Activate()
    {
        Refresh();
        UpdateNow();
        _timer.Start();
        if (!_scanned) _ = FindGamesAsync();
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
            ? $"Recording {n} now ({GameReportBuilder.Duration(DateTime.Now - (_watcher.PlayingSince ?? DateTime.Now))}){(_watcher.MeasuringFps ? ", with FPS" : "")}. The report appears under the game when it closes."
            : null;
        Note = !IsElevated
            ? "Restart as administrator to also measure frames per second (FPS), 1% lows and stutters. Temperatures and throttling are recorded either way."
            : null;
    }

    private bool CanScan => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        Status = null;
        var before = _games.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool first = !_scanned;
        if (!await FindGamesAsync()) return;
        int added = _games.Count(g => !before.Contains(g.Key));
        Status = $"Found {_games.Count} installed game{(_games.Count == 1 ? "" : "s")}" + (first ? "." : added == 0 ? ", nothing new." : $", {added} new.");
    }

    private async Task<bool> FindGamesAsync()
    {
        if (IsScanning) return false;
        IsScanning = true;
        try
        {
            string[] added = _settings.Current.GamesIncluded, folders = _settings.Current.GameFolders;
            _games = await Task.Run(() =>
            {
                _watcher.RefreshCatalog();   // new games are recorded right away too
                var found = InstalledGames.Scan(GamePlaces.FromThisPc(added, folders));
                foreach (var file in found.Select(g => g.Image).OfType<string>())
                    lock (_pictures)
                        if (!_pictures.ContainsKey(file)) _pictures[file] = LoadPicture(file);
                return found;
            });
            _scanned = true;
            Refresh();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "The scan didn't finish: " + e.Message;
            return false;
        }
        finally { IsScanning = false; }
    }

    private static BitmapImage? LoadPicture(string file)
    {
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;   // Steam's file isn't kept open
            b.DecodePixelWidth = 460;
            b.UriSource = new Uri(file);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException) { return null; }
    }

    private void Refresh()
    {
        var all = _watcher.Store.All;
        var month = all.Where(r => r.Start >= DateTime.Now.AddDays(-30)).ToList();
        var hours = month.Sum(r => r.Duration.TotalHours);
        Summary = all.Count == 0
            ? "Play a game and its report appears here: PcWorkbench watches in the background (the tray is fine)."
            : $"{month.Count} session{(month.Count == 1 ? "" : "s")} in the last 30 days, {(hours < 1 ? $"{hours * 60:0} min" : $"{hours:0.#} h")} played"
              + (month.Count(r => r.Throttled) is var t and > 0 ? $", {t} slowed down by heat." : ".");

        var s = _settings.Current;
        // Adding a program by hand wins over hiding its folder.
        bool IsHidden(InstalledGame g) => s.GamesExcluded.Contains(g.Key, StringComparer.OrdinalIgnoreCase) && !s.GamesIncluded.Any(g.Owns);
        var entries = InstalledGames.WithReports(_games, all).Where(e => !IsHidden(e.Game) || e.Reports.Count > 0).ToList();

        Games.Clear();
        lock (_pictures)
            foreach (var e in entries)
            {
                ImageSource? own = null;
                if (_own.Find(GameChoices.For(s.GamePictures, e.Game)) is { } file)
                {
                    if (!_pictures.ContainsKey(file)) _pictures[file] = LoadPicture(file);
                    own = _pictures[file];
                }
                Games.Add(new GameCard(e, own ?? (e.Game.Image is { } f ? _pictures.GetValueOrDefault(f) : null), GameChoices.For(s.GameNames, e.Game), own is not null));
            }
        IsEmpty = Games.Count == 0 && _scanned;

        Folders.Clear();
        foreach (string f in s.GameFolders) Folders.Add(new GameFolder(f));
        HasFolders = Folders.Count > 0;

        Hidden.Clear();
        foreach (string key in s.GamesExcluded.Where(k => !s.GamesIncluded.Any(i => k.EndsWith('\\') && i.StartsWith(k, StringComparison.OrdinalIgnoreCase))))
            Hidden.Add(new HiddenGame(key, _games.FirstOrDefault(g => g.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Name
                ?? (key.EndsWith('\\') ? InstalledGames.TidyFolderName(Path.GetFileName(key.TrimEnd('\\'))) : GameCatalog.FriendlyName(key))));
        HasHidden = Hidden.Count > 0;

        // Keep the open game open; a program's card may have become its folder's card since.
        var open = _selectId is { } id ? Games.FirstOrDefault(c => c.Entry.Reports.Any(r => r.Id == id))
            : _openKey is { } k2 ? Games.FirstOrDefault(c => c.Entry.Game.Key.Equals(k2, StringComparison.OrdinalIgnoreCase)) ?? Games.FirstOrDefault(c => c.Entry.Game.Owns(k2))
            : null;
        Show(open);
    }

    private void Show(GameCard? card)
    {
        bool same = card is not null && Open is not null && _openKey is not null && (card.Entry.Game.Key.Equals(_openKey, StringComparison.OrdinalIgnoreCase) || card.Entry.Game.Owns(_openKey));
        var expanded = same ? Reports.Where(r => r.IsExpanded).Select(r => r.Report.Id).ToHashSet() : [];
        if (_selectId is not null) expanded.Add(_selectId);
        else if (!same && card?.Entry.Reports.Count > 0) expanded.Add(card.Entry.Reports[0].Id);   // the newest report starts open
        _selectId = null;
        _openKey = card?.Entry.Game.Key;
        Reports.Clear();
        foreach (var r in card?.Entry.Reports ?? [])
            Reports.Add(new GameReportItem(r, GameTrends.Compare(r, card!.Entry.Reports)) { IsExpanded = expanded.Contains(r.Id) });
        NoReports = card is not null && Reports.Count == 0;
        TrendNote = Reports.Count > 0 && Reports.All(r => r.Trend is null)
            ? $"Play it {GameTrends.Needed + 1} times for at least 10 minutes, and PcWorkbench tells you when it runs slower or hotter than usual." : null;
        Open = card;
    }

    [RelayCommand]
    private void OpenGame(GameCard card)
    {
        Status = null;
        Show(card);
    }

    [RelayCommand]
    private void Back()
    {
        Status = null;
        Show(null);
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
        _ = FindGamesAsync();
    }

    private bool CanChangeFolders => !IsScanning;

    [RelayCommand(CanExecute = nameof(CanChangeFolders))]
    private async Task AddFolderAsync()
    {
        var d = new OpenFolderDialog { Title = "Choose a folder that holds your games, or one game's folder" };
        if (d.ShowDialog() != true) return;
        string folder = Path.TrimEndingDirectorySeparator(d.FolderName);
        if (InstalledGames.WhyNotFolder(folder) is { } why)
        {
            Status = why;
            return;
        }
        if (_settings.Current.GameFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            Status = $"{folder} is already in the list.";
            return;
        }
        Status = null;
        _settings.Update(s => s.GameFolders = [.. s.GameFolders, folder]);
        var before = _games.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!await FindGamesAsync()) return;
        int n = _games.Count(g => g.Folder is not null && !before.Contains(g.Key) && g.Key.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase));
        Status = n == 0 ? $"No new games found in {folder}. It stays in the list and is checked at every scan."
            : $"Found {n} game{(n == 1 ? "" : "s")} in {folder}. If one isn't a game, open it and choose Not a game.";
    }

    [RelayCommand(CanExecute = nameof(CanChangeFolders))]
    private async Task RemoveFolderAsync(GameFolder item)
    {
        string folder = item.Location;
        _settings.Update(s => s.GameFolders = [.. s.GameFolders.Where(f => !f.Equals(folder, StringComparison.OrdinalIgnoreCase))]);
        if (await FindGamesAsync()) Status = $"{folder} isn't scanned any more. Nothing in it was changed, and reports are kept.";
    }

    [RelayCommand]
    private async Task NotAGameAsync(GameCard card)
    {
        int n = card.Entry.Reports.Count;
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"{card.Name} isn't a game?",
            Content = "PcWorkbench will hide it and stop recording it"
                + (n > 0 ? $", and delete its {n} report{(n == 1 ? "" : "s")}, which can't be undone" : "") + $". Nothing is uninstalled.\n\n{card.Location}",
            PrimaryButtonText = "Not a game",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        var game = card.Entry.Game;
        _settings.Update(s =>
        {
            s.GamesExcluded = [.. s.GamesExcluded.Where(p => !p.Equals(game.Key, StringComparison.OrdinalIgnoreCase)), game.Key];
            s.GamesIncluded = [.. s.GamesIncluded.Where(p => !game.Owns(p))];
        });
        _openKey = null;
        foreach (string path in card.Entry.Reports.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase)) _watcher.Store.RemoveProgram(path);
        Refresh();
        Status = $"{card.Name} is hidden and won't be recorded. You can bring it back at the bottom of this page.";
    }

    [RelayCommand]
    private void BringBack(HiddenGame game)
    {
        _settings.Update(s => s.GamesExcluded = [.. s.GamesExcluded.Where(p => !p.Equals(game.Key, StringComparison.OrdinalIgnoreCase))]);
        Status = $"{game.Name} counts as a game again.";
        Refresh();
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
    private async Task RenameAsync(GameCard card)
    {
        var box = new Wpf.Ui.Controls.TextBox { Text = card.Name, MaxLength = 80, MinWidth = 320 };
        System.Windows.Automation.AutomationProperties.SetName(box, "Game name");
        var panel = new System.Windows.Controls.StackPanel();
        panel.Children.Add(box);
        panel.Children.Add(new System.Windows.Controls.TextBlock
        {
            Text = $"Only changes the name in PcWorkbench. Leave it empty to go back to {card.Entry.Game.Name}.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0), MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Left,
        });
        var ask = new Wpf.Ui.Controls.MessageBox { Title = "Rename this game", Content = panel, PrimaryButtonText = "Rename", CloseButtonText = "Cancel" };
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        var game = card.Entry.Game;
        string? name = box.Text.Trim() is { Length: > 0 } t && t != game.Name ? t : null;
        _settings.Update(s => s.GameNames = GameChoices.With(s.GameNames, game, name));
        _watcher.Store.Rename(game.Owns, name ?? game.Name);
        Status = null;
        Refresh();
    }

    [RelayCommand]
    private void ChoosePicture(GameCard card)
    {
        var d = new OpenFileDialog { Title = $"Choose a picture for {card.Name}", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp;*.ico", CheckFileExists = true };
        if (d.ShowDialog() != true) return;
        try { SetPicture(card, _own.Add(d.FileName)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException
            or InvalidOperationException or OverflowException or System.Runtime.InteropServices.COMException)
        {
            Status = "That file couldn't be used as a picture. Try a PNG or JPG.";
        }
    }

    [RelayCommand]
    private void RemovePicture(GameCard card) => SetPicture(card, null);

    private void SetPicture(GameCard card, string? name)
    {
        string? old = GameChoices.For(_settings.Current.GamePictures, card.Entry.Game);
        _settings.Update(s => s.GamePictures = GameChoices.With(s.GamePictures, card.Entry.Game, name));
        _own.Remove(old);
        Status = null;
        Refresh();
    }

    [RelayCommand]
    private void OpenLocation(GameCard card)
    {
        var g = card.Entry.Game;
        if (g.Exe is not null && File.Exists(g.Exe))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{g.Exe}\"") { UseShellExecute = true });
        else if (g.Folder is not null && Directory.Exists(g.Folder))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{g.Folder}\"") { UseShellExecute = true });
        else Status = $"{card.Name} isn't on this PC any more.";
    }
}
