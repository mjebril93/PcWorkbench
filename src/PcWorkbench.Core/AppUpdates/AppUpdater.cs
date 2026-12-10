using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace PcWorkbench.Core.AppUpdates;

/// <summary>One app with a newer version available, as winget reports it.</summary>
public sealed record AppUpgrade(string Name, string Id, string Version, string Available, string Source);

public enum UpgradeStatus { Updated, NeedsRestart, Failed, Cancelled }

public sealed record UpgradeOutcome(AppUpgrade App, UpgradeStatus Status, string Message);

public interface IAppUpdater
{
    /// <summary>False when winget isn't installed (Windows 10 without App Installer).</summary>
    bool IsAvailable { get; }
    Task<IReadOnlyList<AppUpgrade>> ScanAsync(CancellationToken ct = default);
    Task<UpgradeOutcome> UpgradeAsync(AppUpgrade app, IProgress<string>? progress = null, CancellationToken ct = default);
}

/// <summary>
/// Uses winget (built into Windows 11) to find and install app updates. Packages come from winget's own
/// community repository with installer hashes checked by winget; we only ever pass exact package ids.
/// </summary>
public sealed class WingetAppUpdater : IAppUpdater
{
    private static readonly string[] CommonArgs = ["--accept-source-agreements", "--disable-interactivity"];

    private readonly string? _exe = FindWinget();

    public bool IsAvailable => _exe is not null;

    private static string? FindWinget()
    {
        // winget is an "app execution alias" in the user's WindowsApps folder.
        string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(alias)) return alias;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string p = Path.Combine(dir.Trim(), "winget.exe");
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public async Task<IReadOnlyList<AppUpgrade>> ScanAsync(CancellationToken ct = default)
    {
        if (_exe is null) throw new InvalidOperationException("winget isn't installed. Get \"App Installer\" from the Microsoft Store.");
        var (code, output) = await RunAsync(["upgrade", .. CommonArgs], null, ct);
        var list = WingetOutput.ParseTable(output);
        if (list.Count == 0 && code != 0 && !WingetOutput.SaysNoUpgrades(output))
            throw new InvalidOperationException("winget couldn't check for updates: " + WingetOutput.LastMessage(output, code));
        return list;
    }

    public async Task<UpgradeOutcome> UpgradeAsync(AppUpgrade app, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (_exe is null) return new(app, UpgradeStatus.Failed, "winget isn't installed.");
        if (!WingetOutput.IsSafeId(app.Id)) return new(app, UpgradeStatus.Failed, "Unexpected package id.");
        try
        {
            var (code, output) = await RunAsync(
                ["upgrade", "--id", app.Id, "--exact", "--silent", "--accept-package-agreements", .. CommonArgs], progress, ct);
            return WingetOutput.Outcome(app, code, output);
        }
        catch (OperationCanceledException)
        {
            return new(app, UpgradeStatus.Cancelled, "Cancelled.");
        }
    }

    private async Task<(int Code, string Output)> RunAsync(string[] args, IProgress<string>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_exe!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        void OnLine(string? line)
        {
            if (line is null) return;
            lock (sb) sb.AppendLine(line);
            if (progress is not null && WingetOutput.ProgressText(line) is { } text) progress.Report(text);
        }
        p.OutputDataReceived += (_, e) => OnLine(e.Data);
        p.ErrorDataReceived += (_, e) => OnLine(e.Data);
        try
        {
            p.Start();
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException("Couldn't start winget: " + e.Message, e);
        }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        lock (sb) return (p.ExitCode, sb.ToString());
    }
}

/// <summary>Reading winget's text output. Pure functions, so they're unit-tested against real samples.</summary>
public static class WingetOutput
{
    /// <summary>
    /// Parses the "Name  Id  Version  Available  Source" table. Column positions come from the header line,
    /// which works in any column width. Lines after the table (counts, notes) are ignored.
    /// </summary>
    public static List<AppUpgrade> ParseTable(string output)
    {
        var result = new List<AppUpgrade>();
        var lines = output.Replace("\r\n", "\n").Split('\n').Select(CleanLine).ToList();
        int header = lines.FindIndex(l => l.StartsWith("Name", StringComparison.Ordinal) && l.Contains(" Id ") && l.Contains(" Version ") && l.Contains(" Available"));
        if (header < 0 || header + 1 >= lines.Count || !lines[header + 1].TrimStart().StartsWith("---", StringComparison.Ordinal)) return result;

        string h = lines[header];
        int id = h.IndexOf(" Id ", StringComparison.Ordinal) + 1;
        int ver = h.IndexOf(" Version ", StringComparison.Ordinal) + 1;
        int avail = h.IndexOf(" Available", StringComparison.Ordinal) + 1;
        int src = h.IndexOf(" Source", StringComparison.Ordinal) + 1;
        if (src <= 0) src = int.MaxValue;

        for (int i = header + 2; i < lines.Count; i++)
        {
            string l = lines[i];
            if (string.IsNullOrWhiteSpace(l) || l.Length <= avail) break; // table ends at a blank or short summary line
            string name = Cut(l, 0, id), pkg = Cut(l, id, ver), version = Cut(l, ver, avail), available = Cut(l, avail, src), source = Cut(l, src, int.MaxValue);
            if (pkg.Length == 0 || available.Length == 0 || !IsSafeId(pkg)) continue;
            result.Add(new AppUpgrade(name, pkg, version, available, source));
        }
        return result;
    }

    private static string Cut(string s, int from, int to) =>
        from >= s.Length ? "" : s[from..Math.Min(to, s.Length)].Trim();

    /// <summary>Drops spinner frames: winget redraws "- \ | /" with carriage returns before the real text.</summary>
    private static string CleanLine(string line)
    {
        int cr = line.LastIndexOf('\r');
        if (cr >= 0) line = line[(cr + 1)..];
        return new string(line.Where(c => c >= ' ' || c == '\t').ToArray());
    }

    /// <summary>Package ids are Publisher.Name style; anything else is not passed to winget.</summary>
    public static bool IsSafeId(string id) =>
        id.Length is > 2 and < 200 && !id.Contains('…') && id.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

    public static bool SaysNoUpgrades(string output) =>
        output.Contains("No installed package found matching", StringComparison.OrdinalIgnoreCase)
        || output.Contains("No available upgrade found", StringComparison.OrdinalIgnoreCase)
        || output.Contains("No newer package versions", StringComparison.OrdinalIgnoreCase);

    /// <summary>A short status for the progress line: downloading 34 MB / 120 MB, installing, etc.</summary>
    public static string? ProgressText(string raw)
    {
        string line = CleanLine(raw).Trim();
        if (line.Length == 0 || line is "-" or "\\" or "|" or "/") return null;
        if (line.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase)) return "Downloading…";
        if (line.Contains("Starting package install", StringComparison.OrdinalIgnoreCase)) return "Installing…";
        if (line.Contains("Successfully verified installer hash", StringComparison.OrdinalIgnoreCase)) return "Download verified";
        // The download progress bar: "████████   34.0 MB / 120 MB"
        int slash = line.IndexOf(" / ", StringComparison.Ordinal);
        if (slash > 0 && (line.EndsWith("MB", StringComparison.Ordinal) || line.EndsWith("KB", StringComparison.Ordinal) || line.EndsWith("GB", StringComparison.Ordinal)))
        {
            string tail = new(line.SkipWhile(c => !char.IsDigit(c)).ToArray());
            return tail.Length > 0 ? "Downloading " + tail : null;
        }
        return null;
    }

    /// <summary>The last meaningful line winget printed, for error messages.</summary>
    public static string LastMessage(string output, int code)
    {
        var line = output.Replace("\r\n", "\n").Split('\n').Select(CleanLine).Select(l => l.Trim())
            .LastOrDefault(l => l.Length > 3 && !l.Contains(" / ") && !l.All(c => c is '█' or '▒' or ' ' or '-'));
        return line ?? $"winget exit code 0x{code:X8}";
    }

    // Documented winget exit codes (APPINSTALLER_CLI_ERROR_* / install result codes).
    private static readonly Dictionary<uint, (UpgradeStatus Status, string Text)> Known = new()
    {
        [0x8A150101] = (UpgradeStatus.Failed, "The app is running. Close it and try again."),
        [0x8A150102] = (UpgradeStatus.Failed, "Another installation is in progress. Try again when it finishes."),
        [0x8A150103] = (UpgradeStatus.Failed, "One of the app's files is in use. Close the app and try again."),
        [0x8A150104] = (UpgradeStatus.Failed, "A dependency of this app is missing."),
        [0x8A150105] = (UpgradeStatus.Failed, "Not enough disk space."),
        [0x8A150106] = (UpgradeStatus.Failed, "Not enough memory to install."),
        [0x8A150107] = (UpgradeStatus.Failed, "No internet connection."),
        [0x8A150109] = (UpgradeStatus.NeedsRestart, "Updated. Restart the PC to finish."),
        [0x8A15010A] = (UpgradeStatus.Failed, "A restart is needed before this can be installed."),
        [0x8A15010B] = (UpgradeStatus.NeedsRestart, "Updated. The installer started a restart."),
        [0x8A15010C] = (UpgradeStatus.Cancelled, "Cancelled in the installer."),
        [0x8A15010D] = (UpgradeStatus.Updated, "Already up to date."),
        [0x8A15010E] = (UpgradeStatus.Failed, "A newer version is already installed."),
        [0x8A15010F] = (UpgradeStatus.Failed, "Blocked by a system policy."),
        [0x8A15002B] = (UpgradeStatus.Updated, "Already up to date."),
        [0x8A150011] = (UpgradeStatus.Failed, "No installer matches this PC (architecture or install type). Update it from the app itself."),
        [0x8A150014] = (UpgradeStatus.Failed, "winget no longer finds this app as installed."),
    };

    public static UpgradeOutcome Outcome(AppUpgrade app, int exitCode, string output)
    {
        if (exitCode == 0) return new(app, UpgradeStatus.Updated, $"Updated to {app.Available}.");
        if (Known.TryGetValue(unchecked((uint)exitCode), out var k)) return new(app, k.Status, k.Text);
        if (output.Contains("restart", StringComparison.OrdinalIgnoreCase) && output.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase))
            return new(app, UpgradeStatus.NeedsRestart, "Updated. Restart the PC to finish.");
        return new(app, UpgradeStatus.Failed, LastMessage(output, exitCode));
    }
}
