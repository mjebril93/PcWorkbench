using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Ask;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.ViewModels;

/// <summary>One model in the chooser, with how well it suits this PC.</summary>
public partial class ModelOption : ObservableObject
{
    public required AiModel Model { get; init; }
    public string Name => Model.Name;
    public string Summary => Model.Summary;
    public required string Fit { get; init; }
    public required bool IsRecommended { get; init; }
    public required string DownloadText { get; init; }

    [ObservableProperty] private bool _isInstalled;
    [ObservableProperty] private bool _isActive;
}

/// <summary>Ask your PC: questions answered from PcWorkbench's own records by a small AI model running on this PC.</summary>
public partial class AskViewModel : ObservableObject
{
    private readonly AskService _ask;
    private readonly ISettingsStore _settings;
    private CancellationTokenSource? _download;
    private CancellationTokenSource? _answering;

    public AskViewModel(AskService ask, ISettingsStore settings)
    {
        _ask = ask;
        _settings = settings;
    }

    public ObservableCollection<ModelOption> Models { get; } = [];
    public ObservableCollection<string> Facts { get; } = [];

    public IReadOnlyList<string> Examples { get; } =
    [
        "Why was my PC slow last night?",
        "Is my PC running hot?",
        "What's using my internet?",
        "Why did my PC crash?",
        "How much does my PC cost in electricity?",
        "How did my last game run?",
        "How is my PC doing?",
        "What changed on my PC this week?",
        "Why is my PC slow to start?",
    ];

    [ObservableProperty] private bool _isReady;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _setupText = "";
    [ObservableProperty] private string _question = "";
    [ObservableProperty] private string _answer = "";
    [ObservableProperty] private string? _askedQuestion;
    [ObservableProperty] private bool _isAnswering;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private string _downloadText = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _webAnswers;

    partial void OnWebAnswersChanged(bool value)
    {
        if (_settings.Current.AiWebAnswers != value) _settings.Update(s => s.AiWebAnswers = value);
    }

    public void Activate() => Refresh();

    public void Deactivate() { }

    private void Refresh()
    {
        var setup = _ask.Setup;
        var recommended = AiCatalog.Recommend(setup);
        bool gpu = _ask.HasGraphicsCard;
        var active = _ask.Model;
        Models.Clear();
        foreach (var m in AiCatalog.Models)
        {
            long bytes = AiCatalog.DownloadBytes(m, _ask.Installer.CpuEngineInstalled && (!gpu || _ask.Installer.GpuEngineInstalled), gpu);
            Models.Add(new ModelOption
            {
                Model = m,
                Fit = AiCatalog.Fit(m, setup),
                IsRecommended = m == recommended,
                DownloadText = $"Download ({ByteSize.Format(bytes)})",
                IsInstalled = _ask.Installer.IsInstalled(m) && _ask.Installer.CpuEngineInstalled,
                IsActive = m == active,
            });
        }
        IsReady = active is not null;
        WebAnswers = _settings.Current.AiWebAnswers;
        string where = gpu ? $"your graphics card ({setup.GraphicsCard})" : "your processor";
        SetupText = $"Ask questions about your PC in your own words. A small AI model runs on this PC: nothing you ask is sent online, " +
                    $"and there's no account or key. It answers from what PcWorkbench has recorded (Timeline, Crashes, Connections, Power, Game reports), " +
                    $"so it stays accurate, and says so when it doesn't know. This PC: {setup.RamGb:0} GB of memory; it will run on {where}.";
        Status = active is null ? "Not set up yet: pick a model below."
            : $"Using {active.Name} · {ByteSize.Format(_ask.Installer.SizeOnDisk())} on disk · nothing leaves this PC";
    }

    // ------------------------------------------------------------------ setup

    [RelayCommand]
    private async Task DownloadAsync(ModelOption option)
    {
        if (IsDownloading) return;
        var cts = _download = new CancellationTokenSource();
        IsDownloading = true;
        Error = null;
        DownloadPercent = 0;
        DownloadText = $"Downloading {option.Name}…";
        try
        {
            var progress = new Progress<(long Done, long Total)>(p =>
            {
                DownloadPercent = p.Total == 0 ? 0 : p.Done * 100.0 / p.Total;
                DownloadText = $"Downloading {option.Name}: {ByteSize.Format(p.Done)} of {ByteSize.Format(p.Total)}";
            });
            await Task.Run(() => _ask.Installer.InstallAsync(option.Model, _ask.HasGraphicsCard, progress, cts.Token), cts.Token);
            _settings.Update(s => s.AiModel = option.Model.Id);
        }
        catch (OperationCanceledException)
        {
            Error = "Download cancelled. Nothing was kept.";
        }
        catch (Exception e)
        {
            Error = e is HttpRequestException ? "The download failed. Check the internet connection and try again." : e.Message;
        }
        finally
        {
            IsDownloading = false;
            _download = null;
            Refresh();
        }
    }

    [RelayCommand]
    private void CancelDownload() => _download?.Cancel();

    [RelayCommand]
    private void Use(ModelOption option)
    {
        _settings.Update(s => s.AiModel = option.Model.Id);
        Refresh();
    }

    [RelayCommand]
    private async Task RemoveAsync(ModelOption option)
    {
        bool last = Models.Count(m => m.IsInstalled) == 1;
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Remove {option.Name}?",
            Content = last
                ? $"This deletes the model and the AI engine from this PC ({ByteSize.Format(_ask.Installer.SizeOnDisk())}). Ask your PC turns off until you download a model again."
                : $"This deletes the model from this PC ({ByteSize.Format(option.Model.Bytes)}).",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        try
        {
            _ask.Installer.Remove(option.Model, engineToo: last);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The engine files stay in use until PcWorkbench restarts.
            Error = "Some files are still in use; they'll be removable after PcWorkbench restarts.";
        }
        if (_settings.Current.AiModel == option.Model.Id)
            _settings.Update(s => s.AiModel = AiCatalog.Models.FirstOrDefault(m => m != option.Model && _ask.Installer.IsInstalled(m))?.Id);
        Refresh();
    }

    // ------------------------------------------------------------------ asking

    [RelayCommand]
    private Task AskExampleAsync(string example)
    {
        Question = example;
        return AskAsync();
    }

    [RelayCommand]
    private async Task AskAsync()
    {
        string q = Question.Trim();
        if (q.Length == 0 || !IsReady) return;
        _answering?.Cancel();
        var cts = _answering = new CancellationTokenSource();
        AskedQuestion = q;
        Answer = "";
        Facts.Clear();
        Error = null;
        IsAnswering = true;
        try
        {
            var facts = await _ask.GatherAsync(q, cts.Token);
            foreach (var f in facts) Facts.Add(f);
            var sb = new StringBuilder();
            await foreach (var piece in _ask.AnswerAsync(q, facts, cts.Token))
            {
                sb.Append(piece);
                Answer = AskPrompt.Clean(sb.ToString());
            }
            if (Answer.Length == 0) Answer = "No answer came back. Try asking in other words.";
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            Error = "The model couldn't answer: " + e.Message;
        }
        finally
        {
            if (_answering == cts) IsAnswering = false;
        }
    }

    [RelayCommand]
    private void Stop() => _answering?.Cancel();

    /// <summary>From the command bar: ask straight away when the page opens.</summary>
    public void AskFromElsewhere(string question)
    {
        Question = question;
        Application.Current?.Dispatcher.BeginInvoke(async () =>
        {
            Refresh();
            await AskAsync();
        });
    }
}
