using System.Net;
using System.Security.Cryptography;
using PcWorkbench.Core.Install;

namespace PcWorkbench.Core.Tests;

public class UpdaterTests
{
    private static string Release(string tag = "v1.2.0", bool prerelease = false, bool draft = false,
        string? url = "https://github.com/mjebril93/PcWorkbench/releases/download/v1.2.0/PcWorkbench.exe",
        long size = 5, string? digest = "sha256:0000000000000000000000000000000000000000000000000000000000000000") => $$"""
        {
          "tag_name": "{{tag}}", "name": "PcWorkbench 1.2.0", "draft": {{(draft ? "true" : "false")}}, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/mjebril93/PcWorkbench/releases/tag/{{tag}}",
          "published_at": "2026-12-20T10:00:00Z",
          "body": "## What's new\r\n\r\n- **Boot time**: see how long Windows took to start.\r\n- See [the README](https://example.com) for more.",
          "assets": [
            { "name": "notes.txt", "size": 3, "browser_download_url": "https://github.com/mjebril93/PcWorkbench/releases/download/{{tag}}/notes.txt" },
            { "name": "PcWorkbench.exe", "size": {{size}}, "digest": {{(digest is null ? "null" : $"\"{digest}\"")}},
              "browser_download_url": {{(url is null ? "null" : $"\"{url}\"")}} }
          ]
        }
        """;

    [Fact]
    public void Reads_the_version_page_and_exe_of_a_release()
    {
        var r = ReleaseFeed.Parse(Release())!;
        Assert.Equal(new Version(1, 2, 0), r.Version);
        Assert.Equal("PcWorkbench 1.2.0", r.Title);
        Assert.EndsWith("/releases/tag/v1.2.0", r.PageUrl);
        Assert.EndsWith("/v1.2.0/PcWorkbench.exe", r.ExeUrl);
        Assert.Equal(5, r.ExeBytes);
        Assert.Equal(new string('0', 64), r.ExeSha256);
        Assert.True(r.CanDownload);
    }

    [Fact]
    public void Drafts_prereleases_and_bad_answers_are_ignored()
    {
        Assert.Null(ReleaseFeed.Parse(Release(prerelease: true)));
        Assert.Null(ReleaseFeed.Parse(Release(draft: true)));
        Assert.Null(ReleaseFeed.Parse(Release(tag: "latest")));
        Assert.Null(ReleaseFeed.Parse("<html>rate limited</html>"));
        Assert.Null(ReleaseFeed.Parse("[]"));
    }

    [Fact]
    public void An_exe_from_anywhere_else_or_without_a_fingerprint_cant_be_downloaded()
    {
        Assert.False(ReleaseFeed.Parse(Release(url: "https://evil.example/PcWorkbench.exe"))!.CanDownload);
        Assert.False(ReleaseFeed.Parse(Release(url: "https://github.com/someone-else/PcWorkbench/releases/download/v1.2.0/PcWorkbench.exe"))!.CanDownload);
        Assert.False(ReleaseFeed.Parse(Release(digest: null))!.CanDownload);
        Assert.False(ReleaseFeed.Parse(Release(digest: "sha256:short"))!.CanDownload);
    }

    [Theory]
    [InlineData("v1.2.0", "1.1.0", true)]
    [InlineData("v1.1.0", "1.1.0", false)]
    [InlineData("v1.0.9", "1.1.0", false)]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("v2.0", "1.9.9", true)]
    public void Only_a_higher_version_counts_as_newer(string tag, string current, bool newer)
    {
        var r = ReleaseFeed.Parse(Release(tag: tag))!;
        Assert.Equal(newer, ReleaseFeed.IsNewer(r, current));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V1.2.3-beta", "1.2.3")]
    [InlineData("1.2.3+abc", "1.2.3")]
    public void Version_tags_are_read_leniently(string tag, string expected) =>
        Assert.Equal(Version.Parse(expected), ReleaseFeed.ParseVersion(tag));

    [Fact]
    public void Release_notes_become_plain_text()
    {
        string text = ReleaseFeed.PlainNotes(ReleaseFeed.Parse(Release())!.Notes);
        Assert.Equal("• Boot time: see how long Windows took to start.\n• See the README for more.", text);
        string real = "Seven new features.\n\n## Download\n\n**PcWorkbench.exe** below is a single file.\n\n## What's new\n\n- **Crashes:** explained.\n\n## Fixes\n\n- Smoother search.";
        Assert.Equal("Seven new features.\n\n• Crashes: explained.\n\nFixes\n\n• Smoother search.", ReleaseFeed.PlainNotes(real));
        Assert.EndsWith("…", ReleaseFeed.PlainNotes(string.Join("\n", Enumerable.Repeat("- a long line of notes", 100)), 200));
    }

    private sealed class FakeGitHub(byte[] exe, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(exe) });
        }
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "pcw-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ReleaseInfo ReleaseFor(byte[] exe) =>
        ReleaseFeed.Parse(Release(size: exe.Length, digest: "sha256:" + Convert.ToHexString(SHA256.HashData(exe))))!;

    [Fact]
    public async Task A_matching_download_is_kept()
    {
        string dir = TempDir();
        try
        {
            byte[] exe = [1, 2, 3, 4, 5, 6, 7];
            var updater = new Updater(dir, handler: new FakeGitHub(exe));
            string path = await updater.DownloadAsync(ReleaseFor(exe), null, CancellationToken.None);
            Assert.Equal(exe, File.ReadAllBytes(path));
            Assert.StartsWith(dir, path);
            Assert.Empty(Directory.GetFiles(dir, "*.part"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_download_that_doesnt_match_its_fingerprint_is_thrown_away()
    {
        string dir = TempDir();
        try
        {
            byte[] real = [1, 2, 3, 4, 5, 6, 7], tampered = [1, 2, 3, 4, 5, 6, 8];
            var updater = new Updater(dir, handler: new FakeGitHub(tampered));
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(ReleaseFor(real), null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_download_of_the_wrong_size_is_thrown_away()
    {
        string dir = TempDir();
        try
        {
            byte[] exe = [1, 2, 3, 4, 5, 6, 7];
            var bigger = new Updater(dir, handler: new FakeGitHub([.. exe, 9]));
            await Assert.ThrowsAsync<InvalidDataException>(() => bigger.DownloadAsync(ReleaseFor(exe), null, CancellationToken.None));
            var shorter = new Updater(dir, handler: new FakeGitHub(exe[..3]));
            await Assert.ThrowsAsync<InvalidDataException>(() => shorter.DownloadAsync(ReleaseFor(exe), null, CancellationToken.None));
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_release_without_a_fingerprint_is_never_downloaded()
    {
        string dir = TempDir();
        try
        {
            var github = new FakeGitHub([1, 2, 3]);
            var updater = new Updater(dir, handler: github);
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(ReleaseFeed.Parse(Release(digest: null))!, null, CancellationToken.None));
            Assert.Empty(github.Asked);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task No_release_yet_is_not_an_error()
    {
        var updater = new Updater(TempDir(), handler: new FakeGitHub([], HttpStatusCode.NotFound));
        Assert.Null(await updater.GetLatestAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_local_feed_file_can_stand_in_for_GitHub()
    {
        string dir = TempDir();
        try
        {
            string feed = Path.Combine(dir, "feed.json");
            File.WriteAllText(feed, Release());
            var github = new FakeGitHub([]);
            var r = await new Updater(dir, feed, github).GetLatestAsync(CancellationToken.None);
            Assert.Equal(new Version(1, 2, 0), r!.Version);
            Assert.Empty(github.Asked);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Swap_puts_the_new_exe_in_place_and_keeps_the_old_one_until_cleanup()
    {
        string dir = TempDir();
        try
        {
            string current = Path.Combine(dir, "PcWorkbench.exe"), downloaded = Path.Combine(dir, "updates", "PcWorkbench-1.2.0.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(downloaded)!);
            File.WriteAllText(current, "old");
            File.WriteAllText(downloaded, "new");
            File.WriteAllText(Updater.OldPath(current), "from an earlier update");

            Updater.Swap(current, downloaded);
            Assert.Equal("new", File.ReadAllText(current));
            Assert.Equal("old", File.ReadAllText(Updater.OldPath(current)));
            Assert.False(File.Exists(current + ".new"));

            new Updater(Path.Combine(dir, "updates")).CleanUp(current);
            Assert.False(File.Exists(Updater.OldPath(current)));
            Assert.False(File.Exists(downloaded));
            Assert.Equal("new", File.ReadAllText(current));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Swap_works_while_the_old_exe_is_open_and_puts_it_back_if_it_fails()
    {
        string dir = TempDir();
        try
        {
            string current = Path.Combine(dir, "PcWorkbench.exe"), downloaded = Path.Combine(dir, "new.exe");
            File.WriteAllText(current, "old");
            File.WriteAllText(downloaded, "new");
            // A running exe is open without delete sharing blocked for renames; FileShare.Delete stands in for that here.
            using (new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                Updater.Swap(current, downloaded);
            Assert.Equal("new", File.ReadAllText(current));

            // A missing download fails before anything is touched.
            File.Delete(downloaded);
            Assert.ThrowsAny<IOException>(() => Updater.Swap(current, downloaded));
            Assert.Equal("new", File.ReadAllText(current));
        }
        finally { Directory.Delete(dir, true); }
    }
}
