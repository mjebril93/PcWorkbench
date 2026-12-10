using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Repair;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed class RepairItem(RepairTool tool, SymbolRegular icon, IAsyncRelayCommand run)
{
    public RepairTool Tool { get; } = tool;
    public string Title => Tool.Title;
    public string Subtitle => CanRun ? $"{Tool.Subtitle} · {Tool.Duration}" : "Needs administrator";
    public SymbolRegular Icon { get; } = icon;
    public bool CanRun => !Tool.NeedsAdmin || Elevation.IsElevated;
    public string Tooltip => Tool.Description;
    public IAsyncRelayCommand Run { get; } = run;
}

/// <summary>The Dashboard's Repair tools: one runs at a time, with live output and a plain-words result.</summary>
public partial class RepairViewModel : ObservableObject
{
    private const int MaxLines = 400;
    private readonly List<string> _lines = [];
    private CancellationTokenSource? _cts;

    private static readonly Dictionary<string, SymbolRegular> Icons = new()
    {
        ["sfc"] = SymbolRegular.DocumentSearch24,
        ["dism"] = SymbolRegular.WrenchScrewdriver24,
        ["netreset"] = SymbolRegular.NetworkCheck24,
        ["wureset"] = SymbolRegular.ArrowSync24,
        ["chkdsk"] = SymbolRegular.Storage24,
        ["trim"] = SymbolRegular.FlashCheckmark24,
        ["store"] = SymbolRegular.StoreMicrosoft24,
        ["icons"] = SymbolRegular.Icons24,
        ["audio"] = SymbolRegular.SpeakerSettings24,
        ["battery"] = SymbolRegular.BatteryCharge24,
    };

    public RepairViewModel()
    {
        bool hasBattery = System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus
                          != System.Windows.Forms.BatteryChargeStatus.NoSystemBattery;
        foreach (var tool in RepairCatalog.All.Where(t => !t.LaptopOnly || hasBattery))
        {
            var t = tool;
            Tools.Add(new RepairItem(t, Icons.GetValueOrDefault(t.Id, SymbolRegular.Wrench24),
                new AsyncRelayCommand(() => StartAsync(t), () => !IsRunning && (!t.NeedsAdmin || Elevation.IsElevated))));
        }
    }

    public ObservableCollection<RepairItem> Tools { get; } = [];
    public bool IsElevated => Elevation.IsElevated;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _showPanel;
    [ObservableProperty] private string _runningTitle = "";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private bool _showOutcome;
    [ObservableProperty] private string _outcomeTitle = "";
    [ObservableProperty] private string _outcomeText = "";
    [ObservableProperty] private InfoBarSeverity _outcomeSeverity;

    partial void OnIsRunningChanged(bool value)
    {
        foreach (var t in Tools) t.Run.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        CloseCommand.NotifyCanExecuteChanged();
    }

    private async Task StartAsync(RepairTool tool)
    {
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"{tool.Title}?",
            Content = tool.Description + $"\n\nTakes {tool.Duration}." + (tool.Warning is { } w ? "\n\n" + w : ""),
            PrimaryButtonText = "Run",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        _lines.Clear();
        Output = "";
        ProgressText = "";
        ShowOutcome = false;
        RunningTitle = tool.Title;
        ShowPanel = true;
        IsRunning = true;
        _cts = new CancellationTokenSource();
        var dispatcher = Application.Current.Dispatcher;
        try
        {
            var outcome = await Task.Run(() => RepairRunner.RunAsync(tool,
                line => dispatcher.InvokeAsync(() => AddLine(line)),
                progress => dispatcher.InvokeAsync(() => ProgressText = progress),
                _cts.Token));
            OutcomeSeverity = outcome.Severity switch
            {
                RepairSeverity.Ok or RepairSeverity.Fixed => InfoBarSeverity.Success,
                RepairSeverity.Warning or RepairSeverity.Cancelled => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Error,
            };
            OutcomeTitle = outcome.Title;
            OutcomeText = outcome.Text;
            ShowOutcome = true;
        }
        finally
        {
            ProgressText = "";
            IsRunning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private void AddLine(string line)
    {
        _lines.Add(line);
        if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        Output = string.Join(Environment.NewLine, _lines);
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Stop() => _cts?.Cancel();

    [RelayCommand]
    private void CopyOutput()
    {
        var sb = new StringBuilder().AppendLine(RunningTitle).AppendLine(Output);
        if (ShowOutcome) sb.AppendLine().AppendLine(OutcomeTitle).AppendLine(OutcomeText);
        Clipboard.SetText(sb.ToString());
    }

    private bool CanClose() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => ShowPanel = false;
}
