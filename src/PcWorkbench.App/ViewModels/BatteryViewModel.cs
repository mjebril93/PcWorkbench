using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using PcWorkbench.Core.Battery;

namespace PcWorkbench.App.ViewModels;

public sealed class BatteryCard
{
    public BatteryCard(BatteryInfo b)
    {
        Name = b.Manufacturer is null ? b.Name : $"{b.Name} · {b.Manufacturer}";
        Chemistry = b.Chemistry ?? "";
        ChargePercent = b.ChargePercent ?? 0;
        ChargeText = b.ChargePercent is int c ? $"{c}%" : "–";
        State = b.Charging == true ? "Charging" : b.PluggedIn == true ? "Plugged in" : b.PluggedIn == false ? "On battery" : "";
        if (b.RunTimeLeft is TimeSpan t && b.PluggedIn != true) State += $" · about {(int)t.TotalHours}h {t.Minutes}m left";

        HealthText = b.HealthPercent is double h ? $"{h:0}%" : "n/a";
        HealthBrush = b.HealthPercent switch
        {
            null => Brush("TextFillColorSecondaryBrush"),
            >= 80 => Brush("SystemFillColorSuccessBrush"),
            >= 60 => Brush("SystemFillColorCautionBrush"),
            _ => Brush("SystemFillColorCriticalBrush"),
        };
        HealthHint = b.HealthPercent switch
        {
            null => "Windows didn't report the battery's capacities.",
            >= 80 => "Holds most of its original charge.",
            >= 60 => "Noticeably worn: expect shorter battery life.",
            _ => "Heavily worn: consider replacing the battery.",
        };

        var stats = new List<Stat>
        {
            new("Original capacity", Wh(b.DesignCapacityMWh)),
            new("Full charge now", Wh(b.FullChargeCapacityMWh)),
            new("Wear", b.WearPercent is double w ? $"{w:0.#}%" : "–"),
            new("Charge cycles", b.CycleCount is int cy ? $"{cy:N0}" : "–"),
        };
        if (b.RateMW is int r && r != 0) stats.Add(new(r > 0 ? "Charging at" : "Using", $"{Math.Abs(r) / 1000.0:0.0} W"));
        if (b.RemainingCapacityMWh is long rem) stats.Add(new("Energy left", Wh(rem)));
        Stats = stats;
    }

    public string Name { get; }
    public string Chemistry { get; }
    public double ChargePercent { get; }
    public string ChargeText { get; }
    public string State { get; }
    public string HealthText { get; }
    public Brush? HealthBrush { get; }
    public string HealthHint { get; }
    public IReadOnlyList<Stat> Stats { get; }

    private static string Wh(long? mWh) => mWh is long v && v > 0 ? $"{v / 1000.0:0.0} Wh" : "–";
    private static Brush? Brush(string key) => Application.Current?.TryFindResource(key) as Brush;
}

public partial class BatteryViewModel : ObservableObject
{
    private readonly IBatteryService _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };

    public ObservableCollection<BatteryCard> Batteries { get; } = [];
    [ObservableProperty] private bool _noBattery;

    public BatteryViewModel(IBatteryService service)
    {
        _service = service;
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public async Task ActivateAsync()
    {
        await RefreshAsync();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    private async Task RefreshAsync()
    {
        var list = await Task.Run(_service.GetBatteries);
        Batteries.Clear();
        foreach (var b in list) Batteries.Add(new BatteryCard(b));
        NoBattery = list.Count == 0;
    }
}
