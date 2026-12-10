using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Battery;

public sealed record BatteryInfo(
    string Name,
    string? Manufacturer,
    string? Chemistry,
    long? DesignCapacityMWh,
    long? FullChargeCapacityMWh,
    long? RemainingCapacityMWh,
    int? CycleCount,
    int? ChargePercent,
    bool? PluggedIn,
    bool? Charging,
    int? RateMW,           // positive while charging, negative while discharging
    TimeSpan? RunTimeLeft)
{
    /// <summary>How much of its original capacity the battery has lost (0 = like new).</summary>
    public double? WearPercent => BatteryMath.Wear(DesignCapacityMWh, FullChargeCapacityMWh);

    public double? HealthPercent => WearPercent is double w ? 100 - w : null;
}

public static class BatteryMath
{
    public static double? Wear(long? design, long? fullCharge)
    {
        if (design is not > 0 || fullCharge is not > 0) return null;
        return Math.Clamp((1 - (double)fullCharge.Value / design.Value) * 100, 0, 100);
    }
}

public interface IBatteryService
{
    bool HasBattery { get; }
    IReadOnlyList<BatteryInfo> GetBatteries();
}

/// <summary>Reads Win32_Battery plus the ACPI battery classes in root\wmi (design/full capacity, cycles, live rate).</summary>
public sealed class BatteryService : IBatteryService
{
    private readonly Lazy<bool> _hasBattery = new(() =>
        Wmi.Query(@"root\cimv2", "SELECT Name FROM Win32_Battery", _ => true).Count > 0);

    public bool HasBattery => _hasBattery.Value;

    public IReadOnlyList<BatteryInfo> GetBatteries()
    {
        var basic = Wmi.Query(@"root\cimv2", "SELECT Name, EstimatedChargeRemaining, EstimatedRunTime, BatteryStatus FROM Win32_Battery",
            o => (Name: o.Str("Name") ?? "Battery", Charge: o.Get<int>("EstimatedChargeRemaining"),
                  RunMinutes: o.Get<int>("EstimatedRunTime"), Status: o.Get<ushort>("BatteryStatus")));
        if (basic.Count == 0) return [];

        // root\wmi rows are per battery, matched by order (InstanceName). Most laptops have exactly one.
        var stat = Wmi.Query(@"root\wmi", "SELECT * FROM BatteryStaticData",
            o => (Design: o.Get<long>("DesignedCapacity"), Maker: o.Str("ManufactureName"), Chem: Chemistry(o.Get<uint>("Chemistry"))));
        var full = Wmi.Query(@"root\wmi", "SELECT * FROM BatteryFullChargedCapacity", o => o.Get<long>("FullChargedCapacity"));
        var cycles = Wmi.Query(@"root\wmi", "SELECT * FROM BatteryCycleCount", o => o.Get<int>("CycleCount"));
        var status = Wmi.Query(@"root\wmi", "SELECT * FROM BatteryStatus",
            o => (Remaining: o.Get<long>("RemainingCapacity"), Online: o.Get<bool>("PowerOnline"), Charging: o.Get<bool>("Charging"),
                  ChargeRate: o.Get<int>("ChargeRate"), DischargeRate: o.Get<int>("DischargeRate")));

        var list = new List<BatteryInfo>();
        for (int i = 0; i < basic.Count; i++)
        {
            var b = basic[i];
            var s = i < stat.Count ? stat[i] : default;
            var st = i < status.Count ? status[i] : default;
            int? rate = st.Charging == true ? st.ChargeRate : st.DischargeRate is int d && d > 0 ? -d : null;
            // Win32_Battery reports 71582788 minutes when the value is unknown (e.g. while charging).
            TimeSpan? runTime = b.RunMinutes is int m && m > 0 && m < 10000 ? TimeSpan.FromMinutes(m) : null;
            list.Add(new BatteryInfo(
                b.Name, s.Maker, s.Chem, s.Design,
                i < full.Count ? full[i] : null,
                st.Remaining,
                i < cycles.Count && cycles[i] is > 0 ? cycles[i] : null,
                b.Charge,
                st.Online,
                st.Charging,
                rate,
                runTime));
        }
        return list;
    }

    private static string? Chemistry(uint? code)
    {
        if (code is not uint c || c == 0) return null;
        // Four ASCII characters packed little-endian, e.g. "LION", "LiP ".
        var chars = BitConverter.GetBytes(c).Select(x => (char)x).Where(ch => ch is >= ' ' and <= '~').ToArray();
        string text = new string(chars).Trim();
        return text.ToUpperInvariant() switch
        {
            "LION" or "LI-I" => "Lithium-ion",
            "LIP" or "LIPO" => "Lithium polymer",
            "NIMH" => "Nickel-metal hydride",
            "" => null,
            _ => text,
        };
    }
}
