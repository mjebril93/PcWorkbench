using System.Globalization;

namespace PcWorkbench.Core.Crashes;

/// <summary>
/// Reads a Windows Error Reporting "Report.wer" file (key=value lines, usually UTF-16) from
/// %ProgramData%\Microsoft\Windows\WER\ReportArchive. These outlive the event log, so older crashes still show.
/// </summary>
public static class WerReport
{
    public static CrashRecord? Parse(string text)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sigNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sigValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim(), value = line[(eq + 1)..].Trim();
            if (key.StartsWith("Sig[", StringComparison.OrdinalIgnoreCase))
            {
                int close = key.IndexOf(']');
                if (close < 0) continue;
                string idx = key[4..close];
                if (key.EndsWith(".Name", StringComparison.OrdinalIgnoreCase)) sigNames[idx] = value;
                else if (key.EndsWith(".Value", StringComparison.OrdinalIgnoreCase)) sigValues[idx] = value;
            }
            else
            {
                values.TryAdd(key, value);
            }
        }

        var sig = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (idx, name) in sigNames)
            if (sigValues.TryGetValue(idx, out var v)) sig.TryAdd(name, v);

        if (!values.TryGetValue("EventType", out var type)) return null;
        if (!values.TryGetValue("EventTime", out var et) || !long.TryParse(et, out long ft) || ft <= 0) return null;
        DateTime time;
        try { time = DateTime.FromFileTimeUtc(ft).ToLocalTime(); }
        catch (ArgumentOutOfRangeException) { return null; }

        string? reportId = Val(values, "ReportIdentifier");
        string? integratorId = Val(values, "IntegratorReportIdentifier");
        string? appPath = Val(values, "AppPath");
        string? friendly = Val(values, "AppName");

        switch (type.ToUpperInvariant())
        {
            case "APPCRASH":
            case "BEX":
            case "BEX64":
            case "MOAPPCRASH":
            {
                string? app = Val(sig, "Application Name") ?? Val(sig, "Package Full Name");
                if (app is null) return null;
                string? module = Val(sig, "Fault Module Name");
                if (module?.Equals("unknown", StringComparison.OrdinalIgnoreCase) == true) module = null;
                return new CrashRecord
                {
                    Kind = CrashKind.AppCrash, Time = time, App = app, AppName = friendly, AppPath = appPath, Module = module,
                    ExceptionCode = Val(sig, "Exception Code")?.ToLowerInvariant(),
                    ReportId = integratorId ?? reportId, Source = "error report",
                };
            }
            case "APPHANGB1":
            case "APPHANGXPROCB1":
            case "MOAPPHANG":
            {
                string? app = Val(sig, "Application Name") ?? Val(sig, "Package Full Name");
                if (app is null) return null;
                return new CrashRecord
                {
                    Kind = CrashKind.AppHang, Time = time, App = app, AppName = friendly, AppPath = appPath,
                    ReportId = integratorId ?? reportId, Source = "error report",
                };
            }
            case "BLUESCREEN":
            {
                if (StopCodes.Parse(Val(sig, "BCCode") ?? Val(sig, "Code")) is not { } code) return null;
                var ps = new[] { "BCP1", "BCP2", "BCP3", "BCP4" }.Select(n => ParseHex(Val(sig, n))).ToList();
                return new CrashRecord
                {
                    Kind = CrashKind.BlueScreen, Time = time, StopCode = StopCodes.Normalize(code), Parameters = ps,
                    ReportId = reportId, Source = "error report",
                };
            }
            case "LIVEKERNELEVENT":
            {
                if (StopCodes.Parse(Val(sig, "Code")) is not { } code || code is not (0x117 or 0x141)) return null;
                return new CrashRecord { Kind = CrashKind.GraphicsReset, Time = time, StopCode = code, ReportId = reportId, Source = "error report" };
            }
            default:
                return null;
        }
    }

    /// <summary>Report folders worth opening; the archive also holds updates, setup and diagnostics reports.</summary>
    public static bool IsCrashFolder(string folderName) =>
        folderName.StartsWith("AppCrash_", StringComparison.OrdinalIgnoreCase)
        || folderName.StartsWith("AppHang", StringComparison.OrdinalIgnoreCase)
        || folderName.StartsWith("Kernel_", StringComparison.OrdinalIgnoreCase)
        || folderName.StartsWith("BlueScreen", StringComparison.OrdinalIgnoreCase)
        || folderName.StartsWith("LiveKernelEvent", StringComparison.OrdinalIgnoreCase);

    private static string? Val(Dictionary<string, string> d, string key) =>
        d.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    private static ulong ParseHex(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return ulong.TryParse(s, NumberStyles.HexNumber, null, out var v) ? v : 0;
    }
}
