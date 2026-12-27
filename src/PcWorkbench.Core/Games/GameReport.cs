using PcWorkbench.Core.Hardware;

namespace PcWorkbench.Core.Games;

/// <summary>A background program's share of the processor during a game.</summary>
public sealed record BackgroundApp(string Name, double Cpu);

/// <summary>One reading during a game (every couple of seconds). Fps is null without administrator rights or for games Windows can't trace.</summary>
public sealed record GameSample(
    DateTime Time,
    float? CpuTemp, float? GpuTemp,
    float? CpuLoad, float? GpuLoad,
    float? CpuClock, float? GpuClock,
    float? CpuWatts, float? GpuWatts,
    double? Fps,
    IReadOnlyList<BackgroundApp> Background);

/// <summary>A point on the report's chart (one per ~10 seconds).</summary>
public sealed record ChartPoint(double Minutes, float? CpuTemp, float? GpuTemp, double? Fps);

/// <summary>The finished report for one game session.</summary>
public sealed class GameReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public required string Name { get; set; }
    public required string Path { get; set; }
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool AutoDetected { get; set; }

    public float? CpuTempAvg { get; set; }
    public float? CpuTempMax { get; set; }
    public float? GpuTempAvg { get; set; }
    public float? GpuTempMax { get; set; }
    public float? CpuLoadAvg { get; set; }
    public float? GpuLoadAvg { get; set; }

    public double? AvgFps { get; set; }
    public double? LowFps { get; set; }     // 1% low
    public int Stutters { get; set; }
    public long Frames { get; set; }

    public int CpuThrottleSeconds { get; set; }
    public int GpuThrottleSeconds { get; set; }
    public double EnergyWh { get; set; }

    /// <summary>What the PC ran on then (null in reports from before 1.5), to explain later changes.</summary>
    public string? GraphicsDriver { get; set; }
    public string? WindowsBuild { get; set; }

    public List<BackgroundApp> Background { get; set; } = [];
    public List<string> Findings { get; set; } = [];
    public List<ChartPoint> Chart { get; set; } = [];

    public TimeSpan Duration => End - Start;
    public bool Throttled => CpuThrottleSeconds >= 60 || GpuThrottleSeconds >= 60;
}

/// <summary>
/// Frame times without keeping every frame: a histogram in 0.1 ms steps (up to 1 s), enough for the average,
/// the 1% low and stutters over hours of play.
/// </summary>
public sealed class FrameStats
{
    private const double Step = 0.1, MaxMs = 1000;
    private readonly int[] _buckets = new int[(int)(MaxMs / Step) + 1];
    private readonly List<double> _recent = [];   // for the running median used to spot stutters
    public long Frames { get; private set; }
    public double TotalMs { get; private set; }
    public int Stutters { get; private set; }

    public void Add(double frameMs)
    {
        if (frameMs <= 0 || double.IsNaN(frameMs)) return;
        Frames++;
        TotalMs += Math.Min(frameMs, 5000);   // a long pause (loading, alt-tab) doesn't wreck the average
        _buckets[(int)Math.Min(MaxMs / Step, frameMs / Step)]++;

        // A stutter: a frame that takes 2.5× the recent typical frame and is visibly long (over 50 ms).
        double median = Median();
        if (_recent.Count >= 30 && frameMs > 50 && frameMs > median * 2.5 && frameMs < 2000) Stutters++;
        _recent.Add(frameMs);
        if (_recent.Count > 120) _recent.RemoveAt(0);
    }

    private double Median()
    {
        if (_recent.Count == 0) return 0;
        var sorted = _recent.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    public double? AverageFps => Frames < 10 || TotalMs <= 0 ? null : Frames * 1000.0 / TotalMs;

    /// <summary>1% low: the frame rate of the slowest 1% of frames (from the 99th percentile frame time).</summary>
    public double? LowFps
    {
        get
        {
            if (Frames < 100) return null;
            long target = (long)Math.Floor(Frames * 0.99) + 1, seen = 0;   // the first of the slowest 1%
            for (int i = 0; i < _buckets.Length; i++)
            {
                seen += _buckets[i];
                if (seen >= target) return 1000.0 / Math.Max(Step, (i + 1) * Step);
            }
            return null;
        }
    }
}

/// <summary>Builds a <see cref="GameReport"/> from the samples of one session.</summary>
public static class GameReportBuilder
{
    public const float CpuHot = 90, GpuHot = 83;

    public static GameReport Build(string name, string path, bool auto, IReadOnlyList<GameSample> samples, FrameStats? frames,
        double energyWh, double? pricePerKwh = null, string currency = "$")
    {
        var r = new GameReport
        {
            Name = name, Path = path, AutoDetected = auto,
            Start = samples.Count > 0 ? samples[0].Time : DateTime.Now,
            End = samples.Count > 0 ? samples[^1].Time : DateTime.Now,
            CpuTempAvg = Avg(samples, s => s.CpuTemp), CpuTempMax = Max(samples, s => s.CpuTemp),
            GpuTempAvg = Avg(samples, s => s.GpuTemp), GpuTempMax = Max(samples, s => s.GpuTemp),
            CpuLoadAvg = Avg(samples, s => s.CpuLoad), GpuLoadAvg = Avg(samples, s => s.GpuLoad),
            EnergyWh = Math.Round(energyWh, 1),
        };
        if (frames is not null)
        {
            r.AvgFps = Round(frames.AverageFps);
            r.LowFps = Round(frames.LowFps);
            r.Stutters = frames.Stutters;
            r.Frames = frames.Frames;
        }
        else if (samples.Any(s => s.Fps is not null))
        {
            r.AvgFps = Round(samples.Where(s => s.Fps is not null).Average(s => s.Fps!.Value));
        }

        r.CpuThrottleSeconds = ThrottleSeconds(samples, s => s.CpuTemp, s => s.CpuClock, s => s.CpuLoad, CpuHot, minLoad: 20);
        r.GpuThrottleSeconds = ThrottleSeconds(samples, s => s.GpuTemp, s => s.GpuClock, s => s.GpuLoad, GpuHot, minLoad: 70);

        r.Background = samples.SelectMany(s => s.Background)
            .GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BackgroundApp(g.Key, Math.Round(g.Sum(b => b.Cpu) / Math.Max(1, samples.Count), 1)))
            .Where(b => b.Cpu >= 1)
            .OrderByDescending(b => b.Cpu).Take(5).ToList();

        r.Chart = Chart(samples);
        r.Findings = Findings(r, pricePerKwh, currency);
        return r;
    }

    /// <summary>
    /// Thermal throttling: hot, working, and the clock well below what the chip ran at for most of the session.
    /// Counts the time between samples that match.
    /// </summary>
    public static int ThrottleSeconds(IReadOnlyList<GameSample> samples, Func<GameSample, float?> temp, Func<GameSample, float?> clock,
        Func<GameSample, float?> load, float hot, float minLoad)
    {
        var clocks = samples.Select(clock).Where(c => c is > 0).Select(c => c!.Value).Order().ToList();
        if (clocks.Count < 5) return 0;
        float typical = clocks[(int)(clocks.Count * 0.9)];
        double seconds = 0;
        for (int i = 1; i < samples.Count; i++)
        {
            var s = samples[i];
            if (temp(s) >= hot && load(s) >= minLoad && clock(s) is { } c and > 0 && c < typical * 0.85)
                seconds += Math.Min(10, (s.Time - samples[i - 1].Time).TotalSeconds);
        }
        return (int)seconds;
    }

    private static List<ChartPoint> Chart(IReadOnlyList<GameSample> samples)
    {
        if (samples.Count == 0) return [];
        var start = samples[0].Time;
        // About 10-second points, but never more than 400 so long sessions stay small.
        double span = (samples[^1].Time - start).TotalSeconds;
        double step = Math.Max(10, span / 400);
        return samples.GroupBy(s => (int)((s.Time - start).TotalSeconds / step))
            .Select(g => new ChartPoint(Math.Round(g.Key * step / 60, 2), Avg(g, s => s.CpuTemp), Avg(g, s => s.GpuTemp),
                g.Any(s => s.Fps is not null) ? Math.Round(g.Where(s => s.Fps is not null).Average(s => s.Fps!.Value), 1) : null))
            .ToList();
    }

    public static List<string> Findings(GameReport r, double? price, string currency)
    {
        var list = new List<string>();
        if (r.AvgFps is { } fps)
        {
            string low = r.LowFps is { } l ? $", 1% lows {l:0} FPS" : "";
            string stutter = r.Stutters switch { 0 => ", no stutters", 1 => ", 1 stutter", var n => $", {n} stutters" };
            list.Add($"Averaged {fps:0} FPS{low}{(r.Frames >= 100 ? stutter : "")}.");
        }

        string temps = string.Join(", ", new[]
        {
            r.CpuTempMax is { } c ? $"processor {c:0} °C" : null,
            r.GpuTempMax is { } g ? $"graphics card {g:0} °C" : null,
        }.Where(x => x is not null));
        if (r.GpuThrottleSeconds >= 60)
            list.Add($"The graphics card got hot ({r.GpuTempMax:0} °C) and slowed itself down for {Minutes(r.GpuThrottleSeconds)}: thermal throttling. Cleaning dust or better airflow helps.");
        if (r.CpuThrottleSeconds >= 60)
            list.Add($"The processor got hot ({r.CpuTempMax:0} °C) and slowed itself down for {Minutes(r.CpuThrottleSeconds)}: thermal throttling. Check the cooler and dust.");
        if (!r.Throttled && temps.Length > 0)
            list.Add(r.CpuTempMax >= CpuHot || r.GpuTempMax >= GpuHot
                ? $"Ran hot (peaks: {temps}) but didn't slow down."
                : $"Stayed cool (peaks: {temps}), no throttling.");

        if (r.GpuLoadAvg is { } gpu)
        {
            if (gpu >= 90) list.Add($"The graphics card was the limit: busy {gpu:0}% of the time.");
            else if (gpu < 65 && r.AvgFps is not null)
                list.Add($"The graphics card was only busy {gpu:0}% of the time, so the processor, the game itself or a frame limit (V-Sync, FPS cap) held it back.");
        }

        foreach (var b in r.Background.Where(b => b.Cpu >= 3).Take(2))
            list.Add($"{AppName(b.Name)} used {b.Cpu:0}% of the processor in the background.");

        if (r.EnergyWh > 0)
        {
            string cost = Energy.EnergySummary.FormatCost(r.EnergyWh, price, currency) is { } c2 ? $" (≈ {c2})" : "";
            list.Add($"Used about {Energy.EnergySummary.FormatEnergy(r.EnergyWh)}{cost}.");
        }
        return list;
    }

    /// <summary>One line for the notification: "2 h 10 min, 72 FPS, graphics card peaked at 83 °C, no throttling".</summary>
    public static string Headline(GameReport r)
    {
        var parts = new List<string> { Duration(r.Duration) };
        if (r.AvgFps is { } f) parts.Add($"{f:0} FPS" + (r.LowFps is { } l ? $" (1% low {l:0})" : ""));
        if (r.GpuTempMax is { } g) parts.Add($"graphics card peaked at {g:0} °C");
        else if (r.CpuTempMax is { } c) parts.Add($"processor peaked at {c:0} °C");
        parts.Add(r.Throttled ? "slowed down by heat" : "no throttling");
        return string.Join(", ", parts);
    }

    /// <summary>"chrome.exe" → "Chrome".</summary>
    public static string AppName(string exe)
    {
        string n = Privacy.PrivacyRadar.TidyExeName(System.IO.Path.GetFileNameWithoutExtension(exe));
        return n.Length == 0 ? exe : char.ToUpperInvariant(n[0]) + n[1..];
    }

    public static string Duration(TimeSpan t) =>
        t.TotalMinutes < 1 ? $"{t.Seconds} s" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";

    private static string Minutes(int seconds) => seconds < 120 ? "about a minute" : $"{seconds / 60} min";

    private static float? Avg(IEnumerable<GameSample> s, Func<GameSample, float?> f)
    {
        var v = s.Select(f).Where(x => x is not null).ToList();
        return v.Count == 0 ? null : MathF.Round(v.Average(x => x!.Value), 1);
    }

    private static float? Max(IEnumerable<GameSample> s, Func<GameSample, float?> f) => s.Select(f).Where(x => x is not null).Max();

    private static double? Round(double? v) => v is { } d ? Math.Round(d, 1) : null;
}

/// <summary>Reads the clock speeds the reports need from a sensor snapshot (names differ per vendor).</summary>
public static class GameSensors
{
    public static (float? Cpu, float? Gpu) Clocks(HardwareSnapshot hw)
    {
        var cpu = hw.Devices.FirstOrDefault(d => d.Kind == DeviceKind.Cpu);
        var gpu = hw.Devices.Where(d => d.Kind == DeviceKind.Gpu)
            .OrderByDescending(d => d.Sensors.Any(s => s.Kind == SensorKind.Temperature && s.Value is not null)).FirstOrDefault();
        float? cpuClock = cpu?.Sensors.FirstOrDefault(s => s.Kind == SensorKind.Clock && s.Name == "Cores (Average Effective)" && s.Value > 0)?.Value
            ?? Average(cpu?.Sensors.Where(s => s.Kind == SensorKind.Clock && s.Name.StartsWith("Core #", StringComparison.Ordinal) && s.Value > 0));
        float? gpuClock = gpu?.Sensors.FirstOrDefault(s => s.Kind == SensorKind.Clock && s.Name == "GPU Core" && s.Value > 0)?.Value;
        return (cpuClock, gpuClock);
    }

    private static float? Average(IEnumerable<SensorReading>? sensors)
    {
        var v = sensors?.Select(s => s.Value!.Value).ToList();
        return v is { Count: > 0 } ? v.Average() : null;
    }
}
