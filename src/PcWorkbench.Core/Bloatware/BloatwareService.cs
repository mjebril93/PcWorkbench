using System.Text.Json;
using Microsoft.Win32;
using PcWorkbench.Core.Apps;

namespace PcWorkbench.Core.Bloatware;

/// <summary>One line on the page: either a Store app (removed here) or a classic program (opens its own uninstaller).</summary>
public sealed record BloatApp(string Name, string Description, BloatGroup Group, StorePackage? Package, InstalledApp? Program)
{
    /// <summary>Removed here before, and Windows has put it back.</summary>
    public bool CameBack { get; init; }
    /// <summary>Why it can't be removed right now; null when it can.</summary>
    public string? Blocked { get; init; }
}

/// <summary>An app removed from this page.</summary>
public sealed record RemovedApp(string FamilyName, string Name, DateTime RemovedAt)
{
    /// <summary>The user asked for it back through the Store, so it turning up again is expected.</summary>
    public bool Restoring { get; init; }
    /// <summary>The user was already told it came back.</summary>
    public bool Notified { get; init; }
}

public sealed record BloatScan(IReadOnlyList<BloatApp> Apps, IReadOnlyList<RemovedApp> Removed);

/// <param name="Error">Null when it was removed.</param>
/// <param name="Note">Something that didn't go fully as asked although the app is gone.</param>
public sealed record RemoveResult(BloatApp App, string? Error, string? Note = null);

/// <summary>Remembers what was removed, in one small file.</summary>
public sealed class RemovedAppsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _lock = new();

    public RemovedAppsStore(string? path = null) =>
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "bloatware-removed.json");

    public IReadOnlyList<RemovedApp> All { get { lock (_lock) return Load(); } }

    public void Put(RemovedApp app) => Change(l => { l.RemoveAll(a => Same(a, app.FamilyName)); l.Add(app); });
    public void Forget(string familyName) => Change(l => l.RemoveAll(a => Same(a, familyName)));

    private static bool Same(RemovedApp a, string family) => a.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase);

    private void Change(Action<List<RemovedApp>> change)
    {
        lock (_lock)
        {
            var list = Load();
            change(list);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(list, Json));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private List<RemovedApp> Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<List<RemovedApp>>(File.ReadAllText(_path)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}

public sealed class BloatwareService(IStoreApps store, Func<IReadOnlyList<InstalledApp>> programs, RemovedAppsStore removed, Func<bool>? filesInOneDrive = null)
{
    private readonly Func<bool> _filesInOneDrive = filesInOneDrive ?? OneDriveFolders.HoldsPersonalFolders;

    public bool HasHistory => removed.All.Count > 0;

    public async Task<BloatScan> ScanAsync(CancellationToken ct = default)
    {
        var packages = await store.ListAsync(ct);
        var history = removed.All;
        // Asked for back through the Store, and it arrived: nothing left to remember.
        foreach (var r in history.Where(r => r.Restoring && IsInstalled(packages, r.FamilyName))) removed.Forget(r.FamilyName);
        history = removed.All;

        var apps = new List<BloatApp>();
        foreach (var p in packages)
        {
            if (Classify(p) is not { } info) continue;
            apps.Add(new BloatApp(info.Name ?? p.DisplayName ?? p.Name, info.Description, info.Group, p, null)
            {
                CameBack = history.Any(r => r.FamilyName.Equals(p.FamilyName, StringComparison.OrdinalIgnoreCase)),
            });
        }

        var installed = await Task.Run(programs, ct);
        bool? inOneDrive = null;
        foreach (var a in installed)
        {
            if (BloatCatalog.FindProgram(a.Name, a.Publisher) is not { } info) continue;
            string? blocked = !a.CanUninstall ? "It has no uninstaller."
                : a.Name.Equals(BloatCatalog.OneDriveName, StringComparison.OrdinalIgnoreCase) && (inOneDrive ??= _filesInOneDrive())
                    ? "Your Desktop, Documents or Pictures folder is kept in OneDrive. Turn off its folder backup first, or your files will seem to disappear."
                    : null;
            apps.Add(new BloatApp(a.Name, info.Description, info.Group, null, a) { Blocked = blocked });
        }

        return new BloatScan(
            apps.OrderBy(a => a.Group).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            history.Where(r => !IsInstalled(packages, r.FamilyName)).OrderByDescending(r => r.RemovedAt).ToList());
    }

    /// <summary>What to show for a Store app; null when it must not or need not be offered.</summary>
    public static BloatInfo? Classify(StorePackage p)
    {
        if (!CanRemove(p)) return null;
        if (BloatCatalog.FindStoreApp(p.Name) is { } known) return known;
        return p.HasStartEntry ? new(BloatGroup.Other, null, "Not on PcWorkbench's list. You may have installed it yourself.") : null;
    }

    public static bool CanRemove(StorePackage p) =>
        !p.NonRemovable && !p.IsFramework && !p.IsResourcePackage && p.SignatureKind != "System" && !BloatCatalog.IsProtected(p.Name);

    /// <summary>
    /// Removes Store apps one by one. Each is looked up and checked again right before removing, and counts as removed only once
    /// Windows no longer lists it.
    /// </summary>
    public async Task<IReadOnlyList<RemoveResult>> RemoveAsync(IReadOnlyList<BloatApp> apps, bool alsoNewUsers, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var tried = new List<(BloatApp App, string? Error, string? Note)>();
        var current = await store.ListAsync(ct);
        int n = 0;
        foreach (var app in apps.Where(a => a.Package is not null))
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"Removing {app.Name} ({++n} of {apps.Count})");
            var now = current.FirstOrDefault(p => p.FamilyName.Equals(app.Package!.FamilyName, StringComparison.OrdinalIgnoreCase));
            if (now is null) { tried.Add((app, null, null)); continue; }
            if (!CanRemove(now)) { tried.Add((app, "Windows or other apps need it.", null)); continue; }
            try
            {
                await store.RemoveAsync(now.FullName, ct);
            }
            catch (InvalidOperationException e)
            {
                tried.Add((app, e.Message, null));
                continue;
            }
            // Saved straight away, so it can be brought back even if PcWorkbench is closed halfway.
            removed.Put(new RemovedApp(now.FamilyName, app.Name, DateTime.Now));
            string? note = null;
            if (alsoNewUsers)
            {
                try { await store.RemoveForNewUsersAsync(now.Name, ct); }
                catch (InvalidOperationException e) { note = "Removed for you, but new accounts will still get it: " + e.Message; }
            }
            tried.Add((app, null, note));
        }

        var after = await store.ListAsync(ct);
        var results = new List<RemoveResult>();
        foreach (var (app, error, note) in tried)
        {
            bool still = IsInstalled(after, app.Package!.FamilyName);
            if (error is null && still) removed.Forget(app.Package.FamilyName);
            results.Add(new RemoveResult(app, error ?? (still ? "Windows said it was removed, but it's still installed." : null), note));
        }
        return results;
    }

    /// <summary>True when it's back; false when it has to come from the Store (see <see cref="StoreLink"/>).</summary>
    public async Task<bool> RestoreAsync(RemovedApp app, CancellationToken ct = default)
    {
        if (await store.RestoreAsync(app.FamilyName, ct) && IsInstalled(await store.ListAsync(ct), app.FamilyName))
        {
            removed.Forget(app.FamilyName);
            return true;
        }
        removed.Put(app with { Restoring = true });
        return false;
    }

    /// <summary>Keep an app that came back: stop mentioning it.</summary>
    public void Keep(BloatApp app)
    {
        if (app.Package is { } p) removed.Forget(p.FamilyName);
    }

    /// <summary>Apps that came back since they were removed and haven't been mentioned yet. Each is returned once.</summary>
    public async Task<IReadOnlyList<string>> NewlyReturnedAsync(CancellationToken ct = default)
    {
        var waiting = removed.All.Where(r => !r.Restoring && !r.Notified).ToList();
        if (waiting.Count == 0) return [];
        var packages = await store.ListAsync(ct);
        var back = waiting.Where(r => IsInstalled(packages, r.FamilyName)).ToList();
        foreach (var r in back) removed.Put(r with { Notified = true });
        return back.Select(r => r.Name).ToList();
    }

    public static string StoreLink(string familyName) => "ms-windows-store://pdp/?PFN=" + Uri.EscapeDataString(familyName);

    private static bool IsInstalled(IReadOnlyList<StorePackage> packages, string family) =>
        packages.Any(p => p.FamilyName.Equals(family, StringComparison.OrdinalIgnoreCase));
}

public static class OneDriveFolders
{
    public static bool HoldsPersonalFolders()
    {
        var roots = new List<string?>
        {
            Environment.GetEnvironmentVariable("OneDrive"),
            Environment.GetEnvironmentVariable("OneDriveConsumer"),
            Environment.GetEnvironmentVariable("OneDriveCommercial"),
        };
        using (var accounts = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts"))
        {
            foreach (string name in accounts?.GetSubKeyNames() ?? [])
            {
                using var key = accounts!.OpenSubKey(name);
                roots.Add(key?.GetValue("UserFolder") as string);
            }
        }
        string[] folders =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        ];
        return folders.Any(f => roots.Any(r => IsInside(f, r)));
    }

    public static bool IsInside(string folder, string? root)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(root)) return false;
        string r = root.TrimEnd('\\') + "\\";
        return (folder.TrimEnd('\\') + "\\").StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }
}
