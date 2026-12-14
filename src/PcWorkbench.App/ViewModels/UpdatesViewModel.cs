using System.ComponentModel;
using System.IO;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Install;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Common;

namespace PcWorkbench.App.ViewModels;

/// <summary>The "Updates" card in Settings.</summary>
public partial class UpdatesViewModel : ObservableObject
{
    private readonly UpdateService _updates;
    private readonly ISettingsStore _settings;
    private CancellationTokenSource? _download;
    private bool _loading;

    public UpdatesViewModel(UpdateService updates, ISettingsStore settings)
    {
        _updates = updates;
        _settings = settings;
        _loading = true;
        CheckDaily = settings.Current.UpdateCheckEnabled;
        _loading = false;
        _updates.PropertyChanged += OnServiceChanged;
        Refresh();
    }

    [ObservableProperty] private bool _checkDaily;
    [ObservableProperty] private string _headline = "";
    [ObservableProperty] private string _detail = "";
    [ObservableProperty] private string? _notes;
    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string? _error;

    public bool CanUpdateHere { get; } = UpdateService.CanUpdateHere;
    public bool ShowUpdateButton => IsAvailable && CanUpdateHere && !IsDownloading;
    public bool ShowGitHubButton => IsAvailable && !CanUpdateHere;
    public bool ShowSkipButton => IsAvailable && !IsDownloading && _updates.Newer is { } r && !_updates.IsSkipped(r);
    public bool IsChecking => _updates.Checking;

    partial void OnIsAvailableChanged(bool value) => RaiseButtons();
    partial void OnIsDownloadingChanged(bool value) => RaiseButtons();

    private void RaiseButtons()
    {
        OnPropertyChanged(nameof(ShowUpdateButton));
        OnPropertyChanged(nameof(ShowGitHubButton));
        OnPropertyChanged(nameof(ShowSkipButton));
    }

    partial void OnCheckDailyChanged(bool value)
    {
        if (!_loading) _settings.Update(s => s.UpdateCheckEnabled = value);
        Refresh();
    }

    private void OnServiceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UpdateService.Checking)) OnPropertyChanged(nameof(IsChecking));
        Refresh();
    }

    private void Refresh()
    {
        string version = InstallViewModel.Version;
        var r = _updates.Newer;
        IsAvailable = r is not null;
        if (r is not null)
        {
            Headline = $"PcWorkbench {r.Version.ToString(3)} is available";
            Detail = $"You have {version}." + (r.Published > DateTime.MinValue ? $" Released {r.Published:d MMMM yyyy}." : "") +
                     (r.ExeBytes > 0 ? $" Download {ByteSize.Format(r.ExeBytes)}." : "") +
                     (_updates.IsSkipped(r) ? " You chose to skip this version." : "") +
                     (CanUpdateHere ? "" : " This copy can't update itself (it isn't a released PcWorkbench.exe), so get it from GitHub.");
            Notes = ReleaseFeed.PlainNotes(r.Notes) is { Length: > 0 } n ? n : null;
        }
        else
        {
            Headline = "Updates";
            Detail = _updates.LastChecked is { } at
                ? $"You have the latest version ({version}). Checked {When(at)}."
                : CheckDaily ? $"You have {version}. PcWorkbench checks GitHub once a day." : $"You have {version}.";
            Notes = null;
        }
        Error = _updates.LastError;
        RaiseButtons();
    }

    private static string When(DateTime at) =>
        at.Date == DateTime.Today ? $"today at {at:HH:mm}" : at.Date == DateTime.Today.AddDays(-1) ? $"yesterday at {at:HH:mm}" : at.ToString("d MMMM 'at' HH:mm");

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        string message = await _updates.CheckAsync(notify: false);
        Refresh();
        if (!IsAvailable && Error is null) Detail = message + (_updates.LastChecked is { } at ? $" Checked {When(at)}." : "");
    }

    [RelayCommand]
    private void Skip()
    {
        if (_updates.Newer is { } r) _updates.Skip(r);
        Refresh();
    }

    [RelayCommand]
    private void OpenReleasePage() => UpdateService.OpenPage(_updates.Newer?.PageUrl ?? ReleaseFeed.ReleasesPage);

    [RelayCommand]
    private async Task UpdateNowAsync()
    {
        if (_updates.Newer is not { } r || IsDownloading) return;
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Update to PcWorkbench {r.Version.ToString(3)}?",
            Content = $"PcWorkbench downloads the new version from GitHub ({ByteSize.Format(r.ExeBytes)}) and checks its fingerprint. " +
                      "Then it closes and opens the new version. Your settings, history and backups stay as they are.",
            PrimaryButtonText = "Update now",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        Error = null;
        IsDownloading = true;
        Progress = 0;
        _download = new CancellationTokenSource();
        try
        {
            var progress = new Progress<(long Done, long Total)>(p => Progress = p.Total > 0 ? 100.0 * p.Done / p.Total : 0);
            string file = await _updates.DownloadAsync(r, progress, _download.Token);
            Detail = "Downloaded and checked. Restarting PcWorkbench…";
            await Task.Delay(400);
            _updates.InstallAndRestart(file);
        }
        catch (OperationCanceledException)
        {
            Detail = "Update cancelled. Nothing was changed.";
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Error = e is InvalidDataException ? e.Message
                : e is HttpRequestException ? "The download didn't finish (check the internet connection). Nothing was changed."
                : "Couldn't put the new version in place: " + e.Message + " Nothing was changed.";
        }
        finally
        {
            IsDownloading = false;
            _download?.Dispose();
            _download = null;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _download?.Cancel();
}
