using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse;

namespace PcWorkbench.App.Mouse;

/// <summary>Backs the Settings tab. Nothing changes on the system until <see cref="Apply"/>.</summary>
public sealed class MouseSettingsViewModel : INotifyPropertyChanged
{
    private readonly IMouseSettingsProvider _provider;

    private int _pointerSpeed;
    private bool _enhancePointerPrecision;
    private int _scrollLines = 3;
    private bool _scrollOneScreen;
    private bool _swapButtons;
    private int _doubleClickTimeMs;
    private string _status = "";

    public MouseSettingsViewModel(IMouseSettingsProvider provider)
    {
        _provider = provider;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public int PointerSpeed { get => _pointerSpeed; set => Set(ref _pointerSpeed, value); }
    public bool EnhancePointerPrecision { get => _enhancePointerPrecision; set => Set(ref _enhancePointerPrecision, value); }
    public int ScrollLines { get => _scrollLines; set => Set(ref _scrollLines, value); }
    public bool ScrollOneScreen { get => _scrollOneScreen; set => Set(ref _scrollOneScreen, value); }
    public bool SwapButtons { get => _swapButtons; set => Set(ref _swapButtons, value); }
    public int DoubleClickTimeMs { get => _doubleClickTimeMs; set => Set(ref _doubleClickTimeMs, value); }
    public string Status { get => _status; set => Set(ref _status, value); }

    /// <summary>Loads the current system settings into the editor.</summary>
    public void LoadFromSystem()
    {
        Show(_provider.Read());
        Status = "Loaded current Windows settings.";
    }

    public void Apply()
    {
        _provider.Apply(Current());
        Status = "Applied.";
    }

    private MouseSettings Current() => new()
    {
        PointerSpeed = PointerSpeed,
        EnhancePointerPrecision = EnhancePointerPrecision,
        ScrollLines = ScrollOneScreen ? MouseSettings.ScrollOneScreen : ScrollLines,
        SwapButtons = SwapButtons,
        DoubleClickTimeMs = DoubleClickTimeMs,
    };

    private void Show(MouseSettings s)
    {
        PointerSpeed = s.PointerSpeed;
        EnhancePointerPrecision = s.EnhancePointerPrecision;
        ScrollOneScreen = s.ScrollLines == MouseSettings.ScrollOneScreen;
        if (!ScrollOneScreen)
            ScrollLines = s.ScrollLines;
        SwapButtons = s.SwapButtons;
        DoubleClickTimeMs = s.DoubleClickTimeMs;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
