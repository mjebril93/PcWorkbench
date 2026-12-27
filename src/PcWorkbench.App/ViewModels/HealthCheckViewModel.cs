using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Health;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed record HealthItem(HealthFinding Finding)
{
    public HealthLevel Level => Finding.Level;
    public string Text => Finding.Text;
    public string? Advice => Finding.Advice;
    public bool HasPage => Finding.Page is not null;
    public string? Hint => HasPage ? "Open the page that helps with this" : null;
    public SymbolRegular Icon => Level switch
    {
        HealthLevel.Act => SymbolRegular.ErrorCircle24,
        HealthLevel.Look => SymbolRegular.Warning24,
        HealthLevel.Good => SymbolRegular.CheckmarkCircle24,
        _ => SymbolRegular.QuestionCircle24,
    };
}

/// <summary>The health check card on the Dashboard: one button, then one list with the most important first.</summary>
public partial class HealthCheckViewModel(HealthCheckService service) : ObservableObject
{
    private HealthReport? _report;
    private bool _showGood;

    public ObservableCollection<HealthItem> Findings { get; } = [];

    [ObservableProperty] private string _label = "HEALTH CHECK";
    [ObservableProperty] private string _headline = "Check everything at once. It only looks; nothing is changed.";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _hasFindings;
    [ObservableProperty] private bool _hasGood;
    [ObservableProperty] private string _goodText = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CheckCommand))] private bool _isChecking;

    private bool CanCheck => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        IsChecking = true;
        Progress = 0;
        _report = null;
        _showGood = false;
        Show();
        Label = "HEALTH CHECK";
        Headline = "Checking your PC…";
        try
        {
            var progress = new Progress<(int Done, int Total, string Waiting)>(p =>
            {
                if (!IsChecking) return;
                Progress = (double)p.Done / p.Total;
                if (p.Waiting.Length > 0) Headline = $"Checking your PC… ({p.Waiting})";
            });
            _report = await service.RunAsync(progress);
        }
        finally { IsChecking = false; }
        Label = $"HEALTH CHECK  ·  {_report.When:HH:mm}";
        Headline = _report.Headline;
        Show();
    }

    private void Show()
    {
        Findings.Clear();
        var all = _report?.Findings ?? [];
        foreach (var f in all.Where(f => _showGood || f.Level != HealthLevel.Good)) Findings.Add(new HealthItem(f));
        int good = all.Count(f => f.Level == HealthLevel.Good);
        HasFindings = Findings.Count > 0;
        HasGood = good > 0;
        GoodText = _showGood ? "Hide what's fine" : $"Show what's fine ({good})";
    }

    [RelayCommand]
    private void ToggleGood()
    {
        _showGood = !_showGood;
        Show();
    }

    [RelayCommand]
    private static void Open(HealthItem? item)
    {
        if (item?.Finding.Page is { } page && Views.MainWindow.PageType(page) is { } type) ((App)Application.Current).ShowMainWindow(type);
    }
}
