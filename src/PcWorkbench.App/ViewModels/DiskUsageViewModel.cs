using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.DiskUsage;

namespace PcWorkbench.App.ViewModels;

/// <summary>A row in the folder tree. Children are created only when the tree asks for them.</summary>
public sealed class FolderItem
{
    private const int MaxChildren = 300;
    private readonly FolderNode? _node;
    private IReadOnlyList<FolderItem>? _children;

    public FolderItem(FolderNode node, long parentSize)
    {
        _node = node;
        Name = node.Name;
        Path = node.Path;
        SizeBytes = node.Size;
        Percent = parentSize > 0 ? node.Size * 100.0 / parentSize : 100;
        Detail = $"{node.FileCount:N0} files" + (node.Inaccessible > 0 ? $" · {node.Inaccessible} folders not readable" : "");
    }

    private FolderItem(string name, string path, long size, long parentSize, string detail)
    {
        Name = name;
        Path = path;
        SizeBytes = size;
        Percent = parentSize > 0 ? size * 100.0 / parentSize : 100;
        Detail = detail;
    }

    public string Name { get; }
    public string Path { get; }
    public long SizeBytes { get; }
    public string Size => ByteSize.Format(SizeBytes);
    public double Percent { get; }
    public string PercentText => $"{Percent:0.#}%";
    public string Detail { get; }
    public bool IsFilesRow => _node is null;

    public IReadOnlyList<FolderItem> Children => _children ??= BuildChildren();

    private IReadOnlyList<FolderItem> BuildChildren()
    {
        if (_node is null || _node.Children.Count == 0) return [];
        var list = _node.Children.Take(MaxChildren).Select(c => new FolderItem(c, _node.Size)).ToList();
        if (_node.OwnFilesSize > 0)
        {
            list.Add(new FolderItem("(files directly in this folder)", _node.Path, _node.OwnFilesSize, _node.Size, ""));
            list.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
        }
        return list;
    }
}

public sealed record LargeFileItem(string Path, string Name, string Folder, string Size, string Modified);

public sealed record GrownItem(string Path, string Name, string Folder, string Added);

public partial class DiskUsageViewModel : ObservableObject
{
    private readonly IFolderScanner _scanner;
    private CancellationTokenSource? _cts;

    public ObservableCollection<string> Locations { get; } = [];
    public ObservableCollection<FolderItem> Tree { get; } = [];
    public ObservableCollection<LargeFileItem> LargestFiles { get; } = [];
    public ObservableCollection<GrownItem> Grown { get; } = [];
    [ObservableProperty] private bool _hasGrown;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand))]
    private string? _selectedLocation;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CancelCommand))]
    private bool _isScanning;

    [ObservableProperty] private string _status = "Pick a drive or folder and press Scan to see what takes up the space.";
    [ObservableProperty] private bool _hasResult;

    public DiskUsageViewModel(IFolderScanner scanner)
    {
        _scanner = scanner;
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) Locations.Add(d.RootDirectory.FullName); }
            catch (IOException) { }
        }
        SelectedLocation = Locations.FirstOrDefault();
    }

    [RelayCommand]
    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder to analyze" };
        if (dialog.ShowDialog() != true) return;
        if (!Locations.Contains(dialog.FolderName)) Locations.Add(dialog.FolderName);
        SelectedLocation = dialog.FolderName;
    }

    /// <summary>Used by "Analyze disk usage" in Explorer's right-click menu.</summary>
    public async Task ScanPathAsync(string path)
    {
        if (IsScanning || !Directory.Exists(path)) return;
        path = Path.GetFullPath(path);
        if (!Locations.Contains(path, StringComparer.OrdinalIgnoreCase)) Locations.Add(path);
        SelectedLocation = Locations.First(l => l.Equals(path, StringComparison.OrdinalIgnoreCase));
        await ScanAsync();
    }

    private bool CanScan() => !IsScanning && !string.IsNullOrEmpty(SelectedLocation);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task ScanAsync()
    {
        string root = SelectedLocation!;
        IsScanning = true;
        _cts = new CancellationTokenSource();
        Tree.Clear();
        LargestFiles.Clear();
        Grown.Clear();
        HasResult = false;
        Status = $"Scanning {root}…";
        var progress = new Progress<long>(n => Status = $"Scanning {root}… {n:N0} files so far");
        try
        {
            var result = await _scanner.ScanAsync(root, progress, _cts.Token);
            var top = new FolderItem(result.Root, 0);
            Tree.Add(top);
            foreach (var f in result.LargestFiles.Take(50))
                LargestFiles.Add(new LargeFileItem(f.Path, Path.GetFileName(f.Path), Path.GetDirectoryName(f.Path) ?? "",
                    ByteSize.Format(f.Size), f.Modified.ToString("d")));
            foreach (var g in RecentGrowth.Find(result.Root, max: 5))
                Grown.Add(new GrownItem(g.Path, g.Name, Path.GetDirectoryName(g.Path) ?? "", "+" + ByteSize.Format(g.Added)));
            HasGrown = Grown.Count > 0;
            HasResult = true;
            Status = $"{top.Size} in {result.Root.FileCount:N0} files · scanned in {result.Elapsed.TotalSeconds:0.0} s." +
                     (result.Root.Inaccessible > 0 ? $" {result.Root.Inaccessible:N0} folders couldn't be read (run as administrator to include them)." : "");
        }
        catch (OperationCanceledException)
        {
            Status = "Scan cancelled.";
        }
        finally
        {
            IsScanning = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    private bool CanCancel() => IsScanning;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private static void Reveal(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        string args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
    }
}
