using System.Runtime.CompilerServices;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace PcWorkbench.Core.Ask;

/// <summary>
/// Runs the downloaded model on this PC (llama.cpp through LLamaSharp). The model is loaded only while answering and
/// unloaded after a minute of quiet, so it uses no memory in the background. One question at a time.
/// </summary>
public sealed class AiEngine : IDisposable
{
    private static readonly TimeSpan UnloadAfter = TimeSpan.FromSeconds(60);
    private static bool _configured;
    private static bool _gpuConfigured;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Timer _idle;
    private LLamaWeights? _weights;
    private ModelParams? _params;
    private string? _loaded;

    public AiEngine() => _idle = new Timer(_ => Unload(), null, Timeout.Infinite, Timeout.Infinite);

    public bool UsingGraphicsCard { get; private set; }
    public bool IsLoaded => _weights is not null;

    /// <summary>
    /// Points LLamaSharp at the downloaded engine. Windows only lets a program load it once, so this sticks until
    /// PcWorkbench restarts (installing the graphics-card engine later takes effect after a restart).
    /// </summary>
    public static void Configure(string engineFolder, bool graphicsCard)
    {
        if (_configured) return;
        NativeLibraryConfig.All
            .WithSearchDirectory(engineFolder)
            .WithVulkan(graphicsCard)
            .WithCuda(false)
            .WithAutoFallback(true)
            .WithLogCallback((_, _) => { });
        _configured = true;
        _gpuConfigured = graphicsCard;
    }

    public static bool IsConfigured => _configured;

    /// <summary>Streams the answer piece by piece.</summary>
    public async IAsyncEnumerable<string> AskAsync(string modelPath, string prompt, int maxTokens = 220, [EnumeratorCancellation] CancellationToken ct = default,
        float temperature = 0.3f)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _idle.Change(Timeout.Infinite, Timeout.Infinite);
            Load(modelPath);
            var executor = new StatelessExecutor(_weights!, _params!);
            var inference = new InferenceParams
            {
                MaxTokens = maxTokens,
                AntiPrompts = ["<|im_end|>", "<|endoftext|>"],
                SamplingPipeline = new DefaultSamplingPipeline { Temperature = temperature, TopP = 0.9f, RepeatPenalty = 1.1f },
            };
            await foreach (var piece in executor.InferAsync(prompt, inference, ct))
                yield return piece;
        }
        finally
        {
            _idle.Change(UnloadAfter, Timeout.InfiniteTimeSpan);
            _gate.Release();
        }
    }

    private void Load(string modelPath)
    {
        if (_loaded == modelPath && _weights is not null) return;
        UnloadNow();
        // Try the graphics card first (all layers), then fall back to the processor if it can't take the model.
        if (_gpuConfigured)
        {
            try
            {
                _params = new ModelParams(modelPath) { ContextSize = 4096, GpuLayerCount = 99 };
                _weights = LLamaWeights.LoadFromFile(_params);
                _loaded = modelPath;
                UsingGraphicsCard = true;
                return;
            }
            catch (Exception e) when (e is LLama.Exceptions.LoadWeightsFailedException or LLama.Exceptions.RuntimeError) { }
        }
        _params = new ModelParams(modelPath) { ContextSize = 4096, GpuLayerCount = 0 };
        _weights = LLamaWeights.LoadFromFile(_params);
        _loaded = modelPath;
        UsingGraphicsCard = false;
    }

    private void Unload()
    {
        if (!_gate.Wait(0)) return;   // busy answering; the next idle timer will try again
        try { UnloadNow(); }
        finally { _gate.Release(); }
    }

    private void UnloadNow()
    {
        _weights?.Dispose();
        _weights = null;
        _params = null;
        _loaded = null;
    }

    public void Dispose()
    {
        _idle.Dispose();
        UnloadNow();
    }
}
