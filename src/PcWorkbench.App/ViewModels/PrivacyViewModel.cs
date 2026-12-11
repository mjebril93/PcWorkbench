using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Privacy;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed record PrivacyRow(CapabilityUse Use, string When, string Where, SymbolRegular Icon)
{
    public string AppName => Use.AppName;
    public string Capability => Use.Capability.Name;
    public bool InUse => Use.InUse;
    public bool CanOpenLocation => Use.Path is { } p && File.Exists(p);
}

/// <summary>A summary tile per device: who used it last, or who's using it now.</summary>
public sealed record PrivacySummary(Capability Capability, SymbolRegular Icon, string Title, string Text, bool InUse)
{
    public string Label => char.ToUpperInvariant(Capability.Name[0]) + Capability.Name[1..];
}

/// <summary>Privacy radar: which apps used the microphone, camera and location, and when. Read-only.</summary>
public partial class PrivacyViewModel : ObservableObject
{
    public const string AllFilter = "All";
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    private IReadOnlyList<CapabilityUse> _all = [];

    public PrivacyViewModel()
    {
        _timer.Tick += (_, _) => Refresh();
    }

    public ObservableCollection<PrivacySummary> Summaries { get; } = [];
    public ObservableCollection<PrivacyRow> Rows { get; } = [];
    public IReadOnlyList<string> Filters { get; } = [AllFilter, "Microphone", "Camera", "Location"];

    [ObservableProperty] private string _filter = AllFilter;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isEmpty;

    partial void OnFilterChanged(string value) => Apply();
    partial void OnSearchChanged(string value) => Apply();

    public void Activate()
    {
        Refresh();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    [RelayCommand]
    private void Refresh()
    {
        try { _all = PrivacyRadar.Read(); }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { _all = []; }

        var now = DateTime.Now;
        Summaries.Clear();
        foreach (var cap in PrivacyRadar.All)
        {
            var uses = _all.Where(u => u.Capability == cap).ToList();
            var live = uses.Where(u => u.InUse).ToList();
            string title = live.Count > 0 ? $"In use by {string.Join(", ", live.Select(u => u.AppName))}"
                : uses.Count > 0 ? $"Last used by {uses[0].AppName}" : "Never used";
            string text = live.Count > 0 ? $"{Capital(cap.Name)} is on right now."
                : uses.Count > 0 ? $"{PrivacyRadar.When(uses[0], now)} · {Apps(uses)} app{(Apps(uses) == 1 ? " has" : "s have")} used it"
                : "No app has used it.";
            Summaries.Add(new PrivacySummary(cap, IconFor(cap), title, text, live.Count > 0));
        }
        int inUse = _all.Count(u => u.InUse);
        Summary = inUse > 0
            ? $"{inUse} app{(inUse == 1 ? " is" : "s are")} using your microphone, camera or location right now."
            : $"{Apps(_all)} apps have used your microphone, camera or location. Nothing is using them right now.";
        Apply();
    }

    private void Apply()
    {
        var now = DateTime.Now;
        string? cap = Filter switch { "Microphone" => "microphone", "Camera" => "webcam", "Location" => "location", _ => null };
        string q = Search.Trim();
        var rows = _all
            .Where(u => cap is null || u.Capability.Id == cap)
            .Where(u => q.Length == 0 || u.AppName.Contains(q, StringComparison.OrdinalIgnoreCase)
                                      || (u.Path?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(u => new PrivacyRow(u, PrivacyRadar.When(u, now), u.Path ?? "Microsoft Store app", IconFor(u.Capability)))
            .ToList();
        // Rebuild only when something changed, so the 5-second refresh doesn't reset scrolling.
        if (rows.Select(r => (r.Use.Key, r.When, r.InUse)).SequenceEqual(Rows.Select(r => (r.Use.Key, r.When, r.InUse)))) return;
        Rows.Clear();
        foreach (var r in rows) Rows.Add(r);
        IsEmpty = Rows.Count == 0;
    }

    [RelayCommand]
    private static void OpenSettings(Capability capability) =>
        Process.Start(new ProcessStartInfo(capability.SettingsUri) { UseShellExecute = true });

    [RelayCommand]
    private static void OpenLocation(PrivacyRow row)
    {
        if (row.Use.Path is { } p && File.Exists(p))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{p}\"") { UseShellExecute = true });
    }

    public static SymbolRegular IconFor(Capability c) => c.Id switch
    {
        "microphone" => SymbolRegular.Mic24,
        "webcam" => SymbolRegular.Camera24,
        _ => SymbolRegular.Location24,
    };

    private static int Apps(IEnumerable<CapabilityUse> uses) => uses.Select(u => u.AppName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
