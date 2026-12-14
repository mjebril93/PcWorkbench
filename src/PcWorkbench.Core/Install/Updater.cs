using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcWorkbench.Core.Install;

/// <summary>A published PcWorkbench release, as GitHub describes it.</summary>
public sealed record ReleaseInfo(
    Version Version, string Tag, string Title, string Notes, string PageUrl, DateTime Published,
    string? ExeUrl, long ExeBytes, string? ExeSha256)
{
    /// <summary>True when the release has an exe with a fingerprint, so it can be downloaded and checked.</summary>
    public bool CanDownload => ExeUrl is not null && ExeSha256 is not null && ExeBytes > 0;
}

/// <summary>Reads GitHub's "latest release" answer for PcWorkbench.</summary>
public static class ReleaseFeed
{
    public const string Repo = "mjebril93/PcWorkbench";
    public const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    /// <summary>Only exes from this repository's own releases are ever downloaded.</summary>
    public const string DownloadPrefix = "https://github.com/" + Repo + "/releases/download/";
    public const string ExeName = "PcWorkbench.exe";

    /// <summary>The release, or null for drafts, pre-releases and anything unreadable.</summary>
    public static ReleaseInfo? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (Bool(r, "draft") || Bool(r, "prerelease")) return null;
            string tag = Str(r, "tag_name") ?? "";
            if (ParseVersion(tag) is not { } version) return null;

            string? url = null, sha = null;
            long bytes = 0;
            if (r.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (!string.Equals(Str(a, "name"), ExeName, StringComparison.OrdinalIgnoreCase)) continue;
                    string? u = Str(a, "browser_download_url");
                    if (u is null || !u.StartsWith(DownloadPrefix, StringComparison.Ordinal)) continue;
                    url = u;
                    bytes = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;
                    string? digest = Str(a, "digest");
                    sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                          && Regex.IsMatch(digest[7..], "^[0-9a-fA-F]{64}$") ? digest[7..].ToLowerInvariant() : null;
                    break;
                }
            }
            DateTime published = DateTime.TryParse(Str(r, "published_at"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var p)
                ? p.ToLocalTime() : DateTime.MinValue;
            return new ReleaseInfo(version, tag, Str(r, "name") is { Length: > 0 } t ? t : "PcWorkbench " + version.ToString(3),
                Str(r, "body") ?? "", Str(r, "html_url") ?? ReleasesPage, published, url, bytes, sha);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v1.2.0" or "1.2" → 1.2.0; anything after "-" or "+" is ignored.</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(['-', '+', ' ']);
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    public static bool IsNewer(ReleaseInfo release, string currentVersion) =>
        ParseVersion(currentVersion) is { } current && release.Version > current;

    /// <summary>
    /// Release notes in plain text for the app: heading and bold marks removed, bullets kept, the download/install
    /// section left out (it's about getting the exe, which the app does itself) and a "What's new" heading dropped
    /// (the box is already called that). Cut to about <paramref name="max"/> characters.
    /// </summary>
    public static string PlainNotes(string markdown, int max = 900)
    {
        var lines = new List<string>();
        bool skipping = false;
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            string line = raw.TrimEnd();
            if (Regex.Match(line, @"^#{1,6}\s*(.+)$") is { Success: true } heading)
            {
                string title = heading.Groups[1].Value.Trim().TrimEnd(':');
                skipping = Regex.IsMatch(title, @"^(downloads?|install(ing|ation)?|how to (install|update))$", RegexOptions.IgnoreCase);
                if (skipping || Regex.IsMatch(title, @"^what['’]s (new|changed)$", RegexOptions.IgnoreCase)) continue;
            }
            if (skipping) continue;
            if (line.Length == 0) { if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(""); continue; }
            line = Regex.Replace(line, @"^#{1,6}\s*", "");
            line = Regex.Replace(line, @"^\s*[-*]\s+", "• ");
            line = line.Replace("**", "").Replace("__", "").Replace("`", "");
            line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]+\)", "$1");
            lines.Add(line);
        }
        string text = string.Join("\n", lines).Trim();
        if (text.Length <= max) return text;
        int end = text.LastIndexOf('\n', max);
        return (end > max / 2 ? text[..end] : text[..max]).TrimEnd() + "\n…";
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>
/// Asks GitHub for the latest release, downloads its exe into PcWorkbench's own updates folder, checks the
/// fingerprint GitHub lists for it, and swaps it in for the running exe (a running exe can be renamed, not overwritten).
/// </summary>
public sealed class Updater
{
    private readonly HttpClient _http;
    private readonly string _feed;

    /// <param name="folder">Where downloads go (…\PcWorkbench\updates).</param>
    /// <param name="feed">The latest-release address, or a local .json file (tests and visual checks).</param>
    public Updater(string folder, string? feed = null, HttpMessageHandler? handler = null, string? version = null)
    {
        Folder = folder;
        _feed = feed ?? ReleaseFeed.LatestUrl;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"PcWorkbench/{version ?? "1.0"} (Windows desktop app)");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public string Folder { get; }

    /// <summary>The latest release, or null if there is none or it couldn't be read. Throws on network errors.</summary>
    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct)
    {
        if (File.Exists(_feed)) return ReleaseFeed.Parse(await File.ReadAllTextAsync(_feed, ct));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await _http.GetAsync(_feed, timeout.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no release published yet
        response.EnsureSuccessStatusCode();
        return ReleaseFeed.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
    }

    public string DownloadPath(ReleaseInfo r) => Path.Combine(Folder, $"PcWorkbench-{r.Version.ToString(3)}.exe");

    /// <summary>
    /// Downloads the release's exe and checks its size and fingerprint. Returns the checked file. A failed,
    /// cancelled or mismatched download leaves nothing behind.
    /// </summary>
    public async Task<string> DownloadAsync(ReleaseInfo r, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        if (!r.CanDownload || !r.ExeUrl!.StartsWith(ReleaseFeed.DownloadPrefix, StringComparison.Ordinal))
            throw new InvalidDataException("This release has no PcWorkbench.exe with a fingerprint to check, so it can't be installed from here.");
        string final = DownloadPath(r);
        if (File.Exists(final) && new FileInfo(final).Length == r.ExeBytes && Matches(final, r.ExeSha256!))
            return final;

        Directory.CreateDirectory(Folder);
        string tmp = final + ".part";
        try
        {
            using var response = await _http.GetAsync(r.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using (var src = await response.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                var buffer = new byte[1 << 16];
                long got = 0, lastReport = 0;
                int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0)
                {
                    got += n;
                    if (got > r.ExeBytes) throw new InvalidDataException("The download was bigger than expected, so it was stopped.");
                    await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    if (got - lastReport > 1 << 20) { progress?.Report((got, r.ExeBytes)); lastReport = got; }
                }
                if (got != r.ExeBytes) throw new InvalidDataException("The download was incomplete. Try again.");
            }
            if (!Matches(tmp, r.ExeSha256!))
                throw new InvalidDataException("The download didn't match the fingerprint GitHub lists for it, so it wasn't used. Try again.");
            File.Move(tmp, final, overwrite: true);
            progress?.Report((r.ExeBytes, r.ExeBytes));
            return final;
        }
        catch
        {
            try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public static bool Matches(string path, string sha256Hex)
    {
        using var sha = SHA256.Create();
        using var f = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(f)).Equals(sha256Hex, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Puts <paramref name="newExe"/> in place of <paramref name="currentExe"/>, which may be running: the old one is
    /// renamed to ".old" (removed at the next start) and the new one moved in. If anything fails, the old one is put back.
    /// </summary>
    public static void Swap(string currentExe, string newExe)
    {
        string old = OldPath(currentExe);
        if (File.Exists(old)) File.Delete(old);   // left from the update before; not running any more
        // Copy next to the target first (same drive), so the final step is a rename.
        string staged = currentExe + ".new";
        File.Copy(newExe, staged, overwrite: true);
        File.Move(currentExe, old);
        try
        {
            File.Move(staged, currentExe);
        }
        catch
        {
            File.Move(old, currentExe);
            try { File.Delete(staged); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    public static string OldPath(string exe) => exe + ".old";

    /// <summary>At start-up: removes the previous version left by <see cref="Swap"/> and finished downloads.</summary>
    public void CleanUp(string? runningExe)
    {
        if (runningExe is not null)
            try { if (File.Exists(OldPath(runningExe))) File.Delete(OldPath(runningExe)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (!Directory.Exists(Folder)) return;
        foreach (var f in Directory.EnumerateFiles(Folder, "PcWorkbench-*.exe*"))
            try { File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
