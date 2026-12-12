namespace PcWorkbench.Core.Ask;

/// <summary>A downloadable model, pinned to an exact file (repository commit + SHA-256) so nothing can be swapped in.</summary>
public sealed record AiModel(
    string Id,
    string Name,
    string Summary,
    string FileName,
    string Url,
    long Bytes,
    string Sha256,
    double MinRamGb);

/// <summary>A piece of the engine (llama.cpp, from LLamaSharp's official NuGet packages), pinned by SHA-512.</summary>
public sealed record EnginePackage(string Id, string Url, long Bytes, string Sha512Base64, bool GraphicsCard);

/// <summary>The models and engine pieces "Ask your PC" can use, and which model suits which PC.</summary>
public static class AiCatalog
{
    public const string EngineVersion = "0.30.0";

    public static readonly AiModel Standard = new(
        "qwen3.5-2b", "Standard (Qwen3.5 2B)",
        "Clearer, more natural answers. Best on PCs with 8 GB of memory or more; fastest with a graphics card.",
        "Qwen3.5-2B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-2B-GGUF/resolve/f6d5376be1edb4d416d56da11e5397a961aca8ae/Qwen3.5-2B-Q4_K_M.gguf",
        1_280_835_840, "aaf42c8b7c3cab2bf3d69c355048d4a0ee9973d48f16c731c0520ee914699223", 6);

    public static readonly AiModel Light = new(
        "qwen3.5-0.8b", "Light (Qwen3.5 0.8B)",
        "Smaller and quicker, for laptops and PCs with little memory. Answers are simpler and sometimes clumsy.",
        "Qwen3.5-0.8B-Q4_K_M.gguf",
        "https://huggingface.co/unsloth/Qwen3.5-0.8B-GGUF/resolve/6ab461498e2023f6e3c1baea90a8f0fe38ab64d0/Qwen3.5-0.8B-Q4_K_M.gguf",
        532_517_120, "bd258782e35f7f458f8aced1adc053e6e92e89bc735ba3be89d38a06121dc517", 3);

    public static IReadOnlyList<AiModel> Models { get; } = [Standard, Light];

    public static AiModel? Find(string? id) => Models.FirstOrDefault(m => m.Id == id);

    public static readonly EnginePackage Cpu = new("llamasharp.backend.cpu",
        $"https://api.nuget.org/v3-flatcontainer/llamasharp.backend.cpu/{EngineVersion}/llamasharp.backend.cpu.{EngineVersion}.nupkg",
        42_345_236, "MR7HaL4diwFvKpSSeyzrDa6G90HqwgrsJaE001yno2z9BgMyF1zGzMoAn+2gpo2DIX7TCwNyRFM7o7WgFJDbGQ==", GraphicsCard: false);

    public static readonly EnginePackage Vulkan = new("llamasharp.backend.vulkan.windows",
        $"https://api.nuget.org/v3-flatcontainer/llamasharp.backend.vulkan.windows/{EngineVersion}/llamasharp.backend.vulkan.windows.{EngineVersion}.nupkg",
        17_442_664, "h167FbFdebdqEl0+cBDaAB0z44MiFbbCQOInVlpdvatpdazu05DlMfPbTZ/3v0OF9PIKxINw/dTavjeionOxkg==", GraphicsCard: true);

    /// <summary>What we know about this PC to recommend a model.</summary>
    public sealed record PcSetup(double RamGb, string? GraphicsCard, bool IsLaptop);

    /// <summary>A dedicated graphics card that can run the model (integrated graphics share memory and aren't much faster).</summary>
    public static bool IsDedicated(string? gpu) =>
        gpu is not null && (gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || gpu.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase)
            || gpu.Contains("Arc A", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Arc B", StringComparison.OrdinalIgnoreCase));

    public static AiModel Recommend(PcSetup pc) => pc.RamGb >= 8 ? Standard : Light;

    /// <summary>"Recommended for this PC: …" / why the other one is a worse fit.</summary>
    public static string Fit(AiModel model, PcSetup pc)
    {
        bool gpu = IsDedicated(pc.GraphicsCard);
        string speed = model == Standard
            ? gpu ? "about 1 second per answer with your graphics card" : "about 2–5 seconds per answer on the processor"
            : gpu ? "under a second per answer" : "about 1–2 seconds per answer";
        if (pc.RamGb < model.MinRamGb) return $"Not a good fit: needs about {model.MinRamGb:0} GB of memory, this PC has {pc.RamGb:0} GB.";
        return Recommend(pc) == model
            ? $"Recommended for this PC ({speed})."
            : model == Light ? $"Works here too ({speed}), but Standard gives better answers on this PC." : $"Possible, but may be slow on this PC ({speed}).";
    }

    /// <summary>Total download for a model plus the engine pieces this PC needs.</summary>
    public static long DownloadBytes(AiModel model, bool engineInstalled, bool graphicsCard) =>
        model.Bytes + (engineInstalled ? 0 : Cpu.Bytes + (graphicsCard ? Vulkan.Bytes : 0));
}
