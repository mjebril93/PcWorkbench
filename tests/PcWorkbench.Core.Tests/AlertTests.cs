using PcWorkbench.Core.Alerts;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.Core.Tests;

public class TempAlertEvaluatorTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 12, 0, 0);
    private readonly AppSettings _settings = new() { CpuLimitC = 85, GpuLimitC = 80, DriveLimitC = 60, SustainSeconds = 10, RepeatMinutes = 15 };
    private readonly TempAlertEvaluator _eval = new();

    private IReadOnlyList<TempAlert> Cpu(int second, float? temp) =>
        _eval.Evaluate(T0.AddSeconds(second), [new TempReading(TempSource.Cpu, "Ryzen", temp)], _settings);

    [Fact]
    public void Short_spike_does_not_alert()
    {
        Assert.Empty(Cpu(0, 95));
        Assert.Empty(Cpu(5, 95));
        Assert.Empty(Cpu(6, 70)); // dropped before 10 s
        Assert.Empty(Cpu(20, 70));
    }

    [Fact]
    public void Sustained_heat_alerts_once_then_stays_quiet()
    {
        Assert.Empty(Cpu(0, 90));
        var alert = Assert.Single(Cpu(10, 91));
        Assert.Equal(91, alert.TempC);
        Assert.Equal(85, alert.LimitC);
        Assert.False(alert.IsReminder);
        for (int s = 11; s < 300; s += 10) Assert.Empty(Cpu(s, 92));
    }

    [Fact]
    public void Reminds_after_repeat_interval_while_still_hot()
    {
        Cpu(0, 90);
        Assert.Single(Cpu(10, 90));
        Assert.Empty(Cpu(10 + 14 * 60, 90));
        var reminder = Assert.Single(Cpu(10 + 15 * 60, 90));
        Assert.True(reminder.IsReminder);
    }

    [Fact]
    public void Rearms_only_after_cooling_below_hysteresis()
    {
        Cpu(0, 90);
        Assert.Single(Cpu(10, 90));
        Cpu(20, 83);                    // just under the limit: not cooled enough
        Cpu(30, 90);
        Assert.Empty(Cpu(45, 90));      // no new alert
        Cpu(60, 79);                    // 85 - 5 = 80 or lower: re-armed
        Cpu(70, 90);
        Assert.Single(Cpu(80, 90));
    }

    [Fact]
    public void Missing_reading_never_alerts_and_resets_timer()
    {
        Assert.Empty(Cpu(0, 90));
        Assert.Empty(Cpu(5, null));
        Assert.Empty(Cpu(12, 90));
        Assert.Empty(Cpu(20, 90));      // only 8 s since it came back
        Assert.Single(Cpu(22, 90));
    }

    [Fact]
    public void Each_source_uses_its_own_limit_and_state()
    {
        var readings = new[]
        {
            new TempReading(TempSource.Cpu, "cpu", 82),     // under 85
            new TempReading(TempSource.Gpu, "gpu", 82),     // over 80
            new TempReading(TempSource.Drive, "ssd A", 65), // over 60
            new TempReading(TempSource.Drive, "ssd B", 40),
        };
        _eval.Evaluate(T0, readings, _settings);
        var alerts = _eval.Evaluate(T0.AddSeconds(10), readings, _settings);
        Assert.Equal([TempSource.Gpu, TempSource.Drive], alerts.Select(a => a.Source));
        Assert.Equal("ssd A", alerts[1].Name);
    }

    [Fact]
    public void Builds_readings_from_snapshot()
    {
        SensorReading T(string n, float? v) => new(n, n, SensorKind.Temperature, v, v, v);
        var snap = new HardwareSnapshot(T0,
        [
            new DeviceReading("c", "Ryzen 5 5600", DeviceKind.Cpu, [T("Core (Tctl/Tdie)", 50)]),
            new DeviceReading("g", "GTX 1080", DeviceKind.Gpu, [T("GPU Core", 55)]),
            new DeviceReading("s", "Samsung 970", DeviceKind.Storage, [T("Temperature", 41), T("Temperature 2", 47)]),
        ], new HeadlineReadings(50, 5, 55, 3));

        var r = TempAlertEvaluator.ReadingsFrom(snap);

        Assert.Equal(new TempReading(TempSource.Cpu, "Ryzen 5 5600", 50), r[0]);
        Assert.Equal(new TempReading(TempSource.Gpu, "GTX 1080", 55), r[1]);
        Assert.Equal(new TempReading(TempSource.Drive, "Samsung 970", 41), r[2]);
    }
}

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Defaults_when_missing_then_round_trips()
    {
        var store = new SettingsStore(_dir);
        Assert.Equal(85, store.Current.CpuLimitC);

        AppSettings? notified = null;
        store.Changed += (_, s) => notified = s;
        store.Update(s => { s.CpuLimitC = 90; s.AlertsEnabled = false; });

        Assert.Equal(90, notified!.CpuLimitC);
        var reloaded = new SettingsStore(_dir).Current;
        Assert.Equal(90, reloaded.CpuLimitC);
        Assert.False(reloaded.AlertsEnabled);
    }

    [Fact]
    public void Broken_file_falls_back_to_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ not json");
        Assert.Equal(60, new SettingsStore(_dir).Current.DriveLimitC);
    }
}

public class RestorePointClassifyTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 20, 0, 0);
    private static PcWorkbench.Core.Recovery.RestorePoint P(int seq, double hoursAgo) => new(seq, "x", Now.AddHours(-hoursAgo));

    [Fact]
    public void New_sequence_means_created() =>
        Assert.Equal(PcWorkbench.Core.Recovery.RestorePointStatus.Created,
            PcWorkbench.Core.Recovery.RestorePointService.Classify(0, P(5, 30), P(6, 0), Now).Status);

    [Fact]
    public void Same_point_from_today_means_recent_exists_and_is_covered()
    {
        var r = PcWorkbench.Core.Recovery.RestorePointService.Classify(0, P(5, 3), P(5, 3), Now);
        Assert.Equal(PcWorkbench.Core.Recovery.RestorePointStatus.RecentExists, r.Status);
        Assert.True(r.IsCovered);
    }

    [Fact]
    public void Success_code_but_nothing_new_and_old_point_means_protection_off()
    {
        var r = PcWorkbench.Core.Recovery.RestorePointService.Classify(0, P(5, 72), P(5, 72), Now);
        Assert.Equal(PcWorkbench.Core.Recovery.RestorePointStatus.ProtectionOff, r.Status);
        Assert.False(r.IsCovered);
        Assert.Equal(PcWorkbench.Core.Recovery.RestorePointStatus.ProtectionOff,
            PcWorkbench.Core.Recovery.RestorePointService.Classify(0, null, null, Now).Status);
    }

    [Fact]
    public void Drive_alert_uses_composite_temperature_not_the_hot_controller_sensor()
    {
        static SensorReading T(string name, float v) => new(name, name, SensorKind.Temperature, v, v, v);
        var samsung = new DeviceReading("nvme0", "Samsung SSD 970 EVO Plus 1TB", DeviceKind.Storage,
            [T("Temperature 2", 84), T("Composite Temperature", 46)]);
        Assert.Equal(46, DriveTemperature.Main(samsung));
        var plain = new DeviceReading("sata0", "HDD", DeviceKind.Storage, [T("Temperature", 38)]);
        Assert.Equal(38, DriveTemperature.Main(plain));
        var older = new DeviceReading("nvme1", "Old", DeviceKind.Storage, [T("Temperature", 50), T("Temperature 2", 70)]);
        Assert.Equal(50, DriveTemperature.Main(older));
    }
}
