namespace PcWorkbench.Core.Cleaner;

/// <summary>The built-in list of cleanable locations. Paths are resolved for the current user and machine.</summary>
public static class JunkCatalog
{
    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    public static IReadOnlyList<JunkCategory> Build()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string userTemp = Path.GetFullPath(Path.GetTempPath());

        var list = new List<JunkCategory>
        {
            new("user-temp", "Your temporary files",
                "Leftovers in your Temp folder.",
                JunkGroup.Windows, [new(userTemp, MinAge: OneDay)], UsesAge: true),

            new("windows-temp", "Windows temporary files",
                "Leftovers in C:\\Windows\\Temp.",
                JunkGroup.Windows, [new(Path.Combine(windows, "Temp"), MinAge: OneDay)], RequiresAdmin: true, UsesAge: true),

            new("windows-update", "Windows Update downloads",
                "Update packages already installed. Windows downloads them again if it ever needs them.",
                JunkGroup.Windows, [new(Path.Combine(windows, "SoftwareDistribution", "Download"), MinAge: TimeSpan.FromDays(2))],
                RequiresAdmin: true, UsesAge: true),

            new("delivery-optimization", "Delivery Optimization cache",
                "Update pieces Windows keeps to share with other PCs.",
                JunkGroup.Windows,
                [new(Path.Combine(windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"))],
                RequiresAdmin: true),

            new("thumbnails", "Thumbnail cache",
                "Picture previews in Explorer. Rebuilt automatically; files in use by Explorer are skipped.",
                JunkGroup.Windows,
                [new(Path.Combine(local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db", Recursive: false)],
                SelectedByDefault: false),

            new("crash-reports", "Crash dumps and error reports",
                "Memory dumps and Windows Error Reporting files from crashed apps.",
                JunkGroup.System,
                [
                    new(Path.Combine(local, "CrashDumps")),
                    new(Path.Combine(local, @"Microsoft\Windows\WER\ReportArchive")),
                    new(Path.Combine(local, @"Microsoft\Windows\WER\ReportQueue")),
                    new(Path.Combine(programData, @"Microsoft\Windows\WER\ReportArchive")),
                    new(Path.Combine(programData, @"Microsoft\Windows\WER\ReportQueue")),
                ], UsesAge: true),

            new("system-dumps", "System crash dumps",
                "Blue-screen memory dumps (Minidump folder and MEMORY.DMP). Keep them if you are troubleshooting crashes.",
                JunkGroup.System,
                [
                    new(Path.Combine(windows, "Minidump")),
                    new(windows, "MEMORY.DMP", Recursive: false),
                ],
                RequiresAdmin: true, SelectedByDefault: false, UsesAge: true),

            new("shader-cache", "GPU shader caches",
                "DirectX and NVIDIA shader caches. Games rebuild them, which can cause brief stutter on first launch.",
                JunkGroup.System,
                [
                    new(Path.Combine(local, "D3DSCache")),
                    new(Path.Combine(local, @"NVIDIA\DXCache")),
                    new(Path.Combine(local, @"NVIDIA\GLCache")),
                    new(Path.Combine(local, @"AMD\DxCache")),
                ],
                SelectedByDefault: false),

            new("recycle-bin", "Recycle Bin",
                "Files you already deleted, on all drives.",
                JunkGroup.Windows, [], Kind: JunkKind.RecycleBin),
        };

        AddChromium(list, "chrome", "Google Chrome", Path.Combine(local, @"Google\Chrome\User Data"), "chrome");
        AddChromium(list, "edge", "Microsoft Edge", Path.Combine(local, @"Microsoft\Edge\User Data"), "msedge");
        AddChromium(list, "brave", "Brave", Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data"), "brave");
        AddFirefox(list, Path.Combine(local, @"Mozilla\Firefox\Profiles"));

        return list;
    }

    // Cache folders only. Cookies, history, passwords and sessions live elsewhere and are never touched.
    private static void AddChromium(List<JunkCategory> list, string id, string name, string userData, string process)
    {
        if (!Directory.Exists(userData)) return;
        var targets = new List<JunkTarget>();
        foreach (string profile in ChromiumProfiles(userData))
        {
            targets.Add(new(Path.Combine(profile, "Cache")));
            targets.Add(new(Path.Combine(profile, "Code Cache")));
            targets.Add(new(Path.Combine(profile, "GPUCache")));
        }
        targets.Add(new(Path.Combine(userData, "ShaderCache")));
        targets.Add(new(Path.Combine(userData, "GrShaderCache")));
        list.Add(new($"browser-{id}", $"{name} cache",
            "Cached web pages and images for all profiles. Logins, cookies and history are kept.",
            JunkGroup.Browsers, targets, BlockingProcesses: [process], BlockingAppName: name));
    }

    private static IEnumerable<string> ChromiumProfiles(string userData)
    {
        foreach (string dir in SafeDirectories(userData))
        {
            string n = Path.GetFileName(dir);
            if (n == "Default" || n.StartsWith("Profile ", StringComparison.Ordinal) || n == "Guest Profile")
                yield return dir;
        }
    }

    private static void AddFirefox(List<JunkCategory> list, string profiles)
    {
        if (!Directory.Exists(profiles)) return;
        var targets = SafeDirectories(profiles)
            .SelectMany(p => new JunkTarget[] { new(Path.Combine(p, "cache2")), new(Path.Combine(p, "startupCache")) })
            .ToList();
        list.Add(new("browser-firefox", "Mozilla Firefox cache",
            "Cached web pages and images for all profiles. Logins, cookies and history are kept.",
            JunkGroup.Browsers, targets, BlockingProcesses: ["firefox"], BlockingAppName: "Firefox"));
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try { return Directory.GetDirectories(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
