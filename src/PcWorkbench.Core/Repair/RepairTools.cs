using System.Diagnostics;
using System.ServiceProcess;
using System.Text;

namespace PcWorkbench.Core.Repair;

public enum RepairSeverity { Ok, Fixed, Warning, Error, Cancelled }

/// <summary>What a run means, in plain words.</summary>
public sealed record RepairOutcome(RepairSeverity Severity, string Title, string Text);

/// <summary>Everything a run produced, for <see cref="RepairTool.Interpret"/>.</summary>
public sealed record RepairRun(string Output, IReadOnlyList<int> ExitCodes)
{
    public int LastExit => ExitCodes.Count > 0 ? ExitCodes[^1] : 0;
    public bool Has(string text) => Output.Contains(text, StringComparison.OrdinalIgnoreCase);
}

public abstract record RepairStep(string Label);

/// <summary>Runs a program and captures its output. Paths are absolute (System32), arguments fixed.</summary>
public sealed record CommandStep(string Label, string Exe, string Args, Encoding? Encoding = null) : RepairStep(Label);

/// <summary>Work done in code (services, files). Returns an exit code like a program would.</summary>
public sealed record ActionStep(string Label, Func<Action<string>, CancellationToken, Task<int>> Run) : RepairStep(Label);

public sealed record RepairTool(
    string Id,
    string Title,
    string Subtitle,
    string Description,
    string Duration,
    bool NeedsAdmin,
    IReadOnlyList<RepairStep> Steps,
    Func<RepairRun, RepairOutcome> Interpret)
{
    /// <summary>Extra warning shown before starting (restarts, interruptions). Null for harmless tools.</summary>
    public string? Warning { get; init; }

    /// <summary>Only offered when the PC has a battery.</summary>
    public bool LaptopOnly { get; init; }
}

public static class RepairCatalog
{
    private static readonly string Sys = Environment.SystemDirectory;
    private static string Exe(string name) => Path.Combine(Sys, name);
    private static string PowerShell => Path.Combine(Sys, @"WindowsPowerShell\v1.0\powershell.exe");

    public static string SystemDrive => (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\');

    public static string BatteryReportPath => Path.Combine(Path.GetTempPath(), "PcWorkbench", "battery-report.html");

    public static IReadOnlyList<RepairTool> All { get; } = Build();

    private static List<RepairTool> Build()
    {
        string drive = SystemDrive;
        return
        [
            new("sfc", "Check system files", "sfc /scannow",
                "Checks every protected Windows file and replaces any that are damaged or missing with a good copy.",
                "5–15 min", true,
                [new CommandStep("Scanning system files", Exe("sfc.exe"), "/scannow", Encoding.Unicode)],
                Interpret.Sfc),

            new("dism", "Repair Windows", "DISM RestoreHealth",
                "Repairs the Windows component store that \"Check system files\" copies from, downloading good parts from Windows Update if needed. Run it when the file check can't fix something, then run the file check again.",
                "10–30 min", true,
                [new CommandStep("Repairing the Windows image", Exe("dism.exe"), "/Online /Cleanup-Image /RestoreHealth")],
                Interpret.Dism),

            new("netreset", "Reset network", "Winsock + IP reset",
                "Resets Windows' network settings (Winsock catalog and TCP/IP) to defaults. Fixes \"connected but no internet\" and broken networking after VPNs or malware removal. Wi-Fi passwords are kept; custom IP or DNS settings are cleared.",
                "seconds", true,
                [new CommandStep("Resetting Winsock", Exe("netsh.exe"), "winsock reset"),
                 new CommandStep("Resetting TCP/IP", Exe("netsh.exe"), "int ip reset")],
                Interpret.NetReset)
            { Warning = "You'll need to restart the PC afterwards to finish. Custom IP and DNS settings on your adapters are reset." },

            new("wureset", "Fix Windows Update", "Clear update cache",
                "Stops the Windows Update and transfer services, empties the update download cache and starts them again. Fixes updates stuck downloading or failing over and over. Windows downloads what it still needs.",
                "about 1 min", true,
                [new ActionStep("Stopping update services", (log, ct) => Services.StopAsync(["wuauserv", "bits"], log, ct)),
                 new ActionStep("Clearing the download cache", (log, ct) => RepairFiles.ClearFolderAsync(
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download"), log, ct)),
                 new ActionStep("Starting update services", (log, ct) => Services.StartAsync(["bits", "wuauserv"], log, ct))],
                Interpret.WuReset)
            { Warning = "Any update that is downloading right now starts over." },

            new("chkdsk", "Check drive", $"chkdsk {drive} /scan",
                $"Checks the file system on {drive} for errors while Windows keeps running. Nothing is changed; if it finds problems it tells you how to fix them.",
                "1–5 min", true,
                [new CommandStep($"Checking {drive}", Exe("chkdsk.exe"), $"{drive} /scan")],
                Interpret.Chkdsk),

            new("trim", "Optimize SSD", $"TRIM {drive}",
                $"Tells the SSD which blocks on {drive} are free, so it keeps writing at full speed. Windows normally does this weekly; this runs it now.",
                "seconds", true,
                [new CommandStep($"Trimming {drive}", PowerShell,
                    $"-NoProfile -NonInteractive -Command \"Optimize-Volume -DriveLetter {drive.TrimEnd(':')} -ReTrim -Verbose *>&1\"")],
                Interpret.Trim),

            new("store", "Fix Microsoft Store", "wsreset",
                "Clears the Microsoft Store cache. Fixes Store downloads stuck at pending or failing. The Store opens by itself when it's done.",
                "seconds", false,
                [new CommandStep("Resetting the Store cache", Exe("wsreset.exe"), "")],
                Interpret.Store),

            new("icons", "Rebuild icon cache", "Fix blank icons",
                "Deletes Explorer's icon cache so Windows builds it again. Fixes blank, generic or wrong icons on the desktop, taskbar and in File Explorer.",
                "seconds", false,
                [new ActionStep("Rebuilding the icon cache", Explorer.RebuildIconCacheAsync)],
                Interpret.Icons)
            { Warning = "The taskbar and File Explorer windows close and reopen. Your apps keep running." },

            new("audio", "Restart audio", "Fix lost sound",
                "Restarts the Windows Audio services. Fixes sound that suddenly stopped or a device that's stuck, without restarting the PC.",
                "seconds", true,
                [new ActionStep("Restarting audio services", (log, ct) => Services.RestartAsync(["AudioEndpointBuilder", "Audiosrv"], log, ct))],
                Interpret.Audio)
            { Warning = "Sound cuts out for a few seconds; music or calls may need to be restarted." },

            new("battery", "Battery report", "powercfg /batteryreport",
                "Creates Windows' full battery report (capacity history, charge cycles, usage) and opens it in your browser.",
                "seconds", false,
                [new CommandStep("Creating the report", Exe("powercfg.exe"), $"/batteryreport /output \"{BatteryReportPath}\""),
                 new ActionStep("Opening the report", (log, ct) =>
                 {
                     if (!File.Exists(BatteryReportPath)) return Task.FromResult(1);
                     Process.Start(new ProcessStartInfo(BatteryReportPath) { UseShellExecute = true });
                     return Task.FromResult(0);
                 })],
                Interpret.Battery)
            { LaptopOnly = true },
        ];
    }
}

/// <summary>Turns each tool's output into a plain-words result. Text checks are for English Windows; exit codes cover the rest.</summary>
public static class Interpret
{
    public static RepairOutcome Sfc(RepairRun r)
    {
        if (r.Has("did not find any integrity violations"))
            return new(RepairSeverity.Ok, "No problems found", "All protected Windows files are intact.");
        if (r.Has("successfully repaired"))
            return new(RepairSeverity.Fixed, "Damaged files repaired", "Some Windows files were damaged and have been replaced. Restart the PC to make sure the repaired files are in use.");
        if (r.Has("unable to fix"))
            return new(RepairSeverity.Warning, "Some files couldn't be repaired",
                "Run \"Repair Windows\", then run this check again: it can usually fix them after that.");
        if (r.Has("pending repair") || r.Has("system repair pending"))
            return new(RepairSeverity.Warning, "Restart needed first", "A previous repair is waiting for a restart. Restart the PC and run the check again.");
        if (r.Has("could not perform") || r.LastExit != 0)
            return new(RepairSeverity.Error, "The check couldn't run", "Windows Resource Protection couldn't start the scan. Restart the PC and try again; if it keeps failing, run \"Repair Windows\" first.");
        return new(RepairSeverity.Ok, "Check finished", "See the output above for details.");
    }

    public static RepairOutcome Dism(RepairRun r)
    {
        if (r.LastExit == 0 && (r.Has("restore operation completed successfully") || r.Has("operation completed successfully")))
            return new(RepairSeverity.Fixed, "Windows image is healthy",
                "The component store is repaired or was already fine. If \"Check system files\" found files it couldn't fix, run it again now.");
        if (r.Has("source files could not be found") || r.Has("0x800f081f") || r.Has("0x800f0906"))
            return new(RepairSeverity.Error, "Couldn't download repair files",
                "DISM couldn't get good copies from Windows Update. Check the internet connection, try \"Fix Windows Update\", then run this again.");
        return new(RepairSeverity.Error, "Repair didn't finish", $"DISM stopped with code 0x{r.LastExit:X}. Details are in the output above and in C:\\Windows\\Logs\\DISM\\dism.log.");
    }

    public static RepairOutcome NetReset(RepairRun r) =>
        r.ExitCodes.All(c => c == 0) || r.Has("Successfully reset")
            ? new(RepairSeverity.Fixed, "Network reset", "Restart the PC to finish. If you had a fixed IP address or custom DNS, set them again afterwards.")
            : new(RepairSeverity.Warning, "Partly reset", "Some settings couldn't be reset (see above). Restart the PC anyway; that's usually enough.");

    public static RepairOutcome WuReset(RepairRun r) =>
        r.ExitCodes.All(c => c == 0)
            ? new(RepairSeverity.Fixed, "Windows Update reset", "The download cache is empty and the services are running again. Open Windows Update and check for updates.")
            : new(RepairSeverity.Warning, "Partly reset", "Something didn't finish (see above). Restarting the PC and trying again usually helps.");

    public static RepairOutcome Chkdsk(RepairRun r) => r.LastExit switch
    {
        0 => new(RepairSeverity.Ok, "No errors found", "The file system is healthy."),
        1 => new(RepairSeverity.Fixed, "Errors fixed", "Chkdsk found and fixed errors while the drive stayed online."),
        2 => new(RepairSeverity.Ok, "No errors found", "Only routine cleanup was done."),
        _ => new(RepairSeverity.Warning, "Errors need a fix at restart",
            $"Chkdsk found problems it can't fix while Windows is running. Run \"chkdsk {RepairCatalog.SystemDrive} /spotfix\" in an admin terminal and restart; it takes a minute or two at startup."),
    };

    public static RepairOutcome Trim(RepairRun r)
    {
        if (r.Has("not supported") || r.Has("0x8900002A"))
            return new(RepairSeverity.Warning, "Not an SSD", "This drive doesn't support TRIM, so there's nothing to do. Hard drives are optimized by defragmenting instead.");
        return r.LastExit == 0 && !r.Has("Exception")
            ? new(RepairSeverity.Ok, "SSD optimized", "TRIM finished.")
            : new(RepairSeverity.Error, "TRIM didn't run", "See the output above.");
    }

    public static RepairOutcome Store(RepairRun r) =>
        r.LastExit == 0
            ? new(RepairSeverity.Ok, "Store cache cleared", "The Microsoft Store opens by itself. Try the download again.")
            : new(RepairSeverity.Error, "Couldn't reset the Store", $"wsreset stopped with code {r.LastExit}.");

    public static RepairOutcome Icons(RepairRun r) =>
        r.LastExit == 0
            ? new(RepairSeverity.Fixed, "Icon cache rebuilt", "Icons are being rebuilt; they may take a moment to appear. If some still look wrong, restart the PC.")
            : new(RepairSeverity.Warning, "Partly rebuilt", "Some cache files were in use. Restart the PC and the rest are rebuilt too.");

    public static RepairOutcome Audio(RepairRun r) =>
        r.LastExit == 0
            ? new(RepairSeverity.Fixed, "Audio restarted", "Try playing sound again. If it's still silent, check the output device in the volume menu on the taskbar.")
            : new(RepairSeverity.Error, "Couldn't restart audio", "See the output above. Restarting the PC usually fixes it.");

    public static RepairOutcome Battery(RepairRun r) =>
        r.LastExit == 0
            ? new(RepairSeverity.Ok, "Report opened", $"Saved to {RepairCatalog.BatteryReportPath}.")
            : new(RepairSeverity.Error, "No report", "This PC may not have a battery, or the report couldn't be created.");
}

/// <summary>
/// Splits a program's output into lines. Tools like sfc and DISM redraw a progress line with '\r';
/// those come out as progress updates instead of hundreds of lines.
/// </summary>
public sealed class OutputSplitter(Action<string> line, Action<string> progress)
{
    private readonly StringBuilder _current = new();
    private bool _pendingCr;

    public void Feed(ReadOnlySpan<char> chunk)
    {
        foreach (char c in chunk)
        {
            if (c == '\0') continue; // stray UTF-16 halves
            if (_pendingCr)
            {
                if (c == '\r') continue; // sfc ends lines with "\r\r\n"
                _pendingCr = false;
                if (c == '\n') { Emit(); continue; }
                // A lone \r: the program is redrawing this line.
                if (_current.Length > 0) progress(_current.ToString().Trim());
                _current.Clear();
            }
            if (c == '\r') { _pendingCr = true; continue; }
            if (c == '\n') { Emit(); continue; }
            _current.Append(c);
        }
    }

    public void Flush()
    {
        _pendingCr = false;
        if (_current.Length > 0) Emit();
    }

    private void Emit()
    {
        string text = _current.ToString().TrimEnd();
        _current.Clear();
        if (text.Trim().Length > 0) line(text);
    }
}

public static class RepairRunner
{
    /// <param name="line">Each finished output line.</param>
    /// <param name="progress">The current progress line (e.g. "Verification 42% complete").</param>
    public static async Task<RepairOutcome> RunAsync(RepairTool tool, Action<string> line, Action<string> progress, CancellationToken ct)
    {
        var all = new StringBuilder();
        var codes = new List<int>();
        void Line(string s) { lock (all) all.AppendLine(s); line(s); }

        try
        {
            foreach (var step in tool.Steps)
            {
                ct.ThrowIfCancellationRequested();
                Line("▸ " + step.Label);
                codes.Add(step switch
                {
                    CommandStep c => await RunCommandAsync(c, Line, progress, ct),
                    ActionStep a => await a.Run(Line, ct),
                    _ => 0,
                });
            }
        }
        catch (OperationCanceledException)
        {
            return new(RepairSeverity.Cancelled, "Stopped", "Stopped before it finished. Nothing harmful is left behind; run it again any time.");
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException or IOException)
        {
            Line("Error: " + e.Message);
            return new(RepairSeverity.Error, "Couldn't run", e.Message);
        }
        return tool.Interpret(new RepairRun(all.ToString(), codes));
    }

    private static async Task<int> RunCommandAsync(CommandStep c, Action<string> line, Action<string> progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(c.Exe, c.Args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Environment.SystemDirectory,
        };
        if (c.Encoding is not null)
        {
            psi.StandardOutputEncoding = c.Encoding;
            psi.StandardErrorEncoding = c.Encoding;
        }
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Couldn't start {Path.GetFileName(c.Exe)}.");
        using var reg = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });

        var outSplit = new OutputSplitter(line, progress);
        var errSplit = new OutputSplitter(line, progress);
        await Task.WhenAll(Pump(p.StandardOutput, outSplit), Pump(p.StandardError, errSplit));
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }

    private static async Task Pump(StreamReader reader, OutputSplitter splitter)
    {
        var buffer = new char[1024];
        int n;
        while ((n = await reader.ReadAsync(buffer)) > 0) splitter.Feed(buffer.AsSpan(0, n));
        splitter.Flush();
    }
}

internal static class Services
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(45);

    public static Task<int> StopAsync(string[] names, Action<string> log, CancellationToken ct) => Task.Run(() =>
    {
        int failed = 0;
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            using var sc = new ServiceController(name);
            try
            {
                if (sc.Status != ServiceControllerStatus.Stopped)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, Timeout);
                }
                log($"  {sc.DisplayName}: stopped");
            }
            catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
            {
                log($"  {name}: couldn't stop ({e.Message})");
                failed++;
            }
        }
        return failed;
    }, ct);

    public static Task<int> StartAsync(string[] names, Action<string> log, CancellationToken ct) => Task.Run(() =>
    {
        int failed = 0;
        foreach (var name in names)
        {
            using var sc = new ServiceController(name);
            try
            {
                if (sc.Status != ServiceControllerStatus.Running)
                {
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, Timeout);
                }
                log($"  {sc.DisplayName}: running");
            }
            catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
            {
                log($"  {name}: couldn't start ({e.Message})");
                failed++;
            }
        }
        return failed;
    }, CancellationToken.None); // always try to start services again, even after Stop

    public static async Task<int> RestartAsync(string[] names, Action<string> log, CancellationToken ct)
    {
        // Stopping the endpoint builder also stops Windows Audio, which depends on it; start in reverse.
        int failed = await StopAsync(["Audiosrv", .. names.Where(n => n != "Audiosrv")], log, ct);
        failed += await StartAsync(names, log, ct);
        return failed;
    }
}

public static class RepairFiles
{
    /// <summary>Deletes everything inside <paramref name="folder"/> (not the folder). Never follows links. Skips files in use.</summary>
    public static Task<int> ClearFolderAsync(string folder, Action<string> log, CancellationToken ct) => Task.Run(() =>
    {
        if (!Directory.Exists(folder)) { log("  Already empty."); return 0; }
        long bytes = 0; int files = 0, skipped = 0;
        var root = new DirectoryInfo(folder);
        foreach (var entry in root.EnumerateFileSystemInfos())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (entry is FileInfo f) { bytes += f.Length; f.Delete(); files++; }
                else if (entry is DirectoryInfo d)
                {
                    if (d.LinkTarget is not null) { d.Delete(); continue; } // remove the link itself only
                    foreach (var f2 in d.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                        bytes += f2.Length;
                    files += d.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Count();
                    d.Delete(recursive: true);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped++; }
        }
        log($"  Removed {files:N0} files ({Common.ByteSize.Format(bytes)}){(skipped > 0 ? $", {skipped} in use and left" : "")}.");
        return 0;
    }, ct);
}

internal static class Explorer
{
    public static Task<int> RebuildIconCacheAsync(Action<string> log, CancellationToken ct) => Task.Run(() =>
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer").Where(p => p.SessionId == session))
            try { p.Kill(); p.WaitForExit(5000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        log("  Explorer closed.");

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var targets = new List<string> { Path.Combine(local, "IconCache.db") };
        string cacheDir = Path.Combine(local, "Microsoft", "Windows", "Explorer");
        if (Directory.Exists(cacheDir)) targets.AddRange(Directory.EnumerateFiles(cacheDir, "iconcache_*.db"));
        int removed = 0, inUse = 0;
        foreach (var f in targets.Where(File.Exists))
        {
            try { File.Delete(f); removed++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { inUse++; }
        }
        log($"  Removed {removed} cache file{(removed == 1 ? "" : "s")}{(inUse > 0 ? $", {inUse} in use" : "")}.");

        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
        log("  Explorer started again.");
        return inUse > 0 ? 1 : 0;
    }, CancellationToken.None); // once Explorer is closed, always finish and start it again
}
