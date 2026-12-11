using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PcWorkbench.App.Services;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

/// <summary>One summary card at the top of the Crashes page.</summary>
public sealed record CrashCard(string Label, string Value, string Text, SymbolRegular Icon, bool IsBad);

/// <summary>A group of repeated crashes, with what it means and what to do.</summary>
public sealed partial class CrashGroupItem(CrashGroup group) : ObservableObject
{
    public CrashGroup Group { get; } = group;
    public string Title => Group.Title;
    public string Detail => Group.Detail;
    public string Meaning => Group.Meaning;
    public string Advice => Group.Advice;
    public string LastText => "Last: " + When(Group.Last);
    public bool IsSerious => Group.Kind is CrashKind.BlueScreen or CrashKind.SuddenRestart;
    public bool HasDriver => Group.DriverSearch is not null;
    public string DriverTip => $"Open Drivers, filtered to \"{Group.DriverSearch}\", to update or roll back";
    public bool HasDump => Group.DumpToAnalyze is not null;

    public SymbolRegular Icon => Group.Kind switch
    {
        CrashKind.BlueScreen => SymbolRegular.ErrorCircle24,
        CrashKind.SuddenRestart => SymbolRegular.Power24,
        CrashKind.GraphicsReset => SymbolRegular.Desktop24,
        CrashKind.AppHang => SymbolRegular.HourglassHalf24,
        _ => SymbolRegular.AppGeneric24,
    };

    /// <summary>Each occurrence, newest first: "Tue 8 Dec 21:42 · VIDEO_TDR_FAILURE (0x116) · nvlddmkm.sys".</summary>
    public IReadOnlyList<string> Occurrences => Group.Records.Take(50).Select(r => string.Join("  ·  ", new[]
    {
        When(r.Time),
        r.StopCode is { } c ? (StopCodes.IsKnown(c) ? $"{StopCodes.Lookup(c).Name} ({StopCodes.Hex(c)})" : StopCodes.Hex(c)) : null,
        r.Kind is CrashKind.AppCrash or CrashKind.AppHang ? r.App : null,
        r.Module,
        r.ExceptionCode is { } e ? "error " + e : null,
        r.Kind == CrashKind.SuddenRestart && r.PowerButton ? "power button held" : null,
        r.DumpPath is { } d ? System.IO.Path.GetFileName(d) : null,
    }.Where(s => !string.IsNullOrEmpty(s)))).ToList();

    public string MoreText => Group.Count > 50 ? $"…and {Group.Count - 50} older" : "";

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isAnalyzing;
    [ObservableProperty] private string? _analyzeStatus;

    public static string When(DateTime t)
    {
        var now = DateTime.Now;
        if (t.Date == now.Date) return $"Today {t:HH:mm}";
        if (t.Date == now.Date.AddDays(-1)) return $"Yesterday {t:HH:mm}";
        return t.Year == now.Year ? $"{t:ddd d MMM HH:mm}" : $"{t:d MMM yyyy HH:mm}";
    }
}

/// <summary>Crash explainer: blue screens, sudden restarts, graphics resets and app crashes, in plain words. Read-only.</summary>
public partial class CrashesViewModel : ObservableObject
{
    public const string WinDbgStoreLink = "ms-windows-store://pdp/?ProductId=9PGJGD53TN86";
    private static readonly TimeSpan AnalyzeTimeout = TimeSpan.FromMinutes(8);

    private readonly CrashService _crashes;
    private readonly IServiceProvider _services;

    public CrashesViewModel(CrashService crashes, IServiceProvider services)
    {
        _crashes = crashes;
        _services = services;
        _crashes.Updated += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Apply);
    }

    public IReadOnlyList<string> Periods { get; } = ["This week", "Last 30 days", "Last 90 days"];
    public ObservableCollection<CrashCard> Cards { get; } = [];
    public ObservableCollection<CrashGroupItem> Groups { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty] private string _period = "This week";
    [ObservableProperty] private string _headline = "Reading Windows' crash records…";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isEmpty;
    [ObservableProperty] private string _emptyText = "";
    [ObservableProperty] private string? _debugger;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private bool _showGetDebugger;

    partial void OnPeriodChanged(string value) => Apply();

    public async Task ActivateAsync()
    {
        Debugger ??= await Task.Run(CrashDump.FindDebugger);
        UpdateNote();
        if (_crashes.HasData) Apply();
        await LoadAsync(force: false);
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync(force: true);

    private async Task LoadAsync(bool force)
    {
        IsLoading = true;
        try { await _crashes.RefreshAsync(force); }
        finally { IsLoading = false; }
        Apply();
    }

    private (DateTime Since, string Text) Window() => Period switch
    {
        "Last 30 days" => (DateTime.Now.AddDays(-30), "in the last 30 days"),
        "Last 90 days" => (DateTime.Now.AddDays(-90), "in the last 90 days"),
        _ => (DateTime.Now.AddDays(-7), "this week"),
    };

    private void Apply()
    {
        if (!_crashes.HasData) return;
        var (since, text) = Window();
        var records = _crashes.Since(since);
        var gpu = _crashes.GraphicsDriver;
        var summary = CrashExplainer.Summarize(records, text, gpu);
        Headline = summary.Headline;

        Cards.Clear();
        var bsodGroups = CrashExplainer.Group(records.Where(r => r.Kind == CrashKind.BlueScreen), gpu);
        Cards.Add(new CrashCard("Blue screens", summary.BlueScreens.ToString(),
            summary.BlueScreens == 0 ? "None" : bsodGroups.Count == 1 ? StopCodes.Lookup(bsodGroups[0].Records[0].StopCode ?? 0).Name : $"{bsodGroups.Count} different causes",
            SymbolRegular.ErrorCircle24, summary.BlueScreens > 0));
        Cards.Add(new CrashCard("Sudden restarts", summary.SuddenRestarts.ToString(),
            summary.GraphicsResets > 0 ? $"and {CrashExplainer.Times(summary.GraphicsResets, "graphics reset")}" : "Power loss or freeze",
            SymbolRegular.Power24, summary.SuddenRestarts > 0));
        int apps = summary.AppCrashes + summary.AppHangs;
        var topApp = records.Where(r => r.Kind is CrashKind.AppCrash or CrashKind.AppHang).GroupBy(r => r.DisplayApp)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        Cards.Add(new CrashCard("App crashes", apps.ToString(),
            topApp is null ? "None" : summary.AppHangs > 0 && summary.AppCrashes > 0 ? $"{summary.AppHangs} froze · most: {topApp.Key}" : $"Most: {topApp.Key}",
            SymbolRegular.AppGeneric24, false));
        var s = _crashes.Stability;
        Cards.Add(new CrashCard("Stability (Windows' score)", s is null ? "n/a" : $"{s.Now:0.#} / 10",
            s is null ? "Reliability Monitor has no data" : s.Trend is { } trend ? $"{s.Label}, {trend}" : s.Label,
            SymbolRegular.HeartPulse24, s is { Now: < 7 }));

        var groups = CrashExplainer.Group(records, gpu);
        var expanded = Groups.Where(g => g.IsExpanded).Select(g => g.Group.Key).ToHashSet();
        Groups.Clear();
        foreach (var g in groups) Groups.Add(new CrashGroupItem(g) { IsExpanded = expanded.Contains(g.Key) });

        IsEmpty = Groups.Count == 0;
        int older = _crashes.Records.Count - records.Count;
        EmptyText = older > 0 && Period != "Last 90 days"
            ? $"Nothing crashed {text}. {CrashExplainer.Times(older, "older crash", "older crashes")} in the last 90 days: choose a longer period above."
            : $"Nothing crashed {text}. Windows keeps these records for a few months.";
    }

    private void UpdateNote()
    {
        ShowGetDebugger = IsElevated && Debugger is null;
        Note = !IsElevated
            ? "Restart as administrator to also read crash dump files: older blue screens, and \"Find the cause\" to name the driver behind one."
            : Debugger is null
                ? "To name the exact driver behind a blue screen, install the free Windows debugger (WinDbg) from Microsoft, then press \"Find the cause\"."
                : null;
    }

    [RelayCommand]
    private void ToggleDetails(CrashGroupItem item) => item.IsExpanded = !item.IsExpanded;

    [RelayCommand]
    private void OpenDrivers(CrashGroupItem item)
    {
        if (item.Group.DriverSearch is not { } search) return;
        ((App)Application.Current).ShowMainWindow(typeof(DriversPage));
        _services.GetRequiredService<DriversViewModel>().Search = search;
    }

    [RelayCommand]
    private static void OpenReliabilityMonitor() =>
        Process.Start(new ProcessStartInfo("perfmon.exe", "/rel") { UseShellExecute = true });

    [RelayCommand]
    private static void GetDebugger() =>
        Process.Start(new ProcessStartInfo(WinDbgStoreLink) { UseShellExecute = true });

    /// <summary>Runs the Windows debugger on the newest crash dump of this group to name the driver.</summary>
    [RelayCommand]
    private async Task FindCause(CrashGroupItem item)
    {
        if (item.IsAnalyzing || item.Group.DumpToAnalyze is not { } dump) return;
        Debugger ??= await Task.Run(CrashDump.FindDebugger);
        UpdateNote();
        if (!IsElevated || Debugger is null)
        {
            item.AnalyzeStatus = !IsElevated ? "Needs administrator." : "Install WinDbg first (see the note above).";
            return;
        }
        item.IsAnalyzing = true;
        item.AnalyzeStatus = "Reading the crash dump… the first time can take a few minutes while Windows symbols download.";
        try
        {
            var result = await CrashDump.AnalyzeAsync(Debugger, dump, _crashes.SymbolFolder, AnalyzeTimeout);
            if (result?.Culprit is { } culprit)
            {
                _crashes.Cache.Set(dump, result);
                item.AnalyzeStatus = null;
                await LoadAsync(force: true);   // regroups with the named driver
            }
            else
            {
                item.AnalyzeStatus = "The debugger couldn't name a driver for this crash.";
            }
        }
        catch (OperationCanceledException)
        {
            item.AnalyzeStatus = "The debugger took too long and was stopped. Try again later.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException)
        {
            item.AnalyzeStatus = "Couldn't run the debugger: " + e.Message;
        }
        finally
        {
            item.IsAnalyzing = false;
        }
    }
}
