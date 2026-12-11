using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PcWorkbench.Core.Crashes;

/// <summary>The stop code and parameters saved at the start of a Windows kernel crash dump.</summary>
public sealed record DumpHeader(uint StopCode, IReadOnlyList<ulong> Parameters);

/// <summary>What the Windows debugger found in a crash dump.</summary>
public sealed record DumpAnalysis(string? ImageName, string? ModuleName, uint? StopCode, string? ProcessName, string? Bucket)
{
    /// <summary>The file blamed, e.g. "nvlddmkm.sys"; null when the debugger couldn't tell.</summary>
    public string? Culprit => ImageName ?? (ModuleName is { } m ? m + ".sys" : null);
}

/// <summary>
/// Reads Windows crash dumps (C:\Windows\Minidump, MEMORY.DMP; reading them needs administrator rights).
/// The header alone gives the stop code. Naming the culprit driver needs the free Windows debugger (WinDbg / cdb),
/// which runs Microsoft's own "!analyze" on the dump; results are cached so each dump is analysed once.
/// </summary>
public static partial class CrashDump
{
    public static string MinidumpFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
    public static string FullDumpPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "MEMORY.DMP");

    /// <summary>Reads the 64-bit ("PAGEDU64") or 32-bit ("PAGEDUMP") kernel dump header. Null if it isn't one.</summary>
    public static DumpHeader? ReadHeader(Stream stream)
    {
        var buf = new byte[0x60];
        int read = 0;
        while (read < buf.Length)
        {
            int n = stream.Read(buf, read, buf.Length - read);
            if (n == 0) break;
            read += n;
        }
        if (read < 0x40) return null;
        string sig = Encoding.ASCII.GetString(buf, 0, 8);
        if (sig == "PAGEDU64" && read >= 0x60)
        {
            uint code = BitConverter.ToUInt32(buf, 0x38);
            var ps = Enumerable.Range(0, 4).Select(i => BitConverter.ToUInt64(buf, 0x40 + i * 8)).ToList();
            return new DumpHeader(StopCodes.Normalize(code), ps);
        }
        if (sig == "PAGEDUMP")
        {
            uint code = BitConverter.ToUInt32(buf, 0x20);
            var ps = Enumerable.Range(0, 4).Select(i => (ulong)BitConverter.ToUInt32(buf, 0x24 + i * 4)).ToList();
            return new DumpHeader(StopCodes.Normalize(code), ps);
        }
        return null;
    }

    public static DumpHeader? ReadHeader(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadHeader(fs);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Every crash dump Windows kept, newest first. Empty without administrator rights.</summary>
    public static IReadOnlyList<FileInfo> ListDumps()
    {
        var list = new List<FileInfo>();
        try
        {
            if (Directory.Exists(MinidumpFolder))
                list.AddRange(new DirectoryInfo(MinidumpFolder).EnumerateFiles("*.dmp"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            var full = new FileInfo(FullDumpPath);
            if (full.Exists) list.Add(full);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return list.OrderByDescending(f => f.LastWriteTime).ToList();
    }

    // ---- the Windows debugger

    /// <summary>
    /// Finds cdb.exe from the Windows SDK debugging tools or the WinDbg app (Microsoft Store / winget). Null if neither
    /// is installed.
    /// </summary>
    public static string? FindDebugger()
    {
        string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles(x86)"), Environment.GetEnvironmentVariable("ProgramFiles") })
        {
            if (string.IsNullOrEmpty(pf)) continue;
            string p = Path.Combine(pf, "Windows Kits", "10", "Debuggers", arch, "cdb.exe");
            if (File.Exists(p)) return p;
        }
        // The WinDbg app ships cdb.exe in its package folder (amd64\ or arm64\).
        const string repo = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(repo);
            foreach (var name in packages?.GetSubKeyNames().Where(n => n.StartsWith("Microsoft.WinDbg_", StringComparison.OrdinalIgnoreCase))
                         .OrderDescending() ?? Enumerable.Empty<string>())
            {
                using var pkg = packages!.OpenSubKey(name);
                if (pkg?.GetValue("PackageRootFolder") is not string root) continue;
                string p = Path.Combine(root, arch == "arm64" ? "arm64" : "amd64", "cdb.exe");
                if (File.Exists(p)) return p;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// Runs "!analyze -v" on a dump. Symbols come from Microsoft's public symbol server and are cached in
    /// <paramref name="symbolCache"/>. The first run can take a few minutes while symbols download.
    /// </summary>
    public static async Task<DumpAnalysis?> AnalyzeAsync(string debugger, string dumpPath, string symbolCache, TimeSpan timeout, CancellationToken ct = default)
    {
        Directory.CreateDirectory(symbolCache);
        var psi = new ProcessStartInfo(debugger)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("-z"); psi.ArgumentList.Add(dumpPath);
        psi.ArgumentList.Add("-y"); psi.ArgumentList.Add($"srv*{symbolCache}*https://msdl.microsoft.com/download/symbols");
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("!analyze -v; q");

        using var proc = Process.Start(psi);
        if (proc is null) return null;
        proc.StandardInput.Close();
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        string output = await outTask;
        await errTask;
        return ParseAnalysis(output);
    }

    /// <summary>Pulls the culprit out of "!analyze -v" output (IMAGE_NAME, MODULE_NAME, BUGCHECK_CODE…).</summary>
    public static DumpAnalysis? ParseAnalysis(string output)
    {
        string? Field(string name)
        {
            var m = Regex.Match(output, $@"^\s*{name}:\s*(\S.*?)\s*$", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : null;
        }

        string? image = Field("IMAGE_NAME");
        string? module = Field("MODULE_NAME");
        // Older debuggers: "Probably caused by : nvlddmkm.sys ( nvlddmkm+12345 )"
        if (image is null && ProbablyCausedBy().Match(output) is { Success: true } p) image = p.Groups[1].Value;
        uint? code = StopCodes.Parse(Field("BUGCHECK_CODE"));
        string? process = Field("PROCESS_NAME");
        string? bucket = Field("FAILURE_BUCKET_ID");
        if (image is null && module is null && code is null && bucket is null) return null;
        return new DumpAnalysis(Clean(image), Clean(module), code is { } c ? StopCodes.Normalize(c) : null, process, bucket);

        static string? Clean(string? s) => s is null || s.Equals("Unknown_Image", StringComparison.OrdinalIgnoreCase)
                                                    || s.Equals("Unknown_Module", StringComparison.OrdinalIgnoreCase) ? null : s;
    }

    [GeneratedRegex(@"Probably caused by\s*:\s*(\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ProbablyCausedBy();
}

/// <summary>Remembers debugger results per dump file (path, size and time), so each dump is analysed once.</summary>
public sealed class DumpAnalysisCache
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private Dictionary<string, DumpAnalysis>? _items;

    public DumpAnalysisCache(string path) => _path = path;

    public static string KeyFor(string dumpPath)
    {
        try
        {
            var f = new FileInfo(dumpPath);
            return f.Exists ? $"{f.FullName.ToLowerInvariant()}|{f.Length}|{f.LastWriteTimeUtc.Ticks}" : dumpPath.ToLowerInvariant();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return dumpPath.ToLowerInvariant(); }
    }

    public DumpAnalysis? Get(string dumpPath)
    {
        lock (_lock) return Load().GetValueOrDefault(KeyFor(dumpPath));
    }

    public void Set(string dumpPath, DumpAnalysis analysis)
    {
        lock (_lock)
        {
            var items = Load();
            items[KeyFor(dumpPath)] = analysis;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(items));
                File.Move(tmp, _path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, DumpAnalysis> Load()
    {
        if (_items is not null) return _items;
        try
        {
            _items = File.Exists(_path) ? JsonSerializer.Deserialize<Dictionary<string, DumpAnalysis>>(File.ReadAllText(_path)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return _items ??= [];
    }
}
