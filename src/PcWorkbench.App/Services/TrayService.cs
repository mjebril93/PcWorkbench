using System.Drawing;
using Forms = System.Windows.Forms;

namespace PcWorkbench.App.Services;

/// <summary>Owns the notification-area icon: live temperature, right-click menu and notifications.</summary>
public sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private Icon? _current;
    private string _lastKey = "";
    private Action? _balloonClick;

    // Set PCWORKBENCH_SILENT_NOTIFICATIONS=1 to record alerts without showing pop-ups (used while testing).
    private static readonly bool Silent = Environment.GetEnvironmentVariable("PCWORKBENCH_SILENT_NOTIFICATIONS") == "1";

    public event EventHandler? OpenRequested;
    public event EventHandler? OpenMonitorRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? CommandBarRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler<bool>? PauseToggled;

    private readonly Forms.ToolStripMenuItem _commandBarItem;
    private readonly int _mouseInsertAt;

    /// <summary>Shows the current shortcut next to the menu entry.</summary>
    public void SetCommandBarHotkey(string? hotkey) => _commandBarItem.ShortcutKeyDisplayString = hotkey ?? "";

    public TrayService()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open PcWorkbench", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty)).Font =
            new Font(menu.Font, System.Drawing.FontStyle.Bold);
        _commandBarItem = new Forms.ToolStripMenuItem("Command bar", null, (_, _) => CommandBarRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(_commandBarItem);
        menu.Items.Add("Hardware monitor", null, (_, _) => OpenMonitorRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add("Alert settings", null, (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
        menu.Items.Add(new Forms.ToolStripSeparator());
        _pauseItem = new Forms.ToolStripMenuItem("Pause alerts for 1 hour") { CheckOnClick = true };
        _pauseItem.CheckedChanged += (_, _) => PauseToggled?.Invoke(this, _pauseItem.Checked);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        _mouseInsertAt = menu.Items.Count;
        menu.Items.Add("Exit", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _icon = new Forms.NotifyIcon { Text = "PcWorkbench", ContextMenuStrip = menu, Visible = true };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty); };
        _icon.BalloonTipClicked += (_, _) => _balloonClick?.Invoke();
        SetIcon("PW", TempLevel.Unknown);
    }

    /// <summary>Adds "Mouse profile" (switch with one click) and "Button remapping" to the menu, filled in each time it opens.</summary>
    public void SetMouseMenu(Func<IReadOnlyList<string>> profiles, Func<string?> activeProfile, Action<string> applyProfile,
        Func<bool> remappingEnabled, Action<bool> setRemapping)
    {
        var menu = _icon.ContextMenuStrip!;
        var profileMenu = new Forms.ToolStripMenuItem("Mouse profile");
        var remapItem = new Forms.ToolStripMenuItem("Mouse button remapping");
        remapItem.Click += (_, _) => setRemapping(!remappingEnabled());
        menu.Items.Insert(_mouseInsertAt, profileMenu);
        menu.Items.Insert(_mouseInsertAt + 1, remapItem);
        menu.Items.Insert(_mouseInsertAt + 2, new Forms.ToolStripSeparator());
        menu.Opening += (_, _) =>
        {
            profileMenu.DropDownItems.Clear();
            var names = profiles();
            string? active = activeProfile();
            foreach (var name in names)
                profileMenu.DropDownItems.Add(new Forms.ToolStripMenuItem(name, null, (_, _) => applyProfile(name))
                    { Checked = string.Equals(name, active, StringComparison.OrdinalIgnoreCase) });
            if (names.Count == 0) profileMenu.DropDownItems.Add(new Forms.ToolStripMenuItem("No profiles saved yet") { Enabled = false });
            remapItem.Checked = remappingEnabled();
        };
    }

    public bool IsPaused
    {
        get => _pauseItem.Checked;
        set => _pauseItem.Checked = value;
    }

    /// <summary>Updates icon (only when what it shows changes) and tooltip (max 127 chars).</summary>
    public void Update(string iconText, TempLevel level, string tooltip)
    {
        string key = iconText + "|" + level;
        if (key != _lastKey) SetIcon(iconText, level);
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip;
    }

    public void Notify(string title, string text, bool warning, Action? onClick = null)
    {
        if (Silent)
        {
            // Test copies: write down what would have been shown.
            if (Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir)
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "notifications.log"), $"{title} | {text.ReplaceLineEndings(" / ")}{Environment.NewLine}"); }
                catch (System.IO.IOException) { }
            return;
        }
        _balloonClick = onClick;
        _icon.ShowBalloonTip(8000, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private void SetIcon(string text, TempLevel level)
    {
        _lastKey = text + "|" + level;
        var old = _current;
        _current = TrayIconRenderer.Render(text, level);
        _icon.Icon = _current;
        old?.Dispose();
    }

    public void Dispose()
    {
        _icon.Visible = false; // removes it from the tray immediately instead of leaving a ghost icon
        _icon.Dispose();
        _current?.Dispose();
    }
}
