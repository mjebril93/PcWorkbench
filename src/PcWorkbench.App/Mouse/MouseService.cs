using System.Windows;
using PcWorkbench.App.Services;
using PcWorkbench.Mouse;
using PcWorkbench.Mouse.Input;
using PcWorkbench.Mouse.Profiles;
using PcWorkbench.Mouse.Windows;

namespace PcWorkbench.App.Mouse;

/// <summary>
/// Everything MouseMaster's main window used to run: the low-level mouse hook that remaps buttons, macro playback,
/// per-app profile switching and the next-profile hotkey. Runs for as long as PcWorkbench does (also in the tray).
/// Input is handled in memory only; nothing is logged.
/// </summary>
public sealed class MouseService : IDisposable
{
    // The standalone MouseMaster app's single-instance mutex: if it's running, two hooks would remap every press twice.
    private const string StandaloneMutex = @"Local\MouseMaster.SingleInstance";

    private readonly RemapEngine _engine = new();
    private readonly MacroStore _macroStore = MacroStore.CreateDefault();
    private readonly WindowsInputSender _sender = new();
    private readonly TrayService _tray;
    private LowLevelMouseHook? _mouseHook;
    private LowLevelKeyboardHook? _keyboardHook;
    private ForegroundWatcher? _foregroundWatcher;
    private GlobalHotkey? _hotkey;
    private CancellationTokenSource? _macroCancel;
    private Task _macroRun = Task.CompletedTask;

    public MouseService(TrayService tray)
    {
        _tray = tray;
        var settingsProvider = new WindowsMouseSettingsProvider();
        var mappingStore = MappingStore.CreateDefault();
        var profileStore = ProfileStore.CreateDefault();
        Settings = new MouseSettingsViewModel(settingsProvider);
        Buttons = new ButtonsViewModel(mappingStore, _engine);
        Macros = new MacrosViewModel(_macroStore);
        Devices = new DevicesViewModel(new WindowsHidEnumerator());
        Profiles = new ProfilesViewModel(profileStore, new ProfileSwitcher(profileStore, settingsProvider, mappingStore, _engine),
            AppSettingsStore.CreateDefault());
    }

    public MouseSettingsViewModel Settings { get; }
    public ButtonsViewModel Buttons { get; }
    public ProfilesViewModel Profiles { get; }
    public MacrosViewModel Macros { get; }
    public DevicesViewModel Devices { get; }

    /// <summary>Set when the standalone MouseMaster app was running at start, so remapping stayed off here.</summary>
    public bool StandaloneRunning { get; private set; }

    /// <summary>Loads everything and installs the hooks. Call once, on the UI thread.</summary>
    public void Start()
    {
        Macros.MacrosChanged += () => Run(ReloadMacros, ShowMacrosError);
        Profiles.ProfileApplied += OnProfileApplied;
        Profiles.AutoSwitchSaved += () => Run(RegisterHotkey, ShowProfilesError);

        Run(Settings.LoadFromSystem, ShowSettingsError);
        Run(Macros.Refresh, ShowMacrosError);
        Run(ReloadMacros, ShowMacrosError);
        Run(Buttons.Load, ShowButtonsError);
        Run(Profiles.Refresh, ShowProfilesError);

        StandaloneRunning = IsStandaloneRunning();
        bool hooksAllowed = !StandaloneRunning && Environment.GetEnvironmentVariable("PCWORKBENCH_NO_MOUSE_HOOK") != "1";
        if (StandaloneRunning)
            Buttons.Status = "MouseMaster is running on its own, so remapping, macros and per-app profiles stay with it. Close MouseMaster and restart PcWorkbench to run them here.";
        if (hooksAllowed)
        {
            Run(() => _mouseHook = new LowLevelMouseHook(OnMouseButton), ShowButtonsError);
            Run(() => _foregroundWatcher = new ForegroundWatcher(OnForegroundApp), ShowProfilesError);
            Run(() => _hotkey = new GlobalHotkey(CycleProfile), ShowProfilesError);
            Run(RegisterHotkey, ShowProfilesError);
        }

        _tray.SetMouseMenu(
            profiles: () => Profiles.Names.ToList(),
            activeProfile: () => Profiles.ActiveProfile,
            applyProfile: name => Run(() => Profiles.Apply(name), ShowTrayError),
            remappingEnabled: () => Buttons.Enabled,
            setRemapping: enabled => Run(() => SetRemapping(enabled), ShowTrayError));
    }

    private static bool IsStandaloneRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(StandaloneMutex, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true; // exists, but we may not open it
        }
    }

    // ---- page actions (the page's buttons call these)

    public void ApplySettings() => Run(Settings.Apply, ShowSettingsError);
    public void RevertSettings() => Run(Settings.LoadFromSystem, ShowSettingsError);

    public void SaveMappings()
    {
        _macroCancel?.Cancel();
        Run(Buttons.Save, ShowButtonsError);
    }

    public void RevertMappings() => Run(Buttons.Load, ShowButtonsError);
    public void ApplyProfile() => Run(Profiles.Apply, ShowProfilesError);
    public void ApplyProfile(string name) => Run(() => Profiles.Apply(name), ShowProfilesError);
    public void SaveProfile() => Run(Profiles.SaveCurrent, ShowProfilesError);
    public void DeleteProfile() => Run(Profiles.Delete, ShowProfilesError);
    public void SaveAutoSwitch() => Run(Profiles.SaveAutoSwitch, ShowProfilesError);
    public void RevertAutoSwitch() => Run(Profiles.LoadAutoSwitch, ShowProfilesError);
    public void LoadMacro() => Run(Macros.Load, ShowMacrosError);
    public void SaveMacro() => Run(Macros.Save, ShowMacrosError);
    public void DeleteMacro() => Run(Macros.Delete, ShowMacrosError);
    public void ScanDevices() => Run(Devices.Scan, ShowDevicesError);

    public void CopyDevices() => Run(() =>
    {
        Clipboard.SetText(Devices.Report);
        Devices.Status = "Copied.";
    }, ShowDevicesError);

    /// <summary>Starts or stops macro recording. Returns true while recording.</summary>
    public bool ToggleRecording()
    {
        if (Macros.IsRecording)
        {
            _keyboardHook?.Dispose();
            _keyboardHook = null;
            Run(Macros.StopRecording, ShowMacrosError);
            return false;
        }
        Run(() =>
        {
            _keyboardHook = new LowLevelKeyboardHook(Macros.OnKey);
            Macros.StartRecording();
        }, ShowMacrosError);
        return Macros.IsRecording;
    }

    public void SetRemapping(bool enabled)
    {
        _macroCancel?.Cancel();
        Buttons.SetEnabled(enabled);
    }

    // ---- hook callbacks

    // Called by the hook on the UI thread. Must return quickly, so input is sent afterwards.
    private bool OnMouseButton(MouseButton button, bool isDown)
    {
        var result = _engine.Handle(button, isDown);
        if (result.Steps.Any(s => s.Kind == StepKind.Delay))
            Application.Current.Dispatcher.InvokeAsync(() => StartMacro(result.Steps));
        else if (result.Steps.Count > 0)
            Application.Current.Dispatcher.InvokeAsync(() => Run(() => _sender.Send(result.Steps), ShowButtonsError));
        return result.Suppress;
    }

    // One macro plays at a time; pressing the button again while it plays does nothing.
    private void StartMacro(IReadOnlyList<OutputStep> steps)
    {
        if (!_macroRun.IsCompleted) return;
        _macroCancel = new CancellationTokenSource();
        _macroRun = PlayMacroAsync(steps, _macroCancel.Token);
    }

    private async Task PlayMacroAsync(IReadOnlyList<OutputStep> steps, CancellationToken token)
    {
        try
        {
            await StepRunner.RunAsync(steps, _sender, token);
        }
        catch (OperationCanceledException)
        {
            // Stopped by a mapping or profile change, or exiting; StepRunner already released held keys.
        }
        catch (Exception ex)
        {
            ShowButtonsError(ex);
        }
    }

    private void OnProfileApplied()
    {
        _macroCancel?.Cancel();
        Run(Settings.LoadFromSystem, ShowSettingsError);
        Run(Buttons.Load, ShowButtonsError);
    }

    // Called on the UI thread whenever another app comes to the front.
    private void OnForegroundApp(string app)
    {
        Profiles.NoteForegroundApp(app);
        var target = AutoSwitch.Decide(app, Profiles.AppSettings, Profiles.Names);
        if (target is not null)
            Run(() => Profiles.Apply(target), ShowTrayError);
    }

    private void CycleProfile()
    {
        var next = AutoSwitch.Next(Profiles.Names, Profiles.ActiveProfile);
        if (next is null) return;
        Run(() =>
        {
            Profiles.Apply(next);
            _tray.Notify("Mouse profile", next, warning: false);
        }, ShowTrayError);
    }

    private void RegisterHotkey()
    {
        var text = Profiles.AppSettings.CycleHotkey;
        Hotkey? hotkey = null;
        if (text.Trim().Length > 0 && !Hotkey.TryParse(text, out hotkey, out var error))
            throw new FormatException(error);
        _hotkey?.Set(hotkey);
    }

    private void ReloadMacros()
    {
        var macros = _macroStore.LoadAll(out var errors);
        _engine.SetMacros(macros);
        if (errors.Count > 0)
            Macros.Status = string.Join(" ", errors);
    }

    private void ShowDevicesError(Exception ex) => Devices.Status = "Error: " + ex.Message;
    private void ShowSettingsError(Exception ex) => Settings.Status = "Error: " + ex.Message;
    private void ShowButtonsError(Exception ex) => Buttons.Status = "Error: " + ex.Message;
    private void ShowProfilesError(Exception ex) => Profiles.Status = "Error: " + ex.Message;
    private void ShowMacrosError(Exception ex) => Macros.Status = "Error: " + ex.Message;
    private void ShowTrayError(Exception ex) => _tray.Notify("Mouse", "Error: " + ex.Message, warning: true);

    // Shows failures (invalid input, Win32 errors) in a status line instead of crashing.
    private static void Run(Action action, Action<Exception> onError)
    {
        try { action(); }
        catch (Exception ex) { onError(ex); }
    }

    public void Dispose()
    {
        _mouseHook?.Dispose();
        _keyboardHook?.Dispose();
        _foregroundWatcher?.Dispose();
        _hotkey?.Dispose();
        _macroCancel?.Cancel();
    }
}
