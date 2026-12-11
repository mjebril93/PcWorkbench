using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.Startup;
using PcWorkbench.Core.WinServices;

namespace PcWorkbench.Core.Sentinel;

/// <summary>
/// Reads each watched place. A source that fails returns null for that check, so an access error or a busy
/// Task Scheduler never looks like "everything was removed".
/// </summary>
public sealed class SentinelSources(IStartupManager startup, IServicesManager services, ContextMenuManager menu, IInstalledAppsService apps)
{
    public IReadOnlyList<SourceSnapshot> CollectAll() =>
    [
        new(WatchKind.Startup, Try(Startup)),
        new(WatchKind.Service, Try(Services)),
        new(WatchKind.Task, Try(Tasks)),
        new(WatchKind.ContextMenu, Try(ContextMenu)),
        new(WatchKind.App, Try(Apps)),
        new(WatchKind.Hosts, Try(Hosts)),
        new(WatchKind.DefenderExclusion, Try(DefenderExclusions)),
        new(WatchKind.Privacy, Try(Privacy)),
        new(WatchKind.Crash, Try(BlueScreens)),
    ];

    private static IReadOnlyList<WatchedItem>? Try(Func<IEnumerable<WatchedItem>> read)
    {
        try
        {
            // PcWorkbench's own entries (its sign-in task, its right-click items) are never news.
            return read().Where(i => !IsOurs(i.Name) && !IsOurs(i.Detail)).ToList();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException
                                      or System.Runtime.InteropServices.COMException or InvalidOperationException
                                      or System.Management.ManagementException)
        {
            return null;
        }
    }

    private static bool IsOurs(string? s) => s?.Contains("PcWorkbench", StringComparison.OrdinalIgnoreCase) == true;

    public static string StartupKey(StartupEntry e) => $"{e.Source}|{e.Key}";

    private IEnumerable<WatchedItem> Startup() =>
        startup.GetEntries()
            .Where(e => e.Source != StartupSource.ScheduledTask) // tasks are watched (all of them) by the Task source
            .Select(e => new WatchedItem(WatchKind.Startup, StartupKey(e), e.Name, e.Command, e.IsEnabled));

    private IEnumerable<WatchedItem> Services() =>
        services.GetServices()
            .Where(s => !s.IsPerUserInstance) // per-user copies get a new random suffix at every sign-in
            .Select(s => new WatchedItem(WatchKind.Service, s.Name, s.DisplayName, s.ImagePath ?? ""));

    private static IEnumerable<WatchedItem> Tasks()
    {
        var list = new List<WatchedItem>();
        foreach (var task in TaskService.Instance.AllTasks)
        {
            using (task)
            {
                if (task.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                string actions = string.Join(" | ", task.Definition.Actions.OfType<ExecAction>()
                    .Select(a => string.IsNullOrEmpty(a.Arguments) ? a.Path : $"{a.Path} {a.Arguments}"));
                if (actions.Length == 0) actions = string.Join(" | ", task.Definition.Actions.Select(a => a.ActionType.ToString()));
                list.Add(new WatchedItem(WatchKind.Task, task.Path, task.Name, actions, task.Enabled));
            }
        }
        return list;
    }

    private IEnumerable<WatchedItem> ContextMenu() =>
        menu.GetEntries()
            .Where(e => !e.IsWindows)
            .Select(e => new WatchedItem(WatchKind.ContextMenu, e.Id, e.Name, e.FilePath ?? e.Clsid ?? "", e.Enabled));

    private IEnumerable<WatchedItem> Apps() =>
        apps.GetApps().Select(a => new WatchedItem(WatchKind.App, a.RegistryKey, a.Name, a.Publisher ?? ""));

    /// <summary>Each app that has ever used the microphone, camera or location. Only new apps are news, not each use.</summary>
    private static IEnumerable<WatchedItem> Privacy() =>
        Core.Privacy.PrivacyRadar.Read().Select(u => new WatchedItem(WatchKind.Privacy, u.Key, u.AppName, u.Path ?? ""));

    /// <summary>Each blue screen in the event log, so a new one shows in Sentinel's history.</summary>
    private static IEnumerable<WatchedItem> BlueScreens() =>
        Core.Crashes.CrashReader.ReadBlueScreens(DateTime.MinValue).Select(r =>
        {
            var stop = Core.Crashes.StopCodes.Lookup(r.StopCode ?? 0);
            return new WatchedItem(WatchKind.Crash, r.ReportId ?? r.Time.ToString("o"), $"{stop.Name} ({r.Time:d MMM yyyy HH:mm})", stop.Meaning);
        });

    public static string HostsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>Each active line of the hosts file (comments and blanks ignored), so a new redirect shows as its own entry.</summary>
    public static IEnumerable<WatchedItem> ParseHosts(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            int hash = raw.IndexOf('#');
            string line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0) continue;
            string normalized = string.Join(' ', line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
            yield return new WatchedItem(WatchKind.Hosts, normalized, normalized, "");
        }
    }

    private static IEnumerable<WatchedItem> Hosts() =>
        File.Exists(HostsPath) ? ParseHosts(File.ReadAllLines(HostsPath)).ToList() : [];

    /// <summary>Folders, file types and programs Microsoft Defender skips. Malware likes adding these. Admin only.</summary>
    private static IEnumerable<WatchedItem> DefenderExclusions()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Exclusions")
                         ?? throw new UnauthorizedAccessException();
        var list = new List<WatchedItem>();
        foreach (var (sub, label) in new[] { ("Paths", "Folder"), ("Extensions", "File type"), ("Processes", "Program"), ("IpAddresses", "IP address") })
        {
            using var key = root.OpenSubKey(sub);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
                list.Add(new WatchedItem(WatchKind.DefenderExclusion, $"{sub}|{name}", $"{label}: {name}", ""));
        }
        return list;
    }
}
