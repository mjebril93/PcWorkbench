using System.IO;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>
/// Turns each Timeline minute into energy (measured CPU and graphics card power plus an estimate for the rest of the
/// PC) and adds it to the daily totals. Runs whenever the Timeline records, so in the tray too.
/// </summary>
public sealed class EnergyRecorder : IDisposable
{
    private readonly TimelineRecorder _timeline;
    private readonly ISettingsStore _settings;
    private readonly IBatteryService _batteries;

    public EnergyRecorder(TimelineRecorder timeline, ISettingsStore settings, IBatteryService batteries)
    {
        _timeline = timeline;
        _settings = settings;
        _batteries = batteries;
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench");
        Store = new EnergyStore(Path.Combine(folder, "energy.json"));
    }

    public EnergyStore Store { get; }
    public MinuteEnergy? Last { get; private set; }
    public event EventHandler<MinuteEnergy>? Recorded;

    public bool IsLaptop => _batteries.HasBattery;

    public PowerSetup Setup
    {
        get
        {
            var s = _settings.Current;
            return new PowerSetup(IsLaptop, s.RestOfPcWatts, s.MonitorWatts);
        }
    }

    public double? Price => _settings.Current.ElectricityPrice;
    public string Currency => _settings.Current.Currency ?? EnergySummary.DefaultCurrency();

    public void Start() => _timeline.Recorded += OnMinute;

    private void OnMinute(object? sender, TimelineSample sample)
    {
        var m = EnergyModel.Minute(sample, Setup, BatteryWatts());
        Store.Add(m);
        Last = m;
        Recorded?.Invoke(this, m);
    }

    /// <summary>A laptop running on battery reports its whole power draw; plugged in, it doesn't.</summary>
    private double? BatteryWatts()
    {
        if (!_batteries.HasBattery) return null;
        try
        {
            var b = _batteries.GetBatteries();
            if (b.Count == 0 || b.Any(x => x.PluggedIn != false)) return null;
            int mw = b.Sum(x => x.RateMW is < 0 ? -x.RateMW.Value : 0);
            return mw > 0 ? mw / 1000.0 : null;
        }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Watts now: from live sensors when they're running, else the last minute.</summary>
    public double? NowWatts(PcWorkbench.Core.Hardware.HardwareSnapshot hw)
    {
        if (DateTime.Now - hw.Timestamp < TimeSpan.FromSeconds(10) && hw.Headline.CpuLoad is not null)
        {
            var h = hw.Headline;
            var s = new TimelineSample(DateTime.Now, h.CpuTemp, h.CpuLoad, h.GpuTemp, h.GpuLoad, null, null, null, [], h.CpuPower, h.GpuPower);
            return EnergyModel.Minute(s, Setup, BatteryWatts()).Watts;
        }
        return Last?.Watts;
    }

    public void Dispose()
    {
        _timeline.Recorded -= OnMinute;
        Store.Save();
    }
}
