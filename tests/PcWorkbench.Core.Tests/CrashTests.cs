using System.Text;
using PcWorkbench.Core.Crashes;

namespace PcWorkbench.Core.Tests;

/// <summary>Crash explainer: parsing sample event XML, error reports and dump headers. Never reads this PC's crashes.</summary>
public class CrashTests
{
    private const string Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private static string Event(string provider, int id, string utc, string data) =>
        $"<Event xmlns='{Ns}'><System><Provider Name='{provider}'/><EventID Qualifiers='0'>{id}</EventID><Level>2</Level>" +
        $"<TimeCreated SystemTime='{utc}'/><Channel>System</Channel><Computer>TESTPC</Computer></System><EventData>{data}</EventData></Event>";

    private static readonly string BugCheckXml = Event(CrashLogParser.BugCheckProvider, 1001, "2026-12-08T19:42:10.0000000Z",
        "<Data Name='param1'>0x00000116 (0xffffb20c1e3f4010, 0xfffff8065d2a8b10, 0xffffffffc000009a, 0x0000000000000004)</Data>" +
        @"<Data Name='param2'>C:\WINDOWS\Minidump\120826-10437-01.dmp</Data><Data Name='param3'>5e1d6c42-1f0b-4c33-9a4e-2b7f1d0a9c11</Data>");

    private static string KernelPowerXml(int bugcheck, string powerButton = "0", string utc = "2026-12-08T19:41:55.0000000Z") =>
        Event(CrashLogParser.KernelPowerProvider, 41, utc,
            $"<Data Name='BugcheckCode'>{bugcheck}</Data><Data Name='BugcheckParameter1'>0xffffb20c1e3f4010</Data>" +
            "<Data Name='BugcheckParameter2'>0x0</Data><Data Name='BugcheckParameter3'>0x0</Data><Data Name='BugcheckParameter4'>0x0</Data>" +
            $"<Data Name='SleepInProgress'>0</Data><Data Name='PowerButtonTimestamp'>{powerButton}</Data><Data Name='LongPowerButtonPressDetected'>false</Data>");

    private static string AppErrorNamed(string app, string module, string exception, string utc, string reportId) =>
        Event(CrashLogParser.AppErrorProvider, 1000, utc,
            $"<Data Name='AppName'>{app}</Data><Data Name='AppVersion'>1.0.0.0</Data><Data Name='AppTimeStamp'>6512a0c4</Data>" +
            $"<Data Name='ModuleName'>{module}</Data><Data Name='ModuleVersion'>9.0.0.0</Data><Data Name='ModuleTimeStamp'>65000000</Data>" +
            $"<Data Name='ExceptionCode'>{exception}</Data><Data Name='FaultingOffset'>00000000000a1b2c</Data><Data Name='ProcessId'>0x1f40</Data>" +
            $"<Data Name='ProcessCreationTime'>0x1db4a</Data><Data Name='AppPath'>C:\\Program Files (x86)\\Steam\\{app}</Data>" +
            $"<Data Name='ModulePath'>C:\\Program Files (x86)\\Steam\\{module}</Data><Data Name='IntegratorReportId'>{reportId}</Data>" +
            "<Data Name='PackageFullName'></Data><Data Name='PackageRelativeAppId'></Data>");

    // ---- event log parsing

    [Fact]
    public void BugCheck_event_gives_stop_code_parameters_dump_and_report()
    {
        var r = CrashLogParser.Parse(BugCheckXml)!;
        Assert.Equal(CrashKind.BlueScreen, r.Kind);
        Assert.Equal(0x116u, r.StopCode);
        Assert.Equal(4, r.Parameters.Count);
        Assert.Equal(0xffffb20c1e3f4010UL, r.Parameters[0]);
        Assert.Equal(@"C:\WINDOWS\Minidump\120826-10437-01.dmp", r.DumpPath);
        Assert.Equal("5e1d6c42-1f0b-4c33-9a4e-2b7f1d0a9c11", r.ReportId);
        Assert.Equal(new DateTime(2026, 12, 8, 19, 42, 10, DateTimeKind.Utc).ToLocalTime(), r.Time);
    }

    [Fact]
    public void KernelPower_with_bugcheck_is_a_blue_screen_without_is_a_sudden_restart()
    {
        var bsod = CrashLogParser.Parse(KernelPowerXml(278))!;   // 278 = 0x116
        Assert.Equal(CrashKind.BlueScreen, bsod.Kind);
        Assert.Equal(0x116u, bsod.StopCode);

        var cut = CrashLogParser.Parse(KernelPowerXml(0))!;
        Assert.Equal(CrashKind.SuddenRestart, cut.Kind);
        Assert.False(cut.PowerButton);

        var held = CrashLogParser.Parse(KernelPowerXml(0, powerButton: "133784729181234567"))!;
        Assert.True(held.PowerButton);
    }

    [Fact]
    public void Application_error_named_data()
    {
        var r = CrashLogParser.Parse(AppErrorNamed("steam.exe", "steamclient64.dll", "c0000005", "2026-12-10T08:00:00Z", "aaaa-1"))!;
        Assert.Equal(CrashKind.AppCrash, r.Kind);
        Assert.Equal("steam.exe", r.App);
        Assert.Equal("steamclient64.dll", r.Module);
        Assert.Equal("c0000005", r.ExceptionCode);
        Assert.Equal(@"C:\Program Files (x86)\Steam\steam.exe", r.AppPath);
        Assert.Equal("aaaa-1", r.ReportId);
    }

    [Fact]
    public void Application_error_positional_data_from_older_windows()
    {
        string data = string.Concat(new[]
        {
            "game.exe", "1.2.0.0", "5f000000", "unknown", "0.0.0.0", "00000000", "0xc0000409", "0000000000001234", "1a2b",
            "01d9aaaa", @"D:\Games\game.exe", "unknown", "bbbb-2", "", "",
        }.Select(v => $"<Data>{v}</Data>"));
        var r = CrashLogParser.Parse(Event(CrashLogParser.AppErrorProvider, 1000, "2026-12-10T08:00:00Z", data))!;
        Assert.Equal("game.exe", r.App);
        Assert.Null(r.Module);                       // "unknown" means Windows couldn't tell
        Assert.Equal("c0000409", r.ExceptionCode);   // "0x" removed
        Assert.Equal(@"D:\Games\game.exe", r.AppPath);
        Assert.Equal("bbbb-2", r.ReportId);
    }

    [Fact]
    public void Application_hang()
    {
        string data = "<Data>Discord.exe</Data><Data>1.0.9000.0</Data><Data>4c8</Data><Data>01db4a0000000000</Data><Data>4294967295</Data>" +
                      @"<Data>C:\Users\Someone\AppData\Local\Discord\app-1.0.9000\Discord.exe</Data><Data>cccc-3</Data><Data></Data><Data></Data>";
        var r = CrashLogParser.Parse(Event(CrashLogParser.AppHangProvider, 1002, "2026-12-10T09:00:00Z", data))!;
        Assert.Equal(CrashKind.AppHang, r.Kind);
        Assert.Equal("Discord.exe", r.App);
        Assert.Equal("cccc-3", r.ReportId);
    }

    [Fact]
    public void Wer_live_kernel_event_141_is_a_graphics_reset_others_are_ignored()
    {
        static string Wer(string eventName, string p1) => Event(CrashLogParser.WerProvider, 1001, "2026-12-09T20:00:00Z",
            string.Concat(new[] { "0", "5", eventName, "Not available", "0", p1, "ffffc00000000000", "0", "0", "0", "10_0_26300", "0_0", "256_1", "", "" }
                .Concat(new[] { "", @"C:\ProgramData\Microsoft\Windows\WER\ReportArchive\Kernel_141_x", "", "0", "dddd-4", "268435456", "", "" })
                .Select(v => $"<Data>{v}</Data>")));

        var r = CrashLogParser.Parse(Wer("LiveKernelEvent", "141"))!;
        Assert.Equal(CrashKind.GraphicsReset, r.Kind);
        Assert.Equal(0x141u, r.StopCode);
        Assert.Equal("dddd-4", r.ReportId);

        Assert.Null(CrashLogParser.Parse(Wer("LiveKernelEvent", "1b8")));  // diagnostic, not a crash
        Assert.Null(CrashLogParser.Parse(Wer("APPCRASH", "steam.exe")));  // taken from event 1000 instead
    }

    [Fact]
    public void Unrelated_events_and_bad_xml_are_ignored()
    {
        // A service that happens to log event id 1000 is not an app crash.
        Assert.Null(CrashLogParser.Parse(Event("SomeVendorService", 1000, "2026-12-10T08:00:00Z", "<Data>The service is running.</Data>")));
        Assert.Null(CrashLogParser.Parse("not xml"));
    }

    // ---- error reports

    private static string Report(string type, long fileTime, params (string Name, string Value)[] sigs)
    {
        var sb = new StringBuilder().Append("Version=1\r\n").Append($"EventType={type}\r\n").Append($"EventTime={fileTime}\r\n")
            .Append("ReportType=2\r\nConsent=1\r\nReportIdentifier=eeee-5\r\nIntegratorReportIdentifier=ffff-6\r\n");
        for (int i = 0; i < sigs.Length; i++) sb.Append($"Sig[{i}].Name={sigs[i].Name}\r\nSig[{i}].Value={sigs[i].Value}\r\n");
        sb.Append("AppName=Steam Client Bootstrapper\r\nAppPath=C:\\Program Files (x86)\\Steam\\steam.exe\r\n");
        return sb.ToString();
    }

    private static readonly long SomeFileTime = new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

    [Fact]
    public void Wer_app_crash_report()
    {
        var r = WerReport.Parse(Report("APPCRASH", SomeFileTime, ("Application Name", "steam.exe"), ("Application Version", "1.0"),
            ("Application Timestamp", "0"), ("Fault Module Name", "steamclient64.dll"), ("Fault Module Version", "9"),
            ("Fault Module Timestamp", "0"), ("Exception Code", "C0000005"), ("Exception Offset", "0")))!;
        Assert.Equal(CrashKind.AppCrash, r.Kind);
        Assert.Equal("steam.exe", r.App);
        Assert.Equal("Steam Client Bootstrapper", r.AppName);
        Assert.Equal("steamclient64.dll", r.Module);
        Assert.Equal("c0000005", r.ExceptionCode);
        Assert.Equal("ffff-6", r.ReportId);   // matches the event's IntegratorReportId
        Assert.Equal(new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc).ToLocalTime(), r.Time);
    }

    [Fact]
    public void Wer_hang_bluescreen_and_live_kernel_reports()
    {
        Assert.Equal(CrashKind.AppHang, WerReport.Parse(Report("AppHangB1", SomeFileTime, ("Application Name", "steam.exe")))!.Kind);

        var bsod = WerReport.Parse(Report("BlueScreen", SomeFileTime, ("BCCode", "1000007e"), ("BCP1", "FFFFFFFFC0000005"),
            ("BCP2", "0"), ("BCP3", "0"), ("BCP4", "0")))!;
        Assert.Equal(CrashKind.BlueScreen, bsod.Kind);
        Assert.Equal(0x7Eu, bsod.StopCode);   // 0x1000007E is the same stop code as 0x7E
        Assert.Equal(0xFFFFFFFFC0000005UL, bsod.Parameters[0]);

        Assert.Equal(CrashKind.GraphicsReset, WerReport.Parse(Report("LiveKernelEvent", SomeFileTime, ("Code", "117")))!.Kind);
        Assert.Null(WerReport.Parse(Report("LiveKernelEvent", SomeFileTime, ("Code", "1a8"))));
        Assert.Null(WerReport.Parse(Report("NonCritical_Update", SomeFileTime)));
    }

    [Fact]
    public void Wer_archive_folder_filter_and_reading_a_scratch_archive()
    {
        Assert.True(WerReport.IsCrashFolder("AppCrash_steam.exe_1234_abcd"));
        Assert.True(WerReport.IsCrashFolder("Kernel_116_abcd"));
        Assert.False(WerReport.IsCrashFolder("NonCritical_Update;MoUpdate_abc"));

        string root = Path.Combine(Path.GetTempPath(), "pcwb-wer-" + Guid.NewGuid().ToString("N"));
        try
        {
            string crash = Directory.CreateDirectory(Path.Combine(root, "AppCrash_steam.exe_1")).FullName;
            File.WriteAllText(Path.Combine(crash, "Report.wer"), Report("APPCRASH", DateTime.UtcNow.AddHours(-1).ToFileTimeUtc(),
                ("Application Name", "steam.exe"), ("Fault Module Name", "steamclient64.dll")), Encoding.Unicode);
            string other = Directory.CreateDirectory(Path.Combine(root, "NonCritical_x")).FullName;
            File.WriteAllText(Path.Combine(other, "Report.wer"), "garbage");

            var found = CrashReader.ReadWerArchive(DateTime.Now.AddDays(-7), root).ToList();
            Assert.Single(found);
            Assert.Equal("steamclient64.dll", found[0].Module);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // ---- crash dumps

    [Fact]
    public void Dump_header_64_bit()
    {
        var buf = new byte[0x2000];
        Encoding.ASCII.GetBytes("PAGEDU64").CopyTo(buf, 0);
        BitConverter.GetBytes(0xD1u).CopyTo(buf, 0x38);
        BitConverter.GetBytes(0x10UL).CopyTo(buf, 0x40);
        BitConverter.GetBytes(0x2UL).CopyTo(buf, 0x48);
        BitConverter.GetBytes(0x0UL).CopyTo(buf, 0x50);
        BitConverter.GetBytes(0xfffff80312345678UL).CopyTo(buf, 0x58);
        var h = CrashDump.ReadHeader(new MemoryStream(buf))!;
        Assert.Equal(0xD1u, h.StopCode);
        Assert.Equal([0x10UL, 0x2UL, 0x0UL, 0xfffff80312345678UL], h.Parameters);
    }

    [Fact]
    public void Dump_header_32_bit_and_not_a_dump()
    {
        var buf = new byte[0x1000];
        Encoding.ASCII.GetBytes("PAGEDUMP").CopyTo(buf, 0);
        BitConverter.GetBytes(0x1000008Eu).CopyTo(buf, 0x20);
        BitConverter.GetBytes(0xc0000005u).CopyTo(buf, 0x24);
        var h = CrashDump.ReadHeader(new MemoryStream(buf))!;
        Assert.Equal(0x8Eu, h.StopCode);
        Assert.Equal(0xc0000005UL, h.Parameters[0]);

        Assert.Null(CrashDump.ReadHeader(new MemoryStream(Encoding.ASCII.GetBytes("MDMP" + new string('\0', 200)))));
        Assert.Null(CrashDump.ReadHeader(new MemoryStream([1, 2, 3])));
    }

    [Fact]
    public void Debugger_analysis_output()
    {
        const string output = """
            *******************************************************************************
            *                        Bugcheck Analysis                                    *
            *******************************************************************************

            VIDEO_TDR_FAILURE (116)
            Attempt to reset the display driver and recover from timeout failed.

            BUGCHECK_CODE:  116
            BUGCHECK_P1: ffffb20c1e3f4010
            PROCESS_NAME:  System
            STACK_TEXT:
            fffff806`5d2a8b10 nvlddmkm+0x12345
            MODULE_NAME: nvlddmkm
            IMAGE_NAME:  nvlddmkm.sys
            FAILURE_BUCKET_ID:  0x116_IMAGE_nvlddmkm.sys
            """;
        var a = CrashDump.ParseAnalysis(output)!;
        Assert.Equal("nvlddmkm.sys", a.Culprit);
        Assert.Equal(0x116u, a.StopCode);
        Assert.Equal("System", a.ProcessName);
        Assert.Equal("0x116_IMAGE_nvlddmkm.sys", a.Bucket);

        var old = CrashDump.ParseAnalysis("Probably caused by : rtwlane.sys ( rtwlane+1a2b3 )\n")!;
        Assert.Equal("rtwlane.sys", old.Culprit);

        Assert.Null(CrashDump.ParseAnalysis("Microsoft (R) Windows Debugger\nCould not open dump file"));
    }

    [Fact]
    public void Analysis_cache_round_trip()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pcwb-dumpcache-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dump = Path.Combine(dir, "a.dmp");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(dump, [1, 2, 3]);
            var cache = new DumpAnalysisCache(Path.Combine(dir, "cache.json"));
            cache.Set(dump, new DumpAnalysis("nvlddmkm.sys", "nvlddmkm", 0x116, null, null));
            Assert.Equal("nvlddmkm.sys", new DumpAnalysisCache(Path.Combine(dir, "cache.json")).Get(dump)?.Culprit);

            var rec = new CrashRecord { Kind = CrashKind.BlueScreen, Time = DateTime.Now, StopCode = 0x116, DumpPath = dump };
            Assert.Equal("nvlddmkm.sys", CrashReader.ApplyAnalyses([rec], cache)[0].Module);

            File.WriteAllBytes(dump, [1, 2, 3, 4]); // a different dump with the same name isn't mixed up
            Assert.Null(new DumpAnalysisCache(Path.Combine(dir, "cache.json")).Get(dump));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---- merging duplicates

    [Fact]
    public void Same_blue_screen_from_three_sources_is_one_crash()
    {
        var evt = CrashLogParser.Parse(BugCheckXml)!;
        var power = CrashLogParser.Parse(KernelPowerXml(278))!;
        var dump = new CrashRecord
        {
            Kind = CrashKind.BlueScreen, Time = evt.Time.AddMinutes(-1), StopCode = 0x116, DumpPath = @"c:\windows\minidump\120826-10437-01.dmp",
            Module = "nvlddmkm.sys", Source = "crash dump",
        };
        var merged = CrashReader.Merge([evt, power, dump]);
        var one = Assert.Single(merged);
        Assert.Equal("nvlddmkm.sys", one.Module);
        Assert.Equal("5e1d6c42-1f0b-4c33-9a4e-2b7f1d0a9c11", one.ReportId);
        Assert.Equal(evt.Time.AddMinutes(-1), one.Time);
    }

    [Fact]
    public void Two_blue_screens_hours_apart_stay_separate_and_their_restarts_are_dropped()
    {
        var t = new DateTime(2026, 12, 8, 20, 0, 0);
        var merged = CrashReader.Merge(
        [
            new CrashRecord { Kind = CrashKind.BlueScreen, Time = t, StopCode = 0x116 },
            new CrashRecord { Kind = CrashKind.BlueScreen, Time = t.AddHours(3), StopCode = 0x116 },
            new CrashRecord { Kind = CrashKind.SuddenRestart, Time = t.AddMinutes(2) },   // the first one's restart
            new CrashRecord { Kind = CrashKind.SuddenRestart, Time = t.AddDays(1) },      // a real power loss
        ]);
        Assert.Equal(2, merged.Count(r => r.Kind == CrashKind.BlueScreen));
        Assert.Single(merged, r => r.Kind == CrashKind.SuddenRestart);
    }

    [Fact]
    public void App_crash_event_and_its_error_report_merge_by_report_id()
    {
        var evt = CrashLogParser.Parse(AppErrorNamed("steam.exe", "steamclient64.dll", "c0000005", "2026-12-10T08:00:00Z", "ffff-6"))!;
        var wer = WerReport.Parse(Report("APPCRASH", evt.Time.AddSeconds(3).ToUniversalTime().ToFileTimeUtc(),
            ("Application Name", "steam.exe"), ("Fault Module Name", "steamclient64.dll")))!;
        var one = Assert.Single(CrashReader.Merge([evt, wer]));
        Assert.Equal("Steam Client Bootstrapper", one.AppName);   // friendly name from the report
    }

    // ---- explaining

    private static CrashRecord Bsod(DateTime t, uint code, string? module = null) =>
        new() { Kind = CrashKind.BlueScreen, Time = t, StopCode = code, Module = module };

    private static CrashRecord App(DateTime t, string app, string? module, string? ex = "c0000005") =>
        new() { Kind = CrashKind.AppCrash, Time = t, App = app, Module = module, ExceptionCode = ex };

    [Fact]
    public void Headline_names_the_shared_culprit()
    {
        var t = new DateTime(2026, 12, 10, 21, 0, 0);
        var s = CrashExplainer.Summarize([Bsod(t, 0x116, "nvlddmkm.sys"), Bsod(t.AddDays(-1), 0xD1, "nvlddmkm.sys"), Bsod(t.AddDays(-2), 0x116, "nvlddmkm.sys")], "this week");
        Assert.Equal("3 blue screens this week, all caused by the NVIDIA graphics driver (nvlddmkm.sys).", s.Headline);
        Assert.Equal(3, s.BlueScreens);
    }

    [Fact]
    public void Graphics_stop_code_without_a_named_driver_is_a_guess_from_the_installed_card()
    {
        var gpu = KnownModules.GraphicsDriverFor(["Intel(R) UHD Graphics 630", "NVIDIA GeForce RTX 4070"]);
        Assert.Equal("nvlddmkm.sys", gpu!.File);

        var t = new DateTime(2026, 12, 10, 21, 0, 0);
        var g = Assert.Single(CrashExplainer.Group([Bsod(t, 0x116) with { DumpPath = @"C:\WINDOWS\Minidump\a.dmp" }], gpu));
        Assert.Equal("1 blue screen probably caused by the NVIDIA graphics driver", g.Title);
        Assert.True(g.CulpritIsGuess);
        Assert.Equal("NVIDIA", g.DriverSearch);
        Assert.Equal(@"C:\WINDOWS\Minidump\a.dmp", g.DumpToAnalyze);   // the debugger can confirm the guess

        var s = CrashExplainer.Summarize([Bsod(t, 0x116)], "this week", gpu);
        Assert.Equal("1 blue screen this week, probably caused by the NVIDIA graphics driver.", s.Headline);
    }

    [Fact]
    public void Blue_screen_in_windows_core_explains_that_windows_is_not_the_cause()
    {
        var g = Assert.Single(CrashExplainer.Group([Bsod(DateTime.Now, 0x1A, "ntoskrnl.exe")]));
        Assert.StartsWith("1 blue screen in Windows' core", g.Title);
        Assert.Contains("not usually the cause", g.Meaning);
        Assert.Null(g.DriverSearch);
        Assert.Contains("Memory Diagnostic", g.Advice);   // MEMORY_MANAGEMENT → RAM advice
    }

    [Fact]
    public void Unknown_stop_code_still_reads_sensibly()
    {
        var g = Assert.Single(CrashExplainer.Group([Bsod(DateTime.Now, 0x1234)]));
        Assert.Equal("1 blue screen: windows stopped to protect itself from an error", g.Title);
        Assert.Equal("Stop code 0x1234", g.Detail);

        var dpc = Assert.Single(CrashExplainer.Group([Bsod(DateTime.Now, 0x133)]));
        Assert.Equal("1 blue screen: a driver took too long and froze the PC", dpc.Title);   // first sentence only
    }

    [Fact]
    public void App_crashes_grouped_always_mostly_or_different_places()
    {
        var t = new DateTime(2026, 12, 10, 12, 0, 0);
        var always = CrashExplainer.Group(Enumerable.Range(0, 4).Select(i => App(t.AddHours(-i), "steam.exe", "steamclient64.dll") with { AppName = "Steam" }));
        var g = Assert.Single(always);
        Assert.Equal("Steam crashed 4 times", g.Title);
        Assert.Equal("always in steamclient64.dll", g.Detail);
        Assert.Contains("used memory it didn't own", g.Meaning);

        var mostly = Assert.Single(CrashExplainer.Group([App(t, "game.exe", "nvwgf2umx.dll"), App(t.AddHours(-1), "game.exe", "nvwgf2umx.dll"), App(t.AddHours(-2), "game.exe", "ntdll.dll")]));
        Assert.Equal("game crashed 3 times", mostly.Title);
        Assert.StartsWith("mostly in nvwgf2umx.dll (the NVIDIA graphics driver)", mostly.Detail);
        Assert.Equal("NVIDIA", mostly.DriverSearch);

        var spread = Assert.Single(CrashExplainer.Group([App(t, "x.exe", "a.dll"), App(t.AddHours(-1), "x.exe", "b.dll")]));
        Assert.Equal("in different places each time", spread.Detail);
    }

    [Fact]
    public void App_crash_in_its_own_code_or_an_overlay()
    {
        var own = Assert.Single(CrashExplainer.Group([App(DateTime.Now, "Game-Win64-Shipping.exe", "Game-Win64-Shipping.exe")]));
        Assert.Contains("own code", own.Meaning);

        var overlay = Assert.Single(CrashExplainer.Group([App(DateTime.Now, "game.exe", "DiscordHook64.dll")]));
        Assert.Contains("the Discord overlay", overlay.Detail);
        Assert.Contains("Turn off the Discord overlay", overlay.Advice);
    }

    [Fact]
    public void Groups_are_ordered_by_seriousness_and_headline_falls_back()
    {
        var t = new DateTime(2026, 12, 10, 12, 0, 0);
        var groups = CrashExplainer.Group(
        [
            App(t, "a.exe", null),
            new CrashRecord { Kind = CrashKind.AppHang, Time = t, App = "b.exe" },
            new CrashRecord { Kind = CrashKind.SuddenRestart, Time = t.AddDays(-3), PowerButton = true },
            new CrashRecord { Kind = CrashKind.GraphicsReset, Time = t, StopCode = 0x141 },
        ]);
        Assert.Equal([CrashKind.SuddenRestart, CrashKind.GraphicsReset, CrashKind.AppCrash, CrashKind.AppHang], groups.Select(g => g.Kind));
        Assert.Equal("1 sudden restart or power loss", groups[0].Title);
        Assert.Equal("The power button was held down to turn it off", groups[0].Detail);

        Assert.Equal("No crashes this week.", CrashExplainer.Summarize([], "this week").Headline);
        Assert.Equal("No blue screens this week. 3 app crashes, mostly Steam (2).", CrashExplainer.Summarize(
            [App(t, "steam.exe", null) with { AppName = "Steam" }, App(t, "steam.exe", null) with { AppName = "Steam" }, App(t, "x.exe", null)], "this week").Headline);
    }

    [Fact]
    public void Stop_codes_and_modules()
    {
        Assert.Equal("VIDEO_TDR_FAILURE", StopCodes.Lookup(0x116).Name);
        Assert.Equal("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", StopCodes.Lookup(0x1000007E).Name);
        Assert.Equal(0x116u, StopCodes.Parse("0x00000116"));
        Assert.Equal(0x116u, StopCodes.Parse("116"));
        Assert.Null(StopCodes.Parse("zzz"));

        Assert.Equal(ModuleRole.Security, KnownModules.Describe("vgk.sys").Role);
        Assert.Equal("the Realtek sound driver", KnownModules.Describe("RTKVHD64.sys").Friendly);
        var unknown = KnownModules.Describe("foo123.sys");
        Assert.Equal("the driver foo123.sys", unknown.Friendly);
        Assert.Equal("foo123", unknown.DriverSearch);
    }

    [Fact]
    public void Sentinel_lists_blue_screens_without_its_own_popup()
    {
        var added = new PcWorkbench.Core.Sentinel.SentinelChange
        {
            Id = "1", Time = DateTime.Now, Kind = PcWorkbench.Core.Sentinel.WatchKind.Crash, Key = "r1",
            Type = PcWorkbench.Core.Sentinel.ChangeType.Added, Name = "VIDEO_TDR_FAILURE",
        };
        Assert.Equal("Blue screen", added.Title);
        Assert.False(added.IsNotable);   // the crash watcher notifies instead, with the likely cause
        Assert.Equal("Old blue screen record cleared", (added with { Type = PcWorkbench.Core.Sentinel.ChangeType.Removed }).Title);
    }

    [Fact]
    public void Stability_score_now_and_a_week_ago()
    {
        var now = new DateTime(2026, 12, 12, 3, 0, 0);
        var s = StabilityScore.From([(now, 4.2), (now.AddHours(-1), 4.5), (now.AddDays(-7), 9.1), (now.AddDays(-20), 10)])!;
        Assert.Equal(4.2, s.Now);
        Assert.Equal(9.1, s.WeekAgo);
        Assert.Equal("Some problems", s.Label);
        Assert.Equal("down from 9.1 a week ago", s.Trend);

        Assert.Null(StabilityScore.From([(now, 10.0)])!.WeekAgo);
        Assert.Null(StabilityScore.From([]));
    }
}
