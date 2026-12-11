using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PcWorkbench.Core.Crashes;

/// <summary>
/// Turns Windows event log entries (as XML) into crash records. Handles:
/// System: BugCheck 1001 (Microsoft-Windows-WER-SystemErrorReporting) and Kernel-Power 41;
/// Application: Application Error 1000, Application Hang 1002, and Windows Error Reporting 1001 for graphics resets.
/// </summary>
public static partial class CrashLogParser
{
    public const string BugCheckProvider = "Microsoft-Windows-WER-SystemErrorReporting";
    public const string KernelPowerProvider = "Microsoft-Windows-Kernel-Power";
    public const string AppErrorProvider = "Application Error";
    public const string AppHangProvider = "Application Hang";
    public const string WerProvider = "Windows Error Reporting";

    /// <summary>Graphics resets ("LiveKernelEvent") worth reporting. Other live kernel events are diagnostics, not crashes.</summary>
    private static readonly HashSet<uint> GraphicsResetCodes = [0x117, 0x141];

    public static CrashRecord? Parse(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
        var root = doc.Root;
        if (root is null) return null;
        XNamespace ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        string? provider = system?.Element(ns + "Provider")?.Attribute("Name")?.Value;
        if (!int.TryParse(system?.Element(ns + "EventID")?.Value, out int id)) return null;
        if (system?.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value is not { } ts
            || !DateTime.TryParse(ts, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            return null;
        var time = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
        var data = new EventData(root.Element(ns + "EventData")?.Elements(ns + "Data").ToList() ?? []);

        return (provider, id) switch
        {
            (BugCheckProvider, 1001) => BugCheck(time, data),
            (KernelPowerProvider, 41) => KernelPower(time, data),
            (AppErrorProvider, 1000) => AppCrash(time, data),
            (AppHangProvider, 1002) => AppHang(time, data),
            (WerProvider, 1001) => WerEvent(time, data),
            _ => null,
        };
    }

    /// <summary>param1 is "0x00000116 (0xffff…, 0xfffff…, 0x…, 0x…)", param2 the dump file, param3 the report id.</summary>
    private static CrashRecord? BugCheck(DateTime time, EventData d)
    {
        string? text = d.Get("param1", 0);
        if (text is null) return null;
        var (code, parameters) = ParseBugCheckText(text);
        if (code is null) return null;
        return new CrashRecord
        {
            Kind = CrashKind.BlueScreen, Time = time, StopCode = StopCodes.Normalize(code.Value), Parameters = parameters,
            DumpPath = NullIfEmpty(d.Get("param2", 1)), ReportId = NullIfEmpty(d.Get("param3", 2)),
        };
    }

    public static (uint? Code, IReadOnlyList<ulong> Parameters) ParseBugCheckText(string text)
    {
        var hex = HexNumber().Matches(text).Select(m => m.Value).ToList();
        if (hex.Count == 0) return (null, []);
        uint? code = StopCodes.Parse(hex[0]);
        var ps = hex.Skip(1).Take(4).Select(h => ulong.TryParse(h[2..], NumberStyles.HexNumber, null, out var v) ? v : 0UL).ToList();
        return (code, ps);
    }

    /// <summary>
    /// Kernel-Power 41: the PC restarted without shutting down cleanly. BugcheckCode (decimal) is set when it was a blue
    /// screen; otherwise it was a power loss, a held power button or a hard freeze.
    /// </summary>
    private static CrashRecord KernelPower(DateTime time, EventData d)
    {
        uint code = uint.TryParse(d.Get("BugcheckCode"), out var c) ? c : 0;
        bool button = d.Get("PowerButtonTimestamp") is { } pb && pb != "0"
                      || string.Equals(d.Get("LongPowerButtonPressDetected"), "true", StringComparison.OrdinalIgnoreCase);
        if (code != 0)
        {
            var ps = Enumerable.Range(1, 4).Select(i => ParseULong(d.Get($"BugcheckParameter{i}"))).ToList();
            return new CrashRecord { Kind = CrashKind.BlueScreen, Time = time, StopCode = StopCodes.Normalize(code), Parameters = ps };
        }
        return new CrashRecord { Kind = CrashKind.SuddenRestart, Time = time, PowerButton = button };
    }

    // Application Error 1000: named on Windows 11 (AppName, ModuleName, ExceptionCode, AppPath, IntegratorReportId),
    // positional on older builds in this order.
    private static CrashRecord? AppCrash(DateTime time, EventData d)
    {
        string? app = d.Get("AppName", 0);
        if (string.IsNullOrWhiteSpace(app)) return null;
        return new CrashRecord
        {
            Kind = CrashKind.AppCrash, Time = time, App = app,
            Module = NullIfUnknown(d.Get("ModuleName", 3)),
            ExceptionCode = NormalizeException(d.Get("ExceptionCode", 6)),
            AppPath = NullIfEmpty(d.Get("AppPath", 10)),
            ReportId = NullIfEmpty(d.Get("IntegratorReportId", 12) ?? d.Get("ReportId")),
        };
    }

    // Application Hang 1002: AppName, AppVersion, ProcessID, StartTime, TerminationTime, AppPath (ExeFileName), ReportId.
    private static CrashRecord? AppHang(DateTime time, EventData d)
    {
        string? app = d.Get("AppName", 0);
        if (string.IsNullOrWhiteSpace(app)) return null;
        return new CrashRecord
        {
            Kind = CrashKind.AppHang, Time = time, App = app,
            AppPath = NullIfEmpty(d.Get("ExeFileName", 5) ?? d.Get("AppPath")),
            ReportId = NullIfEmpty(d.Get("ReportID", 6) ?? d.Get("ReportId")),
        };
    }

    // Windows Error Reporting 1001: Bucket, BucketType, EventName, Response, CabId, P1..P10, files, store, symbol,
    // rechecking, ReportId, … Only graphics resets are taken from here; app crashes come from 1000/1002 and blue
    // screens from the System log.
    private static CrashRecord? WerEvent(DateTime time, EventData d)
    {
        if (!string.Equals(d.Get("EventName", 2), "LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) return null;
        if (StopCodes.Parse(d.Get("P1", 5)) is not { } code || !GraphicsResetCodes.Contains(code)) return null;
        return new CrashRecord
        {
            Kind = CrashKind.GraphicsReset, Time = time, StopCode = code, Source = "error report",
            ReportId = NullIfEmpty(d.Get("ReportId", 19)),
        };
    }

    private static string? NormalizeException(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string c = code.Trim().ToLowerInvariant();
        if (c.StartsWith("0x", StringComparison.Ordinal)) c = c[2..];
        return c.PadLeft(8, '0');
    }

    private static ulong ParseULong(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim();
        return s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(s[2..], NumberStyles.HexNumber, null, out var h) ? h : 0
            : ulong.TryParse(s, out var v) ? v : 0;
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? NullIfUnknown(string? s) =>
        string.IsNullOrWhiteSpace(s) || s.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase) ? null : s.Trim();

    [GeneratedRegex(@"0x[0-9A-Fa-f]+")]
    private static partial Regex HexNumber();

    /// <summary>Event data that may be named (&lt;Data Name="AppName"&gt;) or positional (plain &lt;Data&gt;).</summary>
    private sealed class EventData(List<XElement> items)
    {
        public string? Get(string name, int position = -1)
        {
            var named = items.FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, name, StringComparison.OrdinalIgnoreCase));
            if (named is not null) return named.Value;
            bool anyNamed = items.Any(e => e.Attribute("Name") is not null);
            return !anyNamed && position >= 0 && position < items.Count ? items[position].Value : null;
        }
    }
}
