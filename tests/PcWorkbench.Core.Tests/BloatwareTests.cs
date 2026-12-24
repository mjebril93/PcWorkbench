using System.Xml.Linq;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Bloatware;

namespace PcWorkbench.Core.Tests;

/// <summary>Everything runs on a made-up list of apps: nothing on the PC is removed or added.</summary>
public sealed class BloatwareTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pcwb-bloat-").FullName;
    private readonly FakeStore _store = new();
    private readonly RemovedAppsStore _removed;
    private List<InstalledApp> _programs = [];
    private bool _oneDriveHoldsFiles;

    public BloatwareTests() => _removed = new RemovedAppsStore(Path.Combine(_dir, "removed.json"));
    public void Dispose() => Directory.Delete(_dir, true);

    private BloatwareService Service() => new(_store, () => _programs, _removed, () => _oneDriveHoldsFiles);

    private sealed class FakeStore : IStoreApps
    {
        public List<StorePackage> Apps = [];
        public List<string> Calls = [];
        public string? FailWith, ProvisionFailWith;
        public bool PretendOnly, CanRestoreLocally;
        public Task<IReadOnlyList<StorePackage>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<StorePackage>>(Apps.ToList());
        public Task RemoveAsync(string fullName, CancellationToken ct)
        {
            Calls.Add("remove " + fullName);
            if (FailWith is not null) throw new InvalidOperationException(FailWith);
            if (!PretendOnly) Apps.RemoveAll(a => a.FullName == fullName);
            return Task.CompletedTask;
        }
        public Task RemoveForNewUsersAsync(string name, CancellationToken ct)
        {
            Calls.Add("new users " + name);
            return ProvisionFailWith is null ? Task.CompletedTask : throw new InvalidOperationException(ProvisionFailWith);
        }
        public Task<bool> RestoreAsync(string family, CancellationToken ct)
        {
            if (CanRestoreLocally) Apps.Add(Pkg(family.Split('_')[0]));
            return Task.FromResult(CanRestoreLocally);
        }
    }

    private static StorePackage Pkg(string name, string version = "1.0") => new(name, $"{name}_{version}_x64__abc", $"{name}_abc", "Store", false, false, false, null);
    private static InstalledApp Program(string name, string publisher, string? uninstall = "x.exe") =>
        new(name, publisher, "1", null, null, uninstall, null, null, AppScope.Machine, "HKLM\\" + name);

    private const string Solitaire = "Microsoft.MicrosoftSolitaireCollection";

    [Theory]
    [InlineData(Solitaire, BloatGroup.Safe)]
    [InlineData("king.com.CandyCrushSaga", BloatGroup.Safe)]
    [InlineData("Microsoft.Copilot", BloatGroup.Choice)]
    [InlineData("MSTeams", BloatGroup.Choice)]
    [InlineData("AD2F1837.HPSupportAssistant", BloatGroup.Maker)]
    [InlineData("Microsoft.Paint", BloatGroup.Other)]
    [InlineData("Some.StrangerApp", BloatGroup.Other)]
    public void Apps_land_in_the_right_group(string name, BloatGroup group) => Assert.Equal(group, BloatwareService.Classify(Pkg(name))!.Group);

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("Microsoft.MicrosoftEdge.Stable")]
    [InlineData("Microsoft.VCLibs.140.00")]
    [InlineData("Microsoft.HEVCVideoExtension")]
    [InlineData("Microsoft.HEIFImageExtension")]
    [InlineData("Microsoft.XboxIdentityProvider")]
    [InlineData("Microsoft.GamingServices")]
    [InlineData("RealtekSemiconductorCorp.RealtekAudioControl")]
    [InlineData("NVIDIACorp.NVIDIAControlPanel")]
    public void Needed_parts_are_never_offered(string name) => Assert.Null(BloatwareService.Classify(Pkg(name)));

    [Fact]
    public void System_framework_and_locked_packages_are_never_offered()
    {
        Assert.Null(BloatwareService.Classify(Pkg(Solitaire) with { SignatureKind = "System" }));
        Assert.Null(BloatwareService.Classify(Pkg(Solitaire) with { NonRemovable = true }));
        Assert.Null(BloatwareService.Classify(Pkg(Solitaire) with { IsFramework = true }));
        Assert.Null(BloatwareService.Classify(Pkg("WinRAR.ShellExtension") with { HasStartEntry = false }));
    }

    [Theory]
    [InlineData("HP Support Assistant", "HP Inc.", true)]
    [InlineData("HP Audio Control", "HP Inc.", false)]
    [InlineData("Dell SupportAssist", "Dell Inc.", true)]
    [InlineData("Lenovo Touchpad Driver", "Lenovo", false)]
    [InlineData("McAfee LiveSafe", "McAfee, LLC", true)]
    [InlineData("MSI Afterburner 4.6", "MSI Co., LTD", false)]
    [InlineData("7-Zip", "Igor Pavlov", false)]
    [InlineData("Microsoft OneDrive", "Microsoft Corporation", true)]
    public void Classic_programs(string name, string publisher, bool listed) => Assert.Equal(listed, BloatCatalog.FindProgram(name, publisher) is not null);

    [Fact]
    public async Task OneDrive_is_blocked_while_it_holds_personal_folders()
    {
        _programs = [Program("Microsoft OneDrive", "Microsoft Corporation")];
        Assert.Null((await Service().ScanAsync()).Apps.Single().Blocked);
        _oneDriveHoldsFiles = true;
        Assert.NotNull((await Service().ScanAsync()).Apps.Single().Blocked);
    }

    [Theory]
    [InlineData(@"C:\Users\me\OneDrive\Desktop", @"C:\Users\me\OneDrive", true)]
    [InlineData(@"C:\Users\me\OneDrive", @"C:\Users\me\OneDrive\", true)]
    [InlineData(@"C:\Users\me\OneDrive old\Desktop", @"C:\Users\me\OneDrive", false)]
    [InlineData(@"C:\Users\me\Desktop", null, false)]
    public void Folder_inside_OneDrive(string folder, string? root, bool inside) => Assert.Equal(inside, OneDriveFolders.IsInside(folder, root));

    [Fact]
    public async Task Removing_remembers_the_app_and_uses_its_current_version()
    {
        _store.Apps = [Pkg(Solitaire), Pkg("Microsoft.Paint")];
        var service = Service();
        var app = (await service.ScanAsync()).Apps.First(a => a.Group == BloatGroup.Safe);
        _store.Apps[0] = Pkg(Solitaire, "2.0"); // updated while the page was open

        var result = Assert.Single(await service.RemoveAsync([app], alsoNewUsers: false));
        Assert.Null(result.Error);
        Assert.Equal([$"remove {Solitaire}_2.0_x64__abc"], _store.Calls);
        var scan = await service.ScanAsync();
        Assert.Equal("Paint", Assert.Single(scan.Apps).Name);
        Assert.Equal("Solitaire & Casual Games", Assert.Single(scan.Removed).Name);
    }

    [Fact]
    public async Task Removing_refuses_a_protected_app_even_when_asked()
    {
        _store.Apps = [Pkg("Microsoft.WindowsStore")];
        var forced = new BloatApp("Store", "", BloatGroup.Safe, _store.Apps[0], null);
        Assert.NotNull((await Service().RemoveAsync([forced], false)).Single().Error);
        Assert.Empty(_store.Calls);
        Assert.Empty(_removed.All);
    }

    [Fact]
    public async Task Failures_are_reported_and_not_remembered()
    {
        _store.Apps = [Pkg(Solitaire)];
        var service = Service();
        var apps = (await service.ScanAsync()).Apps;
        _store.FailWith = "In use.";
        Assert.Equal("In use.", (await service.RemoveAsync(apps, false)).Single().Error);
        _store.FailWith = null;
        _store.PretendOnly = true;
        Assert.NotNull((await service.RemoveAsync(apps, false)).Single().Error);
        Assert.Empty(_removed.All);
    }

    [Fact]
    public async Task New_accounts_only_when_asked_and_a_failure_there_is_a_note()
    {
        _store.Apps = [Pkg(Solitaire)];
        _store.ProvisionFailWith = "Denied.";
        var service = Service();
        var r = (await service.RemoveAsync((await service.ScanAsync()).Apps, true)).Single();
        Assert.Contains("new users " + Solitaire, _store.Calls);
        Assert.Null(r.Error);
        Assert.Contains("Denied.", r.Note);
    }

    [Fact]
    public async Task An_app_that_returns_is_marked_and_announced_once()
    {
        _store.Apps = [Pkg(Solitaire)];
        var service = Service();
        await service.RemoveAsync((await service.ScanAsync()).Apps, false);
        Assert.Empty(await service.NewlyReturnedAsync());

        _store.Apps = [Pkg(Solitaire, "3.0")];
        Assert.Equal(["Solitaire & Casual Games"], await service.NewlyReturnedAsync());
        Assert.Empty(await service.NewlyReturnedAsync());
        var app = (await service.ScanAsync()).Apps.Single();
        Assert.True(app.CameBack);

        service.Keep(app);
        Assert.False((await service.ScanAsync()).Apps.Single().CameBack);
    }

    [Fact]
    public async Task Getting_an_app_back_from_this_PC()
    {
        _removed.Put(new RemovedApp(Solitaire + "_abc", "Solitaire", DateTime.Now));
        _store.CanRestoreLocally = true;
        Assert.True(await Service().RestoreAsync(_removed.All.Single()));
        Assert.Empty(_removed.All);
        Assert.False((await Service().ScanAsync()).Apps.Single().CameBack);
    }

    [Fact]
    public async Task Getting_an_app_back_through_the_Store_is_not_a_return()
    {
        _removed.Put(new RemovedApp(Solitaire + "_abc", "Solitaire", DateTime.Now));
        var service = Service();
        Assert.False(await service.RestoreAsync(_removed.All.Single()));
        Assert.Single((await service.ScanAsync()).Removed); // still offered until it's installed

        _store.Apps = [Pkg(Solitaire)];
        Assert.Empty(await service.NewlyReturnedAsync());
        Assert.False((await service.ScanAsync()).Apps.Single().CameBack);
        Assert.Empty(_removed.All);
    }

    [Theory]
    [InlineData("Microsoft.Paint_11.2_x64__8wekyb3d8bbwe", true)]
    [InlineData("a'; Remove-Item C:\\ #", false)]
    [InlineData("name\n", false)]
    [InlineData("-Name", false)]
    [InlineData("", false)]
    public void Only_plain_names_reach_a_command(string name, bool safe) => Assert.Equal(safe, WindowsStoreApps.IsSafeName(name));

    [Fact]
    public void Reads_Windows_list()
    {
        var p = Assert.Single(WindowsStoreApps.Parse("""[{"Name":"A","PackageFullName":"A_1","PackageFamilyName":"A_x","SignatureKind":"Store","NonRemovable":true,"IsFramework":false,"IsResourcePackage":false,"InstallLocation":null}]"""));
        Assert.True(p.NonRemovable);
        Assert.Equal("A_x", p.FamilyName);
    }

    [Fact]
    public void Errors_are_explained() =>
        Assert.Contains("in use", WindowsStoreApps.Explain("Deployment failed with HRESULT: 0x80073D02, ..."), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Manifest_gives_name_logo_and_start_entry()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Assets"));
        string logo = Path.Combine(_dir, "Assets", "Logo.scale-200.png");
        File.WriteAllText(logo, "");
        File.WriteAllText(Path.Combine(_dir, "Assets", "Logo.contrast-black_scale-200.png"), "");
        XDocument Manifest(string entry) => XDocument.Parse($"""
            <Package xmlns="urn:a" xmlns:uap="urn:b"><Properties><DisplayName>Package</DisplayName></Properties>
            <Applications><Application><uap:VisualElements DisplayName="ms-resource:AppName" Square44x44Logo="Assets\Logo.png" {entry}/></Application></Applications></Package>
            """);
        var p = Pkg("X.Y") with { InstallLocation = _dir };
        var app = WindowsStoreApps.ReadManifest(p, Manifest(""), r => r == "ms-resource:AppName" ? "My app" : null);
        Assert.Equal("My app", app.DisplayName);
        Assert.Equal(logo, app.LogoPath);
        Assert.True(app.HasStartEntry);
        var part = WindowsStoreApps.ReadManifest(p, Manifest("AppListEntry=\"none\""), _ => null);
        Assert.Equal("Package", part.DisplayName);
        Assert.False(part.HasStartEntry);
        Assert.Null(WindowsStoreApps.FindLogo(_dir, @"..\outside.png"));
    }
}
