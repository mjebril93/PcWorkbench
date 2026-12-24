using PcWorkbench.Core.Apps;

namespace PcWorkbench.Core.Bloatware;

/// <summary>Safe = fine to remove for nearly everyone; Choice = says what you'd lose; Maker = added by the PC maker; Other = not judged.</summary>
public enum BloatGroup { Safe, Choice, Maker, Other }

/// <summary>What the catalog says about an app. <paramref name="Name"/> is null when the app's own name should be shown.</summary>
public sealed record BloatInfo(BloatGroup Group, string? Name, string Description);

/// <summary>
/// The hand-kept list of apps that come with Windows or a new PC. Only the Safe group is ever ticked by default.
/// Anything in <see cref="IsProtected"/> can't be removed from PcWorkbench at all.
/// </summary>
public static class BloatCatalog
{
    public const string OneDriveName = "Microsoft OneDrive";

    private const string Promoted = "Often added by Windows as a promotion. Keep it if you use it.";
    private const string Tool = "A Windows tool most people keep.";

    // Package name (or "prefix*") -> what it is. Exact names are looked up before prefixes.
    private static readonly (string Pattern, BloatInfo Info)[] Store =
    [
        Safe("Microsoft.MicrosoftSolitaireCollection", "Solitaire & Casual Games", "Card games with ads."),
        Safe("Microsoft.BingNews", "Microsoft News", "News headlines with ads."),
        Safe("Microsoft.BingFinance", "Microsoft Money", "Stock prices and finance news."),
        Safe("Microsoft.BingSports", "Microsoft Sports", "Sports news and scores."),
        Safe("Microsoft.BingTravel", "Microsoft Travel", "Travel ideas; discontinued."),
        Safe("Clipchamp.Clipchamp", "Clipchamp", "Microsoft's video editor. Keep it if you edit videos with it."),
        Safe("Microsoft.GetHelp", "Get Help", "Opens Microsoft's support pages and chat."),
        Safe("Microsoft.Getstarted", "Tips", "Tips about Windows features."),
        Safe("Microsoft.People", "People", "The old contacts app; discontinued."),
        Safe("Microsoft.WindowsFeedbackHub", "Feedback Hub", "Sends feedback to Microsoft."),
        Safe("Microsoft.WindowsMaps", "Windows Maps", "Discontinued maps app."),
        Safe("Microsoft.MixedReality.Portal", "Mixed Reality Portal", "For Windows Mixed Reality headsets, which are discontinued."),
        Safe("Microsoft.3DBuilder", "3D Builder", "Simple 3D models for 3D printing."),
        Safe("Microsoft.Microsoft3DViewer", "3D Viewer", "Shows 3D models."),
        Safe("Microsoft.Print3D", "Print 3D", "Prepares models for 3D printing."),
        Safe("Microsoft.OneConnect", "Mobile Plans", "Buys mobile data for PCs with a SIM."),
        Safe("Microsoft.Messaging", "Microsoft Messaging", "The old text message app; discontinued."),
        Safe("Microsoft.SkypeApp", "Skype", "Skype was shut down in 2025."),
        Safe("Microsoft.Wallet", "Microsoft Pay", "Discontinued."),
        Safe("Microsoft.Windows.DevHome", "Dev Home", "A dashboard for programmers; discontinued."),
        Safe("king.com.*", null, "A promoted game (Candy Crush and similar). Progress saved only on this PC is lost."),

        Choice("Microsoft.Copilot", "Copilot", "Microsoft's AI assistant app."),
        Choice("Microsoft.MicrosoftOfficeHub", "Microsoft 365 Copilot", "A start page for Office. Word, Excel and the rest keep working without it."),
        Choice("Microsoft.OutlookForWindows", "Outlook (new)", "You'd lose Windows' mail and calendar app. Your mail stays on its server."),
        Choice("microsoft.windowscommunicationsapps", "Mail and Calendar", "The old mail app, replaced by Outlook. Anything stored only in it is lost."),
        Choice("MSTeams", "Microsoft Teams", "Chats and meetings. Keep it if work, school or family use it."),
        Choice("MicrosoftTeams", "Microsoft Teams (personal)", "The old Teams for home use."),
        Choice("Microsoft.YourPhone", "Phone Link", "You'd lose phone messages, calls and photos on the PC."),
        Choice("MicrosoftWindows.CrossDevice", "Cross Device Experience", "Works with Phone Link: your phone's files in File Explorer and its camera as a webcam."),
        Choice("Microsoft.GamingApp", "Xbox", "Needed to install and start PC Game Pass games."),
        Choice("Microsoft.XboxApp", "Xbox Console Companion", "The old Xbox app."),
        Choice("Microsoft.XboxGamingOverlay", "Xbox Game Bar", "You'd lose Win+G: game recording, screenshots and overlays."),
        Choice("Microsoft.Edge.GameAssist", "Edge Game Assist", "A small browser on top of games, inside Game Bar."),
        Choice("MicrosoftWindows.Client.WebExperience", "Widgets", "You'd lose the widgets board and the weather on the taskbar."),
        Choice("Microsoft.BingWeather", "Weather", "The weather forecast app."),
        Choice("Microsoft.BingSearch", "Bing search in Windows", "Web results in Start search."),
        Choice("Microsoft.MixedRealityLink", "Mixed Reality Link", "Shows this PC inside a Meta Quest headset."),
        Choice("Microsoft.ZuneVideo", "Movies & TV", "Plays videos, and films bought from Microsoft."),
        Choice("Microsoft.PowerAutomateDesktop", "Power Automate", "Automates clicks and typing."),
        Choice("Microsoft.Todos", "Microsoft To Do", "Your lists stay in your Microsoft account."),
        Choice("Microsoft.MicrosoftStickyNotes", "Sticky Notes", "Notes that aren't synced to a Microsoft account are lost."),
        Choice("Microsoft.Office.OneNote", "OneNote for Windows 10", "Notebooks that haven't synced are lost."),
        Choice("MicrosoftCorporationII.MicrosoftFamily", "Family Safety", "Parental controls. Keep it if you use screen time limits."),
        Choice("MicrosoftCorporationII.QuickAssist", "Quick Assist", "Lets someone help you by controlling your screen."),
        Choice("7EE7776C.LinkedInforWindows", "LinkedIn", Promoted),
        Choice("SpotifyAB.SpotifyMusic", "Spotify", Promoted),
        Choice("4DF9E0F8.Netflix", "Netflix", Promoted),
        Choice("Disney.*", null, Promoted),
        Choice("AmazonVideo.PrimeVideo", "Prime Video", Promoted),
        Choice("BytedancePte.Ltd.TikTok", "TikTok", Promoted),
        Choice("FACEBOOK.*", null, Promoted),
        Choice("5319275A.WhatsAppDesktop", "WhatsApp", Promoted),

        Maker("AD2F1837.*", "HP"),
        Maker("DellInc.*", "Dell"),
        Maker("E046963F.*", "Lenovo"),
        Maker("E0469640.*", "Lenovo"),
        Maker("B9ECED6F.*", "Asus"),
        Maker("AcerIncorporated.*", "Acer"),
        Maker("9426MICRO-STARINTERNATION.*", "MSI"),
        Maker("SAMSUNGELECTRONICSCO.LTD.*", "Samsung"),
        ("5A894077.McAfeeSecurity", new(BloatGroup.Maker, "McAfee", Trial)),

        Other("Microsoft.WindowsCalculator", "Calculator"),
        Other("Microsoft.WindowsNotepad", "Notepad"),
        Other("Microsoft.Paint", "Paint"),
        Other("Microsoft.Windows.Photos", "Photos"),
        Other("Microsoft.WindowsCamera", "Camera"),
        Other("Microsoft.ScreenSketch", "Snipping Tool"),
        Other("Microsoft.WindowsAlarms", "Clock"),
        Other("Microsoft.WindowsSoundRecorder", "Sound Recorder"),
        Other("Microsoft.ZuneMusic", "Media Player"),
        Other("Microsoft.WindowsTerminal", "Terminal"),
    ];

    private const string Trial = "Antivirus that often comes as a trial. When it's gone, Windows' own antivirus takes over.";

    // Removing these breaks Windows, the Store, other apps, games or hardware.
    private static readonly string[] Protected =
    [
        "Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.Services.Store.Engagement*", "Microsoft.DesktopAppInstaller", "Microsoft.Winget.*",
        "Microsoft.SecHealthUI", "Microsoft.MicrosoftEdge*", "Microsoft.Win32WebViewHost", "Microsoft.WebView*",
        "Microsoft.VCLibs*", "Microsoft.UI.Xaml*", "Microsoft.NET.*", "Microsoft.WindowsAppRuntime*", "Microsoft.WinAppRuntime*", "MicrosoftCorporationII.WinAppRuntime*",
        "Microsoft.DirectXRuntime*", "Microsoft.WidgetsPlatformRuntime", "Microsoft.ApplicationCompatibilityEnhancements", "Microsoft.LanguageExperiencePack*", "Microsoft.Ink.*",
        "Microsoft.*VideoExtension", "Microsoft.*VideoExtensions", "Microsoft.*ImageExtension", "Microsoft.WebMediaExtensions",
        "Microsoft.XboxIdentityProvider", "Microsoft.Xbox.TCUI", "Microsoft.GamingServices", "Microsoft.OneDriveSync", "Microsoft.OneDrive.*",
        "Microsoft.Office.ActionsServer", "Microsoft.OfficePushNotificationUtility", "aimgr", "Microsoft.Windows.*Host", "windows.immersivecontrolpanel",
        "RealtekSemiconductorCorp.*", "NVIDIACorp.*", "AdvancedMicroDevicesInc*", "AppUp.Intel*", "DolbyLaboratories.*", "DTSInc.*", "SynapticsIncorporated.*", "ELANMicroelectronicsCorpo.*",
    ];

    public static bool IsProtected(string packageName) => Protected.Any(p => Matches(p, packageName));

    /// <summary>What the list says about a Store app; null when it isn't on the list.</summary>
    public static BloatInfo? FindStoreApp(string packageName) =>
        Store.OrderBy(e => e.Pattern.Contains('*')).FirstOrDefault(e => Matches(e.Pattern, packageName)).Info;

    /// <summary>Classic programs: OneDrive, antivirus trials and PC maker extras. Null = not bloatware, or something hardware needs.</summary>
    public static BloatInfo? FindProgram(string name, string? publisher)
    {
        if (name.Equals(OneDriveName, StringComparison.OrdinalIgnoreCase))
            return new(BloatGroup.Choice, null, "You'd lose syncing on this PC. Files already in OneDrive stay online.");
        if (name.StartsWith("McAfee", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Norton ", StringComparison.OrdinalIgnoreCase))
            return new(BloatGroup.Maker, null, Trial);
        if (name.StartsWith("WildTangent", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Booking.com", StringComparison.OrdinalIgnoreCase))
            return new(BloatGroup.Maker, null, "A promotion that PC makers install.");

        string? maker = MakerOf(publisher);
        if (maker is null || NeededByHardware.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase))) return null;
        return MakerInfo(null, maker);
    }

    private static readonly string[] NeededByHardware = ["driver", "chipset", "firmware", "bios", "audio", "touchpad", "hotkey", "printer", "scan", "afterburner"];

    private static string? MakerOf(string? publisher)
    {
        if (publisher is null) return null;
        string p = publisher.Trim();
        (string Start, string Maker)[] makers =
        [
            ("HP Inc", "HP"), ("Hewlett-Packard", "HP"), ("Dell", "Dell"), ("Lenovo", "Lenovo"), ("ASUSTeK", "Asus"), ("Acer Inc", "Acer"), ("Micro-Star", "MSI"),
        ];
        return makers.FirstOrDefault(m => p.StartsWith(m.Start, StringComparison.OrdinalIgnoreCase)).Maker;
    }

    /// <summary>"*" stands for anything, wherever it is. Not case-sensitive.</summary>
    public static bool Matches(string pattern, string name) =>
        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: true);

    private static BloatInfo MakerInfo(string? name, string maker) =>
        new(BloatGroup.Maker, name, $"Added by {maker}. Some of these control fans, battery limits, special keys or updates, so check what it does first.");

    private static (string, BloatInfo) Safe(string p, string? name, string text) => (p, new(BloatGroup.Safe, name, text));
    private static (string, BloatInfo) Choice(string p, string? name, string text) => (p, new(BloatGroup.Choice, name, text));
    private static (string, BloatInfo) Maker(string p, string maker) => (p, MakerInfo(null, maker));
    private static (string, BloatInfo) Other(string p, string name) => (p, new(BloatGroup.Other, name, Tool));
}
