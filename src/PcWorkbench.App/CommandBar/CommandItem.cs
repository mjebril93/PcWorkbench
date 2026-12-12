using CommunityToolkit.Mvvm.ComponentModel;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.CommandBar;

/// <summary>What happened after a command ran: a line for the bar's status area, and whether to close the bar.</summary>
public sealed record CommandResult(string? Message, bool Close)
{
    public static readonly CommandResult Done = new(null, true);
    public static CommandResult Say(string message) => new(message, false);
}

public partial class CommandItem : ObservableObject
{
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public SymbolRegular Icon { get; init; } = SymbolRegular.ChevronRight24;
    /// <summary>Short tag on the right: Page, App, Info, Action…</summary>
    public string? Kind { get; init; }
    public int Score { get; set; }
    /// <summary>When set, the first Enter only arms the item and shows this text; a second Enter runs it.</summary>
    public string? ConfirmText { get; init; }
    public required Func<Task<CommandResult>> Run { get; init; }
    /// <summary>Show the subtitle on up to three lines (web answers) instead of one.</summary>
    public bool Wrap { get; init; }
    /// <summary>Show the subtitle on up to eight lines (Ask your PC answers).</summary>
    public bool Tall { get; init; }

    [ObservableProperty] private bool _armed;

    public string? ShownSubtitle => Armed ? ConfirmText : Subtitle;
    partial void OnArmedChanged(bool value) => OnPropertyChanged(nameof(ShownSubtitle));
}
