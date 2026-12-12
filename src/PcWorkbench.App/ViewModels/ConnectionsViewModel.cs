using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Connections;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

/// <summary>One place in an app's list.</summary>
public sealed record PlaceRow(string Name, string Where, string Amount, bool IsNew, bool IsLocal, string Tooltip);

/// <summary>One app and the places it talks to. Updated in place so the 3-second refresh doesn't reset the page.</summary>
public sealed partial class ConnectionAppItem : ObservableObject
{
    public ConnectionAppItem(string key) => Key = key;

    public string Key { get; }
    public string? Path { get; private set; }
    public ObservableCollection<PlaceRow> Places { get; } = [];

    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string _amount = "";
    [ObservableProperty] private bool _hasNew;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _canBlock;
    [ObservableProperty] private string _blockTooltip = "";
    [ObservableProperty] private string? _morePlaces;

    private const int Shown = 6;
    private IReadOnlyList<PlaceRow> _all = [];

    public void Update(AppActivity a, string name, bool counting)
    {
        Path = a.Path;
        Name = name;
        int places = a.Places.Count(p => !p.IsLocal);
        bool home = a.Places.Any(p => p.IsLocal);
        string where = a.Countries.Count switch
        {
            0 => "",
            1 => $" in {a.Countries[0]}",
            <= 3 => " in " + string.Join(", ", a.Countries),
            _ => $" in {a.Countries.Count} countries",
        };
        string count = places == 0 ? "Only your home network"
            : $"{places} place{(places == 1 ? "" : "s")}{where}" + (home ? " + your home network" : "");
        Detail = count + (a.Path is null ? "" : "  ·  " + a.Path);
        Amount = counting ? $"↑ {ByteSize.Format(a.Sent)}   ↓ {ByteSize.Format(a.Received)}" : $"{a.Connections} connection{(a.Connections == 1 ? "" : "s")}";
        HasNew = a.HasNew;

        string? why = !Elevation.IsElevated ? "Needs administrator" : FirewallBlocker.WhyNot(a.Path);
        CanBlock = why is null;
        BlockTooltip = why ?? "Block this app from the internet (Windows Firewall)";

        _all = a.Places.Select(p => Row(p, counting)).ToList();
        ShowPlaces();
    }

    partial void OnIsExpandedChanged(bool value) => ShowPlaces();

    private void ShowPlaces()
    {
        var rows = IsExpanded ? _all : _all.Take(Shown).ToList();
        MorePlaces = _all.Count > Shown ? (IsExpanded ? "Show fewer" : $"Show all {_all.Count} places") : null;
        if (rows.SequenceEqual(Places)) return;
        Places.Clear();
        foreach (var r in rows) Places.Add(r);
    }

    private static PlaceRow Row(Place p, bool counting)
    {
        string where = p.IsLocal ? "Inside your home network" : p.Country ?? "Unknown country";
        string amount = counting && p.Sent + p.Received > 0 ? $"↑ {ByteSize.Format(p.Sent)}   ↓ {ByteSize.Format(p.Received)}"
            : p.Connections > 0 ? $"{p.Connections} connection{(p.Connections == 1 ? "" : "s")}" : "";
        string tip = string.Join(", ", p.Addresses.Take(4).Select(a => a.ToString())) + (p.Addresses.Count > 4 ? "…" : "")
                     + (p.Ports.Count > 0 ? $"\nPort{(p.Ports.Count == 1 ? "" : "s")} {string.Join(", ", p.Ports.Take(6))}{PortMeaning(p.Ports)}" : "");
        return new PlaceRow(p.Display, where, amount, p.IsNew, p.IsLocal, tip);
    }

    private static string PortMeaning(IReadOnlyList<int> ports) =>
        ports.All(p => p is 443) ? " (encrypted web)" : ports.All(p => p is 80) ? " (plain web, not encrypted)" : "";
}

/// <summary>An app PcWorkbench blocked; it can't connect, so it's listed separately to be unblocked.</summary>
public sealed record BlockedRow(string Name, string Path);

/// <summary>Who's my PC talking to: every app's connections, with names, countries, amounts (admin) and Block.</summary>
public partial class ConnectionsViewModel : ObservableObject
{
    private readonly ConnectionService _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, string> _friendly = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<AppActivity> _all = [];
    private bool _busy;

    public ConnectionsViewModel(ConnectionService service)
    {
        _service = service;
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public bool IsElevated { get; } = Elevation.IsElevated;
    public ObservableCollection<ConnectionAppItem> Apps { get; } = [];
    public ObservableCollection<BlockedRow> Blocked { get; } = [];

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "Looking at your connections…";
    [ObservableProperty] private string _appsCount = "–";
    [ObservableProperty] private string _appsText = "";
    [ObservableProperty] private string _countriesCount = "–";
    [ObservableProperty] private string _countriesText = "";
    [ObservableProperty] private string _dataCount = "–";
    [ObservableProperty] private string _dataText = "";
    [ObservableProperty] private string _newCount = "–";
    [ObservableProperty] private string _newText = "";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isEmpty;

    partial void OnSearchChanged(string value) => Apply();

    public async void Activate()
    {
        _service.StartCounting();
        Note = !IsElevated
            ? "Restart as administrator to see how much data each app sends and receives, and to block apps."
            : !_service.IsCounting ? "Windows didn't allow counting data right now, so amounts aren't shown." : null;
        await RefreshAsync();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            _all = await Task.Run(() =>
            {
                var apps = _service.Read();
                foreach (var a in apps) Friendly(a);
                return apps;
            });
            var blocked = await Task.Run(FirewallBlocker.List);
            UpdateSummary();
            Apply();
            var rows = blocked.Select(b => new BlockedRow(FriendlyName(b.Path, System.IO.Path.GetFileName(b.Path)), b.Path)).ToList();
            if (!rows.SequenceEqual(Blocked))
            {
                Blocked.Clear();
                foreach (var r in rows) Blocked.Add(r);
            }
        }
        finally
        {
            _busy = false;
        }
    }

    private void UpdateSummary()
    {
        var online = _all.Where(a => a.Places.Any(p => !p.IsLocal)).ToList();
        var countries = online.SelectMany(a => a.Places).Where(p => p.Country is not null).GroupBy(p => p.Country!)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        int newPlaces = _all.Sum(a => a.Places.Count(p => p.IsNew));

        AppsCount = online.Count.ToString();
        AppsText = online.Count == 1 ? "app online" : "apps online";
        CountriesCount = countries.Count.ToString();
        CountriesText = countries.Count == 0 ? "countries" : string.Join(", ", countries.Take(3)) + (countries.Count > 3 ? "…" : "");
        NewCount = newPlaces.ToString();
        NewText = newPlaces == 1 ? "new place today" : "new places today";
        if (_service.IsCounting)
        {
            long sent = _all.Sum(a => a.Sent), recv = _all.Sum(a => a.Received);
            DataCount = ByteSize.Format(sent + recv);
            DataText = $"↑ {ByteSize.Format(sent)}  ↓ {ByteSize.Format(recv)} since {_service.CountingSince:HH:mm}";
        }
        else
        {
            DataCount = "–";
            DataText = IsElevated ? "not available" : "needs administrator";
        }

        var top = _service.IsCounting ? online.OrderByDescending(a => a.Sent + a.Received).FirstOrDefault(a => a.Sent + a.Received > 0) : null;
        Summary = online.Count == 0 ? "Nothing is talking to the internet right now."
            : $"{online.Count} app{(online.Count == 1 ? " is" : "s are")} talking to {online.Sum(a => a.Places.Count(p => !p.IsLocal))} places"
              + (countries.Count > 0 ? $" in {countries.Count} countr{(countries.Count == 1 ? "y" : "ies")}" : "") + "."
              + (top is not null ? $" {_friendly.GetValueOrDefault(top.Key, top.Name)} is using the most data." : "")
              + (newPlaces > 0 ? $" {newPlaces} new place{(newPlaces == 1 ? "" : "s")} today." : "");
    }

    private void Apply()
    {
        string q = Search.Trim();
        bool counting = _service.IsCounting;
        var shown = _all.Where(a => q.Length == 0 || Name(a).Contains(q, StringComparison.OrdinalIgnoreCase)
                                                  || (a.Path?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                                  || a.Places.Any(p => p.Display.Contains(q, StringComparison.OrdinalIgnoreCase)
                                                                    || (p.Country?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
            .OrderByDescending(a => a.HasNew).ThenByDescending(a => a.Sent + a.Received).ThenByDescending(a => a.Connections).ThenBy(Name)
            .ToList();

        // Keep existing items (and whether they're expanded); add, remove and reorder as needed.
        var existing = Apps.ToDictionary(i => i.Key);
        for (int i = 0; i < shown.Count; i++)
        {
            var a = shown[i];
            if (!existing.TryGetValue(a.Key, out var item)) item = new ConnectionAppItem(a.Key);
            item.Update(a, Name(a), counting);
            int at = Apps.IndexOf(item);
            if (at < 0) Apps.Insert(i, item);
            else if (at != i) Apps.Move(at, i);
        }
        while (Apps.Count > shown.Count) Apps.RemoveAt(Apps.Count - 1);
        IsEmpty = Apps.Count == 0;
    }

    private string Name(AppActivity a) => _friendly.GetValueOrDefault(a.Key, a.Name);

    private void Friendly(AppActivity a)
    {
        if (_friendly.ContainsKey(a.Key)) return;
        lock (_friendly) _friendly[a.Key] = FriendlyName(a.Path, a.Name);
    }

    /// <summary>"Google Chrome" from the file's description; otherwise a tidied file name.</summary>
    private static string FriendlyName(string? path, string exe)
    {
        try
        {
            if (path is not null && File.Exists(path) && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 1 and < 40 } d
                && !d.Contains("bootstrapper", StringComparison.OrdinalIgnoreCase))
                return d.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return PcWorkbench.Core.Privacy.PrivacyRadar.TidyExeName(System.IO.Path.GetFileNameWithoutExtension(exe));
    }

    [RelayCommand]
    private void ToggleMore(ConnectionAppItem item) => item.IsExpanded = !item.IsExpanded;

    [RelayCommand]
    private void OpenLocation(ConnectionAppItem item)
    {
        if (item.Path is { } p && File.Exists(p))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task BlockAsync(ConnectionAppItem item)
    {
        if (item.Path is not { } path || FirewallBlocker.WhyNot(path) is not null) return;
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Block {item.Name} from the internet?",
            Content = $"PcWorkbench will add a Windows Firewall rule so {item.Name} can't connect to the internet or your home network. "
                      + $"Its open connections may keep working until it reconnects.\n\n{path}\n\nYou can unblock it at the top of this page.",
            PrimaryButtonText = "Block",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        try
        {
            FirewallBlocker.Block(path);
            Status = $"{item.Name} is blocked from the internet.";
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task UnblockAsync(BlockedRow row)
    {
        if (!IsElevated)
        {
            Status = "Restart as administrator to unblock apps.";
            return;
        }
        try
        {
            FirewallBlocker.Unblock(row.Path);
            Status = $"{row.Name} can use the internet again.";
        }
        catch (InvalidOperationException e)
        {
            Status = e.Message;
        }
        await RefreshAsync();
    }
}
