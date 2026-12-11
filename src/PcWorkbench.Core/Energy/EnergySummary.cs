using System.Globalization;

namespace PcWorkbench.Core.Energy;

/// <summary>Totals and plain-words sentences for the Power page, the command bar and the Dashboard.</summary>
public static class EnergySummary
{
    public static double Kwh(IEnumerable<DayEnergy> days) => days.Sum(d => d.TotalWh) / 1000;

    /// <summary>"1.2 kWh", "350 Wh", "18 kWh".</summary>
    public static string FormatEnergy(double wh) =>
        wh < 1000 ? $"{wh:0} Wh" : wh < 10_000 ? $"{wh / 1000:0.0#} kWh" : $"{wh / 1000:0} kWh";

    /// <summary>"$1.23"; null when no price is set.</summary>
    public static string? FormatCost(double wh, double? pricePerKwh, string currency) =>
        pricePerKwh is not > 0 ? null : currency + (wh / 1000 * pricePerKwh.Value).ToString("0.00", CultureInfo.CurrentCulture);

    public static string DefaultCurrency()
    {
        try { return RegionInfo.CurrentRegion.CurrencySymbol; }
        catch (ArgumentException) { return "$"; }
    }

    /// <summary>
    /// Where this month is heading: the average per calendar day so far (counting from the first day with any data, so
    /// a month that started mid-way isn't diluted) times the days in the month. Null with under 2 days of history.
    /// </summary>
    public static double? MonthPaceWh(IReadOnlyList<DayEnergy> allDays, DateTime today)
    {
        var monthStart = new DateTime(today.Year, today.Month, 1);
        var month = allDays.Where(d => d.Day >= monthStart && d.Day <= today.Date).ToList();
        var first = allDays.Where(d => d.Minutes > 0).Select(d => d.Day).DefaultIfEmpty(today.Date).Min();
        var from = first > monthStart ? first : monthStart;
        int elapsed = (today.Date - from).Days + 1;
        if (month.Count == 0 || elapsed < 2) return null;
        // Today isn't over: count it by the share of the day that has passed.
        double daysSoFar = elapsed - 1 + Math.Max(0.1, today.TimeOfDay.TotalDays);
        return month.Sum(d => d.TotalWh) / daysSoFar * DateTime.DaysInMonth(today.Year, today.Month);
    }

    public static IReadOnlyList<(Activity Activity, double Wh, double Share)> Breakdown(IReadOnlyList<DayEnergy> days)
    {
        double total = days.Sum(d => d.TotalWh);
        return [.. new[] { Activity.Gaming, Activity.Working, Activity.Idle }
            .Select(a => (a, Wh: days.Sum(d => d.WhFor(a))))
            .Select(x => (x.a, x.Wh, total > 0 ? x.Wh / total : 0))];
    }

    public static IReadOnlyList<(string Name, double Wh)> TopPrograms(IReadOnlyList<DayEnergy> days, int count = 8) =>
        days.SelectMany(d => d.Programs)
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Wh: g.Sum(kv => kv.Value)))
            .Where(x => x.Wh >= 1)
            .OrderByDescending(x => x.Wh)
            .Take(count)
            .ToList();

    public static string ActivityName(Activity a) => a switch
    {
        Activity.Gaming => "Gaming",
        Activity.Working => "Working",
        _ => "Idle",
    };

    public static string ActivityMeaning(Activity a) => a switch
    {
        Activity.Gaming => "Graphics card busy: games, 3D and video work",
        Activity.Working => "Processor busy: apps, browsing with activity, updates",
        _ => "PC on but quiet",
    };

    /// <summary>"Today about 1.2 kWh (≈ $0.36). This month so far 18 kWh (≈ $5.40), on pace for about $9.10."</summary>
    public static string Headline(IReadOnlyList<DayEnergy> allDays, DateTime today, double? price, string currency)
    {
        var todayDay = allDays.FirstOrDefault(d => d.Day == today.Date);
        if (allDays.All(d => d.Minutes == 0))
            return "No power readings yet. PcWorkbench records them every minute while it's running (in the tray is fine).";
        var monthStart = new DateTime(today.Year, today.Month, 1);
        double monthWh = allDays.Where(d => d.Day >= monthStart).Sum(d => d.TotalWh);
        string Cost(double wh) => FormatCost(wh, price, currency) is { } c ? $" (≈ {c})" : "";

        string text = todayDay is { Minutes: > 0 } t ? $"Today about {FormatEnergy(t.TotalWh)}{Cost(t.TotalWh)}." : "Nothing recorded today yet.";
        text += $" This month so far {FormatEnergy(monthWh)}{Cost(monthWh)}";
        if (MonthPaceWh(allDays, today) is { } pace && pace > monthWh * 1.05)
            text += FormatCost(pace, price, currency) is { } pc ? $", on pace for about {pc}" : $", on pace for about {FormatEnergy(pace)}";
        return text + ".";
    }
}
