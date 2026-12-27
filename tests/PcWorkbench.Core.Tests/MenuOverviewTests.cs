using PcWorkbench.Core.Shell;

namespace PcWorkbench.Core.Tests;

public class MenuOverviewTests
{
    private static ContextMenuEntry Cmd(string name, string cls, string verb, string? file, string? publisher = null, bool windows = false, bool on = true) =>
        new($"cmd:{cls}\\{verb}", MenuEntryKind.Command, name, [ContextMenuManager.Places.First(p => p.Class == cls).Label], file, publisher, windows, on, true, null, [$@"HKLM\Software\Classes\{cls}\shell\{verb}"]);

    private static ContextMenuEntry Ext(string name, string key, string? file, string? publisher, bool windows, params string[] places) =>
        new("ext:" + key, MenuEntryKind.ShellExtension, name, places, file, publisher, windows, true, true, "{11111111-2222-3333-4444-555555555555}", [$@"HKLM\Software\Classes\*\shellex\ContextMenuHandlers\{key}"]);

    // A file that exists on any PC, so nothing here counts as a leftover.
    private static readonly string Here = Environment.ProcessPath!;
    private static IReadOnlyList<MenuApp> Build(params ContextMenuEntry[] e) => MenuOverview.Build(e, _ => "WizTree");

    [Fact]
    public void One_row_per_entry_with_its_places()
    {
        var app = Assert.Single(Build(Cmd("WizTree", "Directory", "WizTree", Here), Cmd("WizTree", "Folder", "WizTree", Here),
            Cmd("WizTree", "Directory\\Background", "WizTree", Here, on: false), Cmd("WizTree", "Drive", "WizTree", Here), Cmd("Open here", "Drive", "x", Here)));
        Assert.Equal(("WizTree", MenuSection.Apps), (app.Name, app.Section));
        Assert.Equal(["Open here", "WizTree"], app.Rows.Select(r => r.Name));
        var row = app.Rows[1];
        Assert.True(row.PerPlace);
        Assert.Equal(["Folders", "Empty space", "Drives"], row.Spots.Select(s => s.Label));
        // Hiding it on folders takes away the entry shared with drives too, but drives have their own and keep it.
        Assert.Equal(["cmd:Directory\\WizTree", "cmd:Folder\\WizTree"], row.ToSwitch(row.Spots[0], on: false).Select(e => e.Id));
        Assert.Equal(["cmd:Directory\\WizTree"], row.ToSwitch(row.Spots[0], on: true).Select(e => e.Id));
        Assert.Equal(4, row.Entries.Count());
        Assert.False(app.Rows[0].PerPlace);
    }

    [Fact]
    public void Cryptic_names_become_plain()
    {
        var apps = MenuOverview.Build(
        [
            Ext("EPP", "EPP", Here, "Microsoft Corporation", false, "Files", "Folders", "Drives"),
            Cmd("TeraCopy.Folder", "Drive", "TeraCopy.Folder", Here), Cmd("TeraCopy", "AllFilesystemObjects", "TeraCopy", Here),
        ], _ => "TeraCopy");
        Assert.Equal(["Microsoft Defender", "TeraCopy"], apps.Select(a => a.Name));
        Assert.Equal("Scan with Microsoft Defender", apps[0].Rows.Single().Name);
        Assert.False(apps[0].Rows[0].PerPlace);   // an add-on is one switch for every place
        Assert.Equal("Files, folders and drives", apps[0].Rows[0].Spots.Single().Label);
        Assert.Equal(["Files and folders", "Drives"], apps[1].Rows.Single().Spots.Select(s => s.Label));
    }

    [Fact]
    public void Windows_leftovers_and_drivers_go_where_they_belong()
    {
        string driver = Path.Combine(Directory.CreateTempSubdirectory("pcw-menu-").FullName, "nvshext.dll");
        File.WriteAllText(driver, "");
        var hidden = Cmd("explore", "Folder", "explore", null, windows: true) with { NeverShown = true };
        var apps = MenuOverview.Build(
        [
            hidden, Cmd("Ouvrir", "Folder", "open", null, "Microsoft Corporation", true), Cmd("Something new", "*", "newthing", null, null, true),
            Cmd("Manage BitLocker", "Drive", "manage-bde", null, null, true), Cmd("Turn on BitLocker", "Drive", "encrypt-bde", null, null, true),
            Ext("NVIDIA CPL Context Menu Extension", "NvCpl", driver, "NVIDIA Corporation", true, "Folder background"),
            Cmd("Open in Tool", "Directory", "Tool", @"C:\Program Files\Old Tool\bin\tool.exe"),
        ]);
        Directory.Delete(Path.GetDirectoryName(driver)!, recursive: true);
        Assert.Equal(MenuSection.Leftovers, apps[0].Section);
        Assert.Equal("Old Tool", apps[0].Name);
        Assert.Contains(apps, a => a.Name == "NVIDIA Control Panel");
        var windows = apps[^1];
        Assert.Equal(["Open", "BitLocker", "Something new"], windows.Rows.Select(r => r.Name));   // the ones you'd miss first
        Assert.NotNull(windows.Rows[0].Miss);
    }

    [Fact]
    public void Everything_on_this_pc_is_shown_once()
    {
        var entries = new ContextMenuManager().GetEntries().Where(e => !e.NeverShown).ToList();
        var shown = MenuOverview.Build(entries).SelectMany(a => a.Rows).SelectMany(r => r.Entries).DistinctBy(e => e.Id).ToList();
        Assert.Equal(entries.Select(e => e.Id).Order(), shown.Select(e => e.Id).Order());
    }
}
