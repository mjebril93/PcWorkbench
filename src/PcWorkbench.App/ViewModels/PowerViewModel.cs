using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.ViewModels;

/// <summary>One day's bar: heights in pixels for each activity, stacked.</summary>
public sealed record DayBar(string Label, double GamingHeight, double WorkingHeight, double IdleHeight, string Tooltip, bool IsToday);

public sealed record ActivityRow(string Name, string Meaning, string Energy, string? Cost, double Share, string Percent, string Color);

public sealed record ProgramEnergyRow(string Name, string Energy, string? Cost, double Share);

/// <summary>Power and electricity cost: energy per day, cost at the user's price, and what it went on.</summary>
public partial class PowerViewModel : ObservableObject
{
    public const double ChartHeight = 120;
    public const string Week = "Last 7 days", Month = "This month", Year = "Last 12 months";
    private const string GamingColor = "#FF8B5CF6", WorkingColor = "#FF3B82F6", IdleColor = "#FF64748B";

    private readonly EnergyRecorder _recorder;
    private readonly ISettingsStore _settings;
    private readonly IHardwareMonitorService _monitor;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _loading;

    public PowerViewModel(EnergyRecorder recorder, ISettingsStore settings, IHardwareMonitorService monitor)
    {
        _recorder = recorder;
        _settings = settings;
        _monitor = monitor;
        _timer.Tick += (_, _) => UpdateNow();
        _recorder.Recorded += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
    }

    public IReadOnlyList<string> Periods { get; } = [Week, Month, Year];
    public ObservableCollection<DayBar> Bars { get; } = [];
    public ObservableCollection<ActivityRow> Activities { get; } = [];
    public ObservableCollection<ProgramEnergyRow> Programs { get; } = [];
    public string GamingBrush => GamingColor;
    public string WorkingBrush => WorkingColor;
    public string IdleBrush => IdleColor;

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _nowWatts = "–";
    [ObservableProperty] private string _nowText = "";
    [ObservableProperty] private string _todayEnergy = "–";
    [ObservableProperty] private string _todayText = "";
    [ObservableProperty] private string _monthEnergy = "–";
    [ObservableProperty] private string _monthText = "";
    [ObservableProperty] private string _lastMonthEnergy = "–";
    [ObservableProperty] private string _lastMonthText = "";
    [ObservableProperty] private string _period = Week;
    [ObservableProperty] private string _periodTotal = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private bool _hasPrograms;

    // Settings, as text so half-typed numbers don't fight the user.
    [ObservableProperty] private string _price = "";
    [ObservableProperty] private string _currency = "";
    [ObservableProperty] private string _monitorWatts = "";
    [ObservableProperty] private string _restWatts = "";
    [ObservableProperty] private string _restPlaceholder = "";
    [ObservableProperty] private bool _needsPrice;

    partial void OnPeriodChanged(string value) => Refresh();
    partial void OnPriceChanged(string value) => Save(s => s.ElectricityPrice = ParsePositive(value));
    partial void OnCurrencyChanged(string value) => Save(s => s.Currency = string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    partial void OnMonitorWattsChanged(string value) => Save(s => s.MonitorWatts = ParsePositive(value) ?? 0);
    partial void OnRestWattsChanged(string value) => Save(s => s.RestOfPcWatts = ParsePositive(value));

    public void Activate()
    {
        _loading = true;
        var s = _settings.Current;
        Price = s.ElectricityPrice?.ToString(CultureInfo.CurrentCulture) ?? "";
        Currency = s.Currency ?? EnergySummary.DefaultCurrency();
        MonitorWatts = s.MonitorWatts > 0 ? s.MonitorWatts.ToString(CultureInfo.CurrentCulture) : "";
        RestWatts = s.RestOfPcWatts?.ToString(CultureInfo.CurrentCulture) ?? "";
        RestPlaceholder = $"Auto ({new PowerSetup(_recorder.IsLaptop).RestWatts:0})";
        _loading = false;

        _monitor.Acquire();
        Refresh();
        UpdateNow();
        _timer.Start();
    }

    public void Deactivate()
    {
        _timer.Stop();
        _monitor.Release();
        _recorder.Store.Save();
    }

    private void Save(Action<AppSettings> change)
    {
        if (_loading) return;
        _settings.Update(change);
        Refresh();
    }

    private static double? ParsePositive(string text) =>
        double.TryParse(text.Trim().TrimStart('$', '€', '£'), NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && v > 0 ? v : null;

    private void UpdateNow()
    {
        var w = _recorder.NowWatts(_monitor.Latest);
        NowWatts = w is { } v ? $"{v:0} W" : "–";
        var price = _recorder.Price;
        NowText = w is null ? "waiting for sensors"
            : price is > 0 ? $"≈ {EnergySummary.FormatCost(w.Value, price, _recorder.Currency)} an hour at this rate"   // W for 1 h = W Wh
            : "whole PC, right now";
    }

    [RelayCommand]
    private void Refresh()
    {
        var today = DateTime.Now;
        var all = _recorder.Store.Days(today.Date.AddDays(-EnergyStore.KeepDays));
        double? price = _recorder.Price;
        string cur = _recorder.Currency;
        NeedsPrice = price is not > 0;
        HasData = all.Any(d => d.Minutes > 0);
        Summary = EnergySummary.Headline(all, today, price, cur);

        string? Cost(double wh) => EnergySummary.FormatCost(wh, price, cur);
        var todayDay = all.FirstOrDefault(d => d.Day == today.Date);
        TodayEnergy = EnergySummary.FormatEnergy(todayDay?.TotalWh ?? 0);
        TodayText = (Cost(todayDay?.TotalWh ?? 0) is { } tc ? $"≈ {tc}  ·  " : "") + $"{Hours(todayDay?.Minutes ?? 0)} recorded";

        var monthStart = new DateTime(today.Year, today.Month, 1);
        var month = all.Where(d => d.Day >= monthStart).ToList();
        double monthWh = month.Sum(d => d.TotalWh);
        MonthEnergy = EnergySummary.FormatEnergy(monthWh);
        var pace = EnergySummary.MonthPaceWh(all, today);
        MonthText = (Cost(monthWh) is { } mc ? $"≈ {mc}" : "so far")
                    + (pace is { } p && p > monthWh * 1.05 ? $"  ·  heading for {Cost(p) ?? EnergySummary.FormatEnergy(p)}" : "");

        var lastStart = monthStart.AddMonths(-1);
        var last = all.Where(d => d.Day >= lastStart && d.Day < monthStart).ToList();
        LastMonthEnergy = last.Count > 0 ? EnergySummary.FormatEnergy(last.Sum(d => d.TotalWh)) : "–";
        LastMonthText = last.Count > 0 ? (Cost(last.Sum(d => d.TotalWh)) is { } lc ? $"≈ {lc}  ·  " : "") + lastStart.ToString("MMMM", CultureInfo.CurrentCulture)
            : "no data yet";

        // Bars: the last 14 days.
        var byDate = all.ToDictionary(d => d.Date);
        var days = Enumerable.Range(0, 14).Select(i => today.Date.AddDays(i - 13))
            .Select(d => (Date: d, Day: byDate.GetValueOrDefault(EnergyStore.Key(d)))).ToList();
        double max = Math.Max(1, days.Max(d => d.Day?.TotalWh ?? 0));
        Bars.Clear();
        foreach (var (date, d) in days)
        {
            double scale = ChartHeight / max;
            string tip = d is null || d.Minutes == 0 ? $"{date:dddd d MMM}: nothing recorded"
                : $"{date:dddd d MMM}: {EnergySummary.FormatEnergy(d.TotalWh)}{(Cost(d.TotalWh) is { } c ? $" (≈ {c})" : "")}\n"
                  + $"Gaming {EnergySummary.FormatEnergy(d.GamingWh)}, working {EnergySummary.FormatEnergy(d.WorkingWh)}, idle {EnergySummary.FormatEnergy(d.IdleWh)}\n"
                  + $"{Hours(d.Minutes)} recorded";
            Bars.Add(new DayBar(date == today.Date ? "Today" : date.ToString("ddd d", CultureInfo.CurrentCulture),
                (d?.GamingWh ?? 0) * scale, (d?.WorkingWh ?? 0) * scale, (d?.IdleWh ?? 0) * scale, tip, date == today.Date));
        }

        // Breakdown and programs for the chosen period.
        var from = Period switch { Month => monthStart, Year => today.Date.AddDays(-365), _ => today.Date.AddDays(-6) };
        var period = all.Where(d => d.Day >= from).ToList();
        double total = period.Sum(d => d.TotalWh);
        PeriodTotal = $"{EnergySummary.FormatEnergy(total)}{(Cost(total) is { } pc ? $" (≈ {pc})" : "")} over {Hours(period.Sum(d => d.Minutes))}";
        Activities.Clear();
        foreach (var (a, wh, share) in EnergySummary.Breakdown(period))
            Activities.Add(new ActivityRow(EnergySummary.ActivityName(a), EnergySummary.ActivityMeaning(a), EnergySummary.FormatEnergy(wh), Cost(wh),
                share, $"{share * 100:0}%", a switch { Activity.Gaming => GamingColor, Activity.Working => WorkingColor, _ => IdleColor }));

        Programs.Clear();
        var top = EnergySummary.TopPrograms(period);
        double topMax = top.Count > 0 ? top[0].Wh : 1;
        foreach (var (name, wh) in top)
            Programs.Add(new ProgramEnergyRow(PcWorkbench.Core.Privacy.PrivacyRadar.TidyExeName(System.IO.Path.GetFileNameWithoutExtension(name)),
                EnergySummary.FormatEnergy(wh), Cost(wh), wh / topMax));
        HasPrograms = Programs.Count > 0;

        int minutes = period.Sum(d => d.Minutes), measured = period.Sum(d => d.MeasuredMinutes);
        Note = (minutes == 0 ? "" : measured >= minutes * 0.9
                   ? "Processor and graphics card power are measured by their sensors; "
                   : measured > 0 ? $"Sensors measured {measured * 100 / minutes}% of the time, the rest is estimated from how busy the PC was; "
                   : "No power sensors were readable (run as administrator for the processor's), so this is estimated from how busy the PC was; ")
               + "the rest of the PC and power supply losses are estimated, so treat these as \"about\". "
               + "Only time while PcWorkbench is running (the tray is fine) is counted. Programs share out the processor's energy by how much they used it.";
    }

    private static string Hours(int minutes) =>
        minutes < 60 ? $"{minutes} min" : minutes < 600 ? $"{minutes / 60.0:0.#} h" : $"{minutes / 60} h";
}
