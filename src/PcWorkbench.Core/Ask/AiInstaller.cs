using System.IO.Compression;
using System.Security.Cryptography;

namespace PcWorkbench.Core.Ask;

/// <summary>
/// Downloads the model and engine into %LOCALAPPDATA%\PcWorkbench\ai, checks each file's fingerprint before using it,
/// and removes them again. Never touches anything outside that folder.
/// </summary>
public sealed class AiInstaller
{
    private readonly HttpClient _http;

    public AiInstaller(string folder, HttpMessageHandler? handler = null)
    {
        Folder = folder;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PcWorkbench/1.0 (Windows desktop app)");
    }

    public string Folder { get; }
    public string EngineFolder => Path.Combine(Folder, "engine");
    public string ModelPath(AiModel m) => Path.Combine(Folder, "models", m.FileName);

    public bool IsInstalled(AiModel m) => File.Exists(ModelPath(m)) && new FileInfo(ModelPath(m)).Length == m.Bytes;
    public bool CpuEngineInstalled => Directory.Exists(Path.Combine(EngineFolder, "runtimes", "win-x64", "native", "avx2"));
    public bool GpuEngineInstalled => Directory.Exists(Path.Combine(EngineFolder, "runtimes", "win-x64", "native", "vulkan"));

    /// <summary>Downloads what's missing. Progress is (bytes done, bytes total). A failed or cancelled download leaves nothing half-done behind.</summary>
    public async Task InstallAsync(AiModel model, bool graphicsCard, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        var engine = new List<EnginePackage>();
        if (!CpuEngineInstalled) engine.Add(AiCatalog.Cpu);
        if (graphicsCard && !GpuEngineInstalled) engine.Add(AiCatalog.Vulkan);
        long total = engine.Sum(p => p.Bytes) + (IsInstalled(model) ? 0 : model.Bytes), done = 0;
        var report = new Progress<long>(n => progress?.Report((done + n, total)));

        foreach (var pkg in engine)
        {
            string tmp = Path.Combine(Folder, pkg.Id + ".nupkg.part");
            await DownloadAsync(pkg.Url, tmp, pkg.Bytes, report, ct);
            try
            {
                if (!HashMatches(tmp, SHA512.Create(), Convert.FromBase64String(pkg.Sha512Base64)))
                    throw new InvalidDataException("The engine download didn't match its fingerprint, so it wasn't used. Try again.");
                ExtractEngine(tmp, EngineFolder);
            }
            finally
            {
                File.Delete(tmp);
            }
            done += pkg.Bytes;
        }

        if (!IsInstalled(model))
        {
            string final = ModelPath(model), tmp = final + ".part";
            Directory.CreateDirectory(Path.GetDirectoryName(final)!);
            await DownloadAsync(model.Url, tmp, model.Bytes, report, ct);
            if (!HashMatches(tmp, SHA256.Create(), Convert.FromHexString(model.Sha256)))
            {
                File.Delete(tmp);
                throw new InvalidDataException("The model download didn't match its fingerprint, so it wasn't used. Try again.");
            }
            File.Move(tmp, final, overwrite: true);
        }
        progress?.Report((total, total));
    }

    private async Task DownloadAsync(string url, string path, long expected, IProgress<long> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            await using var src = await response.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
            var buffer = new byte[1 << 16];
            long got = 0, lastReport = 0;
            int n;
            while ((n = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                got += n;
                if (got > expected + 1024) throw new InvalidDataException("The download was bigger than expected, so it was stopped.");
                if (got - lastReport > 1 << 20) { progress.Report(got); lastReport = got; }
            }
            progress.Report(got);
        }
        catch
        {
            try { File.Delete(path); } catch (IOException) { }
            throw;
        }
    }

    public static bool HashMatches(string path, HashAlgorithm algorithm, byte[] expected)
    {
        using (algorithm)
        using (var f = File.OpenRead(path))
            return algorithm.ComputeHash(f).AsSpan().SequenceEqual(expected);
    }

    /// <summary>
    /// Copies only the Windows x64 engine files out of a NuGet package: LLamaSharpRuntimes/win-x64/native/... →
    /// engine/runtimes/win-x64/native/... (the layout LLamaSharp looks for). Nothing else is extracted.
    /// </summary>
    public static int ExtractEngine(string nupkg, string engineFolder)
    {
        const string prefix = "LLamaSharpRuntimes/win-x64/native/";
        string root = Path.GetFullPath(Path.Combine(engineFolder, "runtimes", "win-x64", "native")) + Path.DirectorySeparatorChar;
        int count = 0;
        using var zip = ZipFile.OpenRead(nupkg);
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            string target = Path.GetFullPath(Path.Combine(root, name[prefix.Length..]));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;   // never write outside the engine folder
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            count++;
        }
        return count;
    }

    /// <summary>Removes a model; with <paramref name="engineToo"/>, the engine as well when no model is left.</summary>
    public void Remove(AiModel model, bool engineToo)
    {
        string path = ModelPath(model);
        if (File.Exists(path)) File.Delete(path);
        if (engineToo && !AiCatalog.Models.Any(IsInstalled) && Directory.Exists(EngineFolder))
            Directory.Delete(EngineFolder, recursive: true);
    }

    public long SizeOnDisk() =>
        Directory.Exists(Folder) ? new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
}
