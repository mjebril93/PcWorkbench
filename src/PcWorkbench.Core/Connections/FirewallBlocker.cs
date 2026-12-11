using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PcWorkbench.Core.Connections;

/// <summary>An app PcWorkbench has blocked in Windows Firewall.</summary>
public sealed record BlockedApp(string Path, string RuleName);

/// <summary>
/// Blocks an app from the internet with an outbound Windows Firewall rule, and removes it again. Only rules PcWorkbench
/// made (group "PcWorkbench") are ever touched. Needs administrator rights.
/// </summary>
public static class FirewallBlocker
{
    public const string Group = "PcWorkbench";
    private const int ActionBlock = 0, DirectionOut = 2, AllProfiles = 0x7FFFFFFF;

    /// <summary>"PcWorkbench: block steam.exe (3f2a9c)": the file name plus a short tag for the full path, so two apps with the same file name don't clash.</summary>
    public static string RuleName(string path)
    {
        string tag = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToLowerInvariant())))[..6].ToLowerInvariant();
        return $"PcWorkbench: block {System.IO.Path.GetFileName(path).ToLowerInvariant()} ({tag})";
    }

    /// <summary>
    /// Why an app can't be blocked, or null if it can. Windows' own programs (svchost and the like serve every app, so
    /// blocking them would cut off Windows Update, DNS and more) and PcWorkbench itself are refused.
    /// </summary>
    public static string? WhyNot(string? path, string? windowsFolder = null, string? selfPath = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return "Windows didn't say which program this is.";
        windowsFolder ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        selfPath ??= Environment.ProcessPath;
        string full = System.IO.Path.GetFullPath(path);
        if (full.StartsWith(System.IO.Path.TrimEndingDirectorySeparator(windowsFolder) + "\\", StringComparison.OrdinalIgnoreCase))
            return "This is part of Windows and is shared by other apps, so PcWorkbench won't block it.";
        if (selfPath is not null && string.Equals(full, System.IO.Path.GetFullPath(selfPath), StringComparison.OrdinalIgnoreCase))
            return "That's PcWorkbench itself.";
        return null;
    }

    public static IReadOnlyList<BlockedApp> List()
    {
        var list = new List<BlockedApp>();
        try
        {
            foreach (dynamic rule in Policy().Rules)
            {
                if ((string?)rule.Grouping == Group && (string?)rule.ApplicationName is { Length: > 0 } app)
                    list.Add(new BlockedApp(app, (string)rule.Name));
            }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException) { }
        return list.DistinctBy(b => b.Path.ToLowerInvariant()).ToList();
    }

    public static bool IsBlocked(string path) => List().Any(b => b.Path.Equals(path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds the outbound block rule. Throws <see cref="InvalidOperationException"/> with a plain reason when it can't.</summary>
    public static void Block(string path)
    {
        if (WhyNot(path) is { } why) throw new InvalidOperationException(why);
        if (IsBlocked(path)) return;
        try
        {
            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
            rule.Name = RuleName(path);
            rule.Description = "Added by PcWorkbench (Who's my PC talking to). Unblock it there, or delete this rule.";
            rule.ApplicationName = path;
            rule.Action = ActionBlock;
            rule.Direction = DirectionOut;
            rule.Profiles = AllProfiles;
            rule.Grouping = Group;
            rule.Enabled = true;
            Policy().Rules.Add(rule);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Windows Firewall refused the change. Restart PcWorkbench as administrator and try again.", e);
        }
    }

    /// <summary>Removes PcWorkbench's block rules for this app (only ours).</summary>
    public static void Unblock(string path)
    {
        try
        {
            dynamic rules = Policy().Rules;
            foreach (var b in List().Where(b => b.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                rules.Remove(b.RuleName);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Windows Firewall refused the change. Restart PcWorkbench as administrator and try again.", e);
        }
    }

    private static dynamic Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;
}
