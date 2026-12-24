using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PcWorkbench.Core.Bloatware;

/// <summary>One Store-style app installed for the current user.</summary>
public sealed record StorePackage(string Name, string FullName, string FamilyName, string SignatureKind,
    bool NonRemovable, bool IsFramework, bool IsResourcePackage, string? InstallLocation)
{
    /// <summary>From the app's manifest; null when it couldn't be read.</summary>
    public string? DisplayName { get; init; }
    public string? LogoPath { get; init; }
    /// <summary>False when it has no Start menu entry: a part of something else, not an app of its own.</summary>
    public bool HasStartEntry { get; init; } = true;
}

/// <summary>Windows' own list of Store apps, and adding or removing them. Failures throw <see cref="InvalidOperationException"/> with a readable message.</summary>
public interface IStoreApps
{
    Task<IReadOnlyList<StorePackage>> ListAsync(CancellationToken ct = default);
    /// <summary>Removes the app for the current user.</summary>
    Task RemoveAsync(string fullName, CancellationToken ct = default);
    /// <summary>Stops Windows from giving the app to accounts created later. Needs administrator.</summary>
    Task RemoveForNewUsersAsync(string packageName, CancellationToken ct = default);
    /// <summary>Puts the app back from files still on this PC. False when they're gone and it has to come from the Store.</summary>
    Task<bool> RestoreAsync(string familyName, CancellationToken ct = default);
}

/// <summary>Uses Windows PowerShell's Appx commands. Only names that pass <see cref="IsSafeName"/> ever reach a command.</summary>
public sealed partial class WindowsStoreApps : IStoreApps
{
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");

    public async Task<IReadOnlyList<StorePackage>> ListAsync(CancellationToken ct = default)
    {
        var (code, output) = await RunAsync(
            "$p = @(Get-AppxPackage | Select-Object Name, PackageFullName, PackageFamilyName, @{n='SignatureKind';e={\"$($_.SignatureKind)\"}}, " +
            "@{n='NonRemovable';e={[bool]$_.NonRemovable}}, @{n='IsFramework';e={[bool]$_.IsFramework}}, " +
            "@{n='IsResourcePackage';e={[bool]$_.IsResourcePackage}}, InstallLocation); ConvertTo-Json -Compress -InputObject $p", ct);
        if (code != 0) throw new InvalidOperationException("Windows couldn't list the Store apps. " + Explain(output));
        try
        {
            return await Task.Run(() => Parse(output).Select(WithManifest).ToList(), ct);
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException("Windows' list of Store apps couldn't be read.", e);
        }
    }

    public async Task RemoveAsync(string fullName, CancellationToken ct = default)
    {
        Check(fullName);
        var (code, output) = await RunAsync($"Remove-AppxPackage -Package '{fullName}'", ct);
        if (code != 0) throw new InvalidOperationException(Explain(output));
    }

    public async Task RemoveForNewUsersAsync(string packageName, CancellationToken ct = default)
    {
        Check(packageName);
        var (code, output) = await RunAsync(
            $"Get-AppxProvisionedPackage -Online | Where-Object DisplayName -eq '{packageName}' | Remove-AppxProvisionedPackage -Online | Out-Null", ct);
        if (code != 0) throw new InvalidOperationException(Explain(output));
    }

    public async Task<bool> RestoreAsync(string familyName, CancellationToken ct = default)
    {
        Check(familyName);
        var (code, _) = await RunAsync($"Add-AppxPackage -RegisterByFamilyName -MainPackage '{familyName}'", ct);
        return code == 0;
    }

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._~\-]{0,250}\z")]
    private static partial Regex SafeName();

    public static bool IsSafeName(string name) => SafeName().IsMatch(name);

    private static void Check(string name)
    {
        if (!IsSafeName(name)) throw new InvalidOperationException("Unexpected app name.");
    }

    private sealed record Row(string? Name, string? PackageFullName, string? PackageFamilyName, string? SignatureKind,
        bool NonRemovable, bool IsFramework, bool IsResourcePackage, string? InstallLocation);

    public static IReadOnlyList<StorePackage> Parse(string json) =>
        (JsonSerializer.Deserialize<List<Row>>(json) ?? [])
            .Where(r => r.Name is not null && r.PackageFullName is not null && r.PackageFamilyName is not null)
            .Select(r => new StorePackage(r.Name!, r.PackageFullName!, r.PackageFamilyName!, r.SignatureKind ?? "", r.NonRemovable, r.IsFramework, r.IsResourcePackage, r.InstallLocation))
            .ToList();

    /// <summary>Turns PowerShell's error into something to act on.</summary>
    public static string Explain(string output)
    {
        if (output.Contains("0x80073D02", StringComparison.OrdinalIgnoreCase)) return "It's in use. Close it and try again.";
        if (output.Contains("0x80070005", StringComparison.OrdinalIgnoreCase)) return "Windows denied access.";
        if (output.Contains("requires elevation", StringComparison.OrdinalIgnoreCase)) return "This needs administrator.";
        string? line = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line ?? "Windows didn't say why.";
    }

    private static async Task<(int Code, string Output)> RunAsync(string command, CancellationToken ct)
    {
        string script = "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
                        "try { " + command + " } catch { [Console]::Out.WriteLine($_.Exception.Message); exit 1 }";
        var psi = new ProcessStartInfo(PowerShell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (string a in (string[])["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))]) psi.ArgumentList.Add(a);
        // PowerShell 7's module folders (inherited when started from it) stop Windows PowerShell from loading its own Appx commands.
        psi.Environment.Remove("PSModulePath");
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start PowerShell.");
            var stdout = p.StandardOutput.ReadToEndAsync(ct);
            var stderr = p.StandardError.ReadToEndAsync(ct);
            try
            {
                await p.WaitForExitAsync(ct);
                string text = await stdout;
                await stderr;
                return (p.ExitCode, text);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                throw;
            }
        }
        catch (Win32Exception e)
        {
            throw new InvalidOperationException("Couldn't start PowerShell: " + e.Message, e);
        }
    }

    // ---- names and icons from the app's manifest

    private static StorePackage WithManifest(StorePackage p)
    {
        if (p.IsFramework || p.IsResourcePackage || p.SignatureKind == "System" || p.InstallLocation is null) return p;
        try
        {
            return ReadManifest(p, XDocument.Load(Path.Combine(p.InstallLocation, "AppxManifest.xml")), text => LoadIndirect(p, text));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or ArgumentException)
        {
            return p;
        }
    }

    /// <param name="resolve">Looks up an "ms-resource:" text; null when it can't be found.</param>
    public static StorePackage ReadManifest(StorePackage p, XDocument manifest, Func<string, string?> resolve)
    {
        var visuals = manifest.Descendants().Where(e => e.Name.LocalName == "VisualElements").ToList();
        var shown = visuals.Where(v => (string?)v.Attribute("AppListEntry") != "none").ToList();
        var main = shown.FirstOrDefault() ?? visuals.FirstOrDefault();
        string? packageName = manifest.Descendants().FirstOrDefault(e => e.Name.LocalName == "DisplayName" && e.Parent?.Name.LocalName == "Properties")?.Value;

        string? Text(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? resolve(t) : t.Trim();

        string? logo = (string?)main?.Attributes().FirstOrDefault(a => a.Name.LocalName is "Square44x44Logo" or "Square30x30Logo");
        return p with
        {
            DisplayName = Text((string?)main?.Attribute("DisplayName")) ?? Text(packageName),
            HasStartEntry = shown.Count > 0,
            LogoPath = p.InstallLocation is null || logo is null ? null : FindLogo(p.InstallLocation, logo),
        };
    }

    /// <summary>Manifests name "Assets\Logo.png", but the files are "Logo.scale-200.png" or "Logo.targetsize-48.png".</summary>
    public static string? FindLogo(string installLocation, string relative)
    {
        try
        {
            string root = Path.GetFullPath(installLocation) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(root, relative));
            string? dir = Path.GetDirectoryName(full);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir)) return null;
            string stem = Path.GetFileNameWithoutExtension(full), ext = Path.GetExtension(full);
            var files = Directory.GetFiles(dir, stem + ".*" + ext).Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase)).ToList();
            string[] wanted = [".targetsize-48.", ".targetsize-48_altform-unplated.", ".scale-200.", ".targetsize-32.", ".scale-150.", ".scale-100."];
            return wanted.Select(w => files.FirstOrDefault(f => (stem + w.TrimEnd('.') + ext).Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)))
                       .FirstOrDefault(f => f is not null)
                   ?? (File.Exists(full) ? full : files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? LoadIndirect(StorePackage p, string resource)
    {
        string key = resource["ms-resource:".Length..];
        string[] tries = key.StartsWith("//", StringComparison.Ordinal) ? [resource]
            : key.StartsWith('/') ? [$"ms-resource://{p.Name}{key}"]
            : [$"ms-resource://{p.Name}/Resources/{key}", $"ms-resource://{p.Name}/{key}"];
        foreach (string t in tries)
        {
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString($"@{{{p.FullName}?{t}}}", sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
        }
        return null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);
}

/// <summary>Made-up apps from a file, for checking the page. Removing and restoring only change the list in memory.</summary>
public sealed class SampleStoreApps(string jsonFile) : IStoreApps
{
    private readonly List<StorePackage> _all = JsonSerializer.Deserialize<List<StorePackage>>(File.ReadAllText(jsonFile)) ?? [];
    private readonly HashSet<string> _removed = [];

    public async Task<IReadOnlyList<StorePackage>> ListAsync(CancellationToken ct = default)
    {
        await Task.Delay(300, ct);
        return _all.Where(p => !_removed.Contains(p.FamilyName)).ToList();
    }

    public async Task RemoveAsync(string fullName, CancellationToken ct = default)
    {
        await Task.Delay(400, ct);
        _removed.Add(_all.First(p => p.FullName == fullName).FamilyName);
    }

    public Task RemoveForNewUsersAsync(string packageName, CancellationToken ct = default) => Task.CompletedTask;
    public Task<bool> RestoreAsync(string familyName, CancellationToken ct = default) => Task.FromResult(_removed.Remove(familyName));
}
