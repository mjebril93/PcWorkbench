using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using PcWorkbench.Core.Ask;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Tests;

/// <summary>Ask your PC: routing, facts, prompts, model choice and the installer, on sample data. No model is loaded.</summary>
public class AskTests
{
    [Theory]
    [InlineData("why was my pc slow last night", AskTopic.Slowdown)]
    [InlineData("what's using my internet", AskTopic.Internet)]
    [InlineData("why did my pc crash", AskTopic.Crashes)]
    [InlineData("how much does my pc cost in electricity", AskTopic.Power)]
    [InlineData("how did my last game run", AskTopic.Games)]
    [InlineData("is my drive full", AskTopic.Storage)]
    [InlineData("what changed on my pc this week", AskTopic.Changes)]
    [InlineData("did anything install itself", AskTopic.Changes)]
    [InlineData("which phones can use the remote", AskTopic.Remote)]
    [InlineData("why is my pc slow to start", AskTopic.Boot)]
    [InlineData("who won the world cup", AskTopic.None)]
    [InlineData("my pc hangs when i open chrome", AskTopic.Slowdown)]
    public void Topics(string q, AskTopic expected) => Assert.True(expected == AskTopic.None ? AskRouter.Topics(q) == AskTopic.None : AskRouter.Topics(q).HasFlag(expected));

    [Fact]
    public void Changed_is_not_a_slowdown_question() => Assert.False(AskRouter.Topics("what changed on my pc this week").HasFlag(AskTopic.Slowdown));

    [Fact]
    public void Slow_to_start_is_only_about_start_up() => Assert.Equal(AskTopic.Boot, AskRouter.Topics("why is my pc slow to start"));

    [Theory]
    [InlineData("why was my pc slow last night", true)]
    [InlineData("is it hot in here?", true)]
    [InlineData("kill chrome", false)]
    [InlineData("disk usage", false)]
    [InlineData("what", false)]
    public void Questions(string text, bool yes) => Assert.Equal(yes, AskRouter.LooksLikeQuestion(text));

    [Fact]
    public void Periods()
    {
        var now = new DateTime(2026, 12, 12, 9, 30, 0);
        var night = AskRouter.Period("why was it slow last night", now);
        Assert.Equal((new DateTime(2026, 12, 11, 18, 0, 0), new DateTime(2026, 12, 12, 6, 0, 0)), (night.From, night.To));
        Assert.Equal("around 15:00 yesterday", AskRouter.Period("what happened at 3pm", now).Label);
        Assert.Equal(now.Date.AddDays(-1), AskRouter.Period("crashes yesterday?", now).From);
        Assert.True(AskRouter.Period("why is my pc slow", now).IsNow);
        Assert.Equal("the last 7 days", AskRouter.Period("has it been hot lately", now).Label);
        Assert.Equal("the last 24 hours", AskRouter.Period("any crashes", now).Label);
    }

    private static TimelineSample Minute(DateTime t, float cpu, float temp, params TopProcess[] top) =>
        new(t, temp, cpu, 50, 5, 40, null, null, top);

    [Fact]
    public void Slowdown_facts_name_the_busy_time_and_programs()
    {
        var start = new DateTime(2026, 12, 11, 23, 0, 0);
        var samples = Enumerable.Range(0, 60).Select(i => i is >= 5 and < 40
            ? Minute(start.AddMinutes(i), 92, 78, new TopProcess("MsMpEng.exe", 61, 300), new TopProcess("chrome.exe", 18, 2000))
            : Minute(start.AddMinutes(i), 8, 45)).ToList();
        var period = new AskPeriod(new DateTime(2026, 12, 11, 18, 0, 0), new DateTime(2026, 12, 12, 6, 0, 0), "last night");
        var facts = AskFacts.Slowdown(samples, period).ToList();
        Assert.StartsWith("Records for last night: 60 minutes, from 23:00 to 23:59", facts[0]);
        Assert.Contains(facts, f => f.StartsWith("Busy 23:05–23:40 (35 min)") && f.Contains("Microsoft Defender (scanning) 61%") && f.Contains("78 °C (normal)"));
    }

    [Theory]
    [InlineData(70f, false, "70 °C (normal)")]
    [InlineData(85f, false, "85 °C (warm)")]
    [InlineData(95f, false, "95 °C (hot)")]
    [InlineData(84f, true, "84 °C (hot)")]
    public void Temperatures_are_labelled(float t, bool gpu, string expected) => Assert.Equal(expected, AskFacts.Temp(t, gpu));

    [Fact]
    public void Slowdown_facts_without_records_say_so()
    {
        var period = new AskPeriod(DateTime.Today, DateTime.Now, "today");
        Assert.Equal(["PcWorkbench has no Timeline records for today (it records while it's running)."], AskFacts.Slowdown([], period));
    }

    [Fact]
    public void Storage_facts_flag_nearly_full_drives()
    {
        var facts = AskFacts.Storage([("C:", 20L << 30, 500L << 30), ("D:", 600L << 30, 1000L << 30)]).ToList();
        Assert.Contains("nearly full", facts[0]);
        Assert.DoesNotContain("nearly full", facts[1]);
    }

    [Fact]
    public void Prompt_holds_question_and_facts_and_answers_are_cleaned()
    {
        string p = AskPrompt.Build("why was my pc slow?", ["Busy 23:05–23:40."]);
        Assert.Contains("Question: why was my pc slow?", p);
        Assert.Contains("- Busy 23:05–23:40.", p);
        Assert.EndsWith("<|im_start|>assistant\n<think>\n\n</think>\n\n", p);
        Assert.Contains("PcWorkbench has no records", AskPrompt.Build("who won?", []));
        Assert.Equal("Windows Defender was scanning.", AskPrompt.Clean("<think>hmm</think>\nWindows Defender was scanning.<|im_end|>"));
    }

    // ---- model choice

    [Fact]
    public void Recommendations()
    {
        var desktop = new AiCatalog.PcSetup(32, "NVIDIA GeForce GTX 1080", false);
        var smallLaptop = new AiCatalog.PcSetup(4, "Intel(R) UHD Graphics", true);
        Assert.Equal(AiCatalog.Standard, AiCatalog.Recommend(desktop));
        Assert.Equal(AiCatalog.Light, AiCatalog.Recommend(smallLaptop));
        Assert.StartsWith("Recommended for this PC (about 1 second", AiCatalog.Fit(AiCatalog.Standard, desktop));
        Assert.StartsWith("Works here too (under a second", AiCatalog.Fit(AiCatalog.Light, desktop));
        Assert.StartsWith("Not a good fit: needs about 6 GB", AiCatalog.Fit(AiCatalog.Standard, smallLaptop));
        Assert.True(AiCatalog.IsDedicated("AMD Radeon RX 6700 XT"));
        Assert.False(AiCatalog.IsDedicated("AMD Radeon(TM) Graphics"));
        Assert.Equal(AiCatalog.Standard.Bytes + AiCatalog.Cpu.Bytes + AiCatalog.Vulkan.Bytes, AiCatalog.DownloadBytes(AiCatalog.Standard, false, true));
    }

    // ---- installer (fake downloads; nothing leaves the temp folder)

    private static string TempDir() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pcwb-ai-" + Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void Engine_extraction_takes_only_windows_x64_dlls_and_stays_inside()
    {
        string dir = TempDir();
        try
        {
            string pkg = Path.Combine(dir, "p.nupkg");
            using (var zip = ZipFile.Open(pkg, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "LLamaSharpRuntimes/win-x64/native/avx2/llama.dll", "LLamaSharpRuntimes/win-x64/native/vulkan/ggml-vulkan.dll",
                             "LLamaSharpRuntimes/win-arm64/native/llama.dll", "LLamaSharpRuntimes/win-x64/native/../../../../evil.dll", "readme.txt" })
                    using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("x");
            }
            string engine = Path.Combine(dir, "engine");
            Assert.Equal(2, AiInstaller.ExtractEngine(pkg, engine));
            Assert.True(File.Exists(Path.Combine(engine, @"runtimes\win-x64\native\avx2\llama.dll")));
            Assert.True(File.Exists(Path.Combine(engine, @"runtimes\win-x64\native\vulkan\ggml-vulkan.dll")));
            Assert.False(File.Exists(Path.Combine(dir, "evil.dll")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class FakeServer(Func<string, byte[]> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body(request.RequestUri!.ToString())) });
    }

    [Fact]
    public async Task A_download_that_doesnt_match_its_fingerprint_is_thrown_away()
    {
        string dir = TempDir();
        try
        {
            var installer = new AiInstaller(dir, new FakeServer(_ => new byte[1000]));
            var model = AiCatalog.Light with { Bytes = 1000 };
            // Pretend the engine is there so only the model downloads.
            Directory.CreateDirectory(Path.Combine(dir, @"engine\runtimes\win-x64\native\avx2"));
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(model, false, null, CancellationToken.None));
            Assert.False(installer.IsInstalled(model));
            Assert.Empty(Directory.GetFiles(Path.Combine(dir, "models")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task A_good_download_is_kept_and_can_be_removed()
    {
        string dir = TempDir();
        try
        {
            var bytes = new byte[1000];
            Random.Shared.NextBytes(bytes);
            var model = AiCatalog.Light with { Bytes = 1000, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
            var installer = new AiInstaller(dir, new FakeServer(_ => bytes));
            Directory.CreateDirectory(Path.Combine(dir, @"engine\runtimes\win-x64\native\avx2"));
            (long, long) last = default;
            await installer.InstallAsync(model, false, new Progress<(long, long)>(p => last = p), CancellationToken.None);
            Assert.True(installer.IsInstalled(model));
            installer.Remove(model, engineToo: true);
            Assert.False(installer.IsInstalled(model));
            Assert.False(Directory.Exists(installer.EngineFolder));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Too_big_a_download_is_stopped()
    {
        string dir = TempDir();
        try
        {
            var installer = new AiInstaller(dir, new FakeServer(_ => new byte[5000]));
            Directory.CreateDirectory(Path.Combine(dir, @"engine\runtimes\win-x64\native\avx2"));
            await Assert.ThrowsAsync<InvalidDataException>(() => installer.InstallAsync(AiCatalog.Light with { Bytes = 1000 }, false, null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(Path.Combine(dir, "models")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Web_answer_prompt_lists_results_and_none_means_no_answer()
    {
        var result = new PcWorkbench.Core.CommandBar.WebResult(null,
            [new("Ryzen 5 5600 max temp", "Max temp is 90 °C.", "https://example.com/a", "example.com")]);
        string p = AskPrompt.BuildWeb("ryzen 5 5600 max temp", result);
        Assert.Contains("Search: ryzen 5 5600 max temp", p);
        Assert.Contains("- Ryzen 5 5600 max temp (example.com): Max temp is 90 °C.", p);
        Assert.Null(AskPrompt.CleanWeb("NONE<|im_end|>"));
        Assert.Null(AskPrompt.CleanWeb("  "));
        Assert.Equal("It can reach 90 °C.", AskPrompt.CleanWeb("\"It can reach **90 °C**.\""));
    }
}
