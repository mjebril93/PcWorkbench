using Microsoft.Win32;
using PcWorkbench.Core.Shell;

namespace PcWorkbench.Core.Tests;

public sealed class ContextMenuManagerTests : IDisposable
{
    private const string Base = @"Software\PcWorkbenchTests\ContextMenu";
    private const string User = Base + @"\UserClasses";
    private const string Machine = Base + @"\MachineClasses";
    private const string Blocked = Base + @"\Blocked";
    private readonly ContextMenuManager _manager = new(User, Machine, Blocked);

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(Base, false);

    private static void Verb(string root, string cls, string verb, string text, string command)
    {
        using var k = Registry.CurrentUser.CreateSubKey($@"{root}\{cls}\shell\{verb}");
        k.SetValue("MUIVerb", text);
        using var c = k.CreateSubKey("command");
        c.SetValue(null, command);
    }

    [Fact]
    public void Lists_and_toggles_a_command_verb_with_LegacyDisable()
    {
        Verb(User, "Directory", "OpenInTool", "Open in &Tool", "\"C:\\Tools\\tool.exe\" \"%1\"");

        var e = Assert.Single(_manager.GetEntries(), x => x.Name == "Open in Tool");
        Assert.Equal(MenuEntryKind.Command, e.Kind);
        Assert.Equal(["Folders"], e.Locations);
        Assert.Equal(@"C:\Tools\tool.exe", e.FilePath);
        Assert.True(e.FileMissing);
        Assert.True(e.Enabled);
        Assert.False(e.IsMachineWide);
        Assert.False(ContextMenuManager.NeedsAdmin(e));

        _manager.SetEnabled(e, false);
        using (var k = Registry.CurrentUser.OpenSubKey($@"{User}\Directory\shell\OpenInTool"))
            Assert.NotNull(k!.GetValue("LegacyDisable"));
        Assert.False(_manager.GetEntries().Single(x => x.Name == "Open in Tool").Enabled);

        _manager.SetEnabled(e, true);
        using (var k = Registry.CurrentUser.OpenSubKey($@"{User}\Directory\shell\OpenInTool"))
            Assert.Null(k!.GetValue("LegacyDisable"));
        // The command itself is untouched.
        using (var c = Registry.CurrentUser.OpenSubKey($@"{User}\Directory\shell\OpenInTool\command"))
            Assert.Equal("\"C:\\Tools\\tool.exe\" \"%1\"", c!.GetValue(null));
    }

    [Fact]
    public void Groups_one_shell_extension_across_places_and_blocks_it_by_clsid()
    {
        const string clsid = "{11111111-2222-3333-4444-555555555555}";
        foreach (var cls in new[] { "*", "Directory" })
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"{Machine}\{cls}\shellex\ContextMenuHandlers\Zipper");
            k.SetValue(null, clsid);
        }

        var e = Assert.Single(_manager.GetEntries(), x => x.Clsid == clsid);
        Assert.Equal("Zipper", e.Name);
        Assert.Equal(["Files", "Folders"], e.Locations);
        Assert.True(e.Enabled);
        Assert.True(ContextMenuManager.NeedsAdmin(e));

        _manager.SetEnabled(e, false);
        using (var b = Registry.CurrentUser.OpenSubKey(Blocked))
            Assert.NotNull(b!.GetValue(clsid));
        Assert.False(_manager.GetEntries().Single(x => x.Clsid == clsid).Enabled);

        _manager.SetEnabled(e, true);
        Assert.True(_manager.GetEntries().Single(x => x.Clsid == clsid).Enabled);
        // Handler registrations are never deleted.
        Assert.NotNull(Registry.CurrentUser.OpenSubKey($@"{Machine}\Directory\shellex\ContextMenuHandlers\Zipper"));
    }

    [Fact]
    public void Reads_this_pcs_real_menu()
    {
        var real = new ContextMenuManager().GetEntries();
        Assert.Contains(real, e => e.Kind == MenuEntryKind.ShellExtension);
        Assert.Contains(real, e => e.Kind == MenuEntryKind.Command && e.IsWindows);
    }
}
