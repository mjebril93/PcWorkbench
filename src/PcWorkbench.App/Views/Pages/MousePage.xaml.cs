using System.Windows;
using System.Windows.Controls;
using PcWorkbench.App.Mouse;

namespace PcWorkbench.App.Views.Pages;

/// <summary>MouseMaster's tabs inside PcWorkbench. All logic lives in <see cref="MouseService"/>.</summary>
public partial class MousePage : Page
{
    private readonly MouseService _mouse;

    public MousePage(MouseService mouse)
    {
        _mouse = mouse;
        InitializeComponent();
        SettingsPanel.DataContext = mouse.Settings;
        ButtonsPanel.DataContext = mouse.Buttons;
        ProfilesPanel.DataContext = mouse.Profiles;
        MacrosPanel.DataContext = mouse.Macros;
        DevicesPanel.DataContext = mouse.Devices;
        Loaded += (_, _) =>
        {
            StandaloneBar.IsOpen = mouse.StandaloneRunning;
            mouse.RevertSettings(); // show the current Windows values (they may have changed in Control Panel)
        };
    }

    /// <summary>Opens a tab by its position: 0 pointer, 1 buttons, 2 profiles, 3 macros, 4 devices.</summary>
    public void ShowTab(int index) => Tabs.SelectedIndex = index;

    private void Apply_Click(object sender, RoutedEventArgs e) => _mouse.ApplySettings();
    private void Revert_Click(object sender, RoutedEventArgs e) => _mouse.RevertSettings();
    private void SaveMappings_Click(object sender, RoutedEventArgs e) => _mouse.SaveMappings();
    private void RevertMappings_Click(object sender, RoutedEventArgs e) => _mouse.RevertMappings();
    private void ApplyProfile_Click(object sender, RoutedEventArgs e) => _mouse.ApplyProfile();
    private void SaveProfile_Click(object sender, RoutedEventArgs e) => _mouse.SaveProfile();
    private void DeleteProfile_Click(object sender, RoutedEventArgs e) => _mouse.DeleteProfile();
    private void AddRule_Click(object sender, RoutedEventArgs e) => _mouse.Profiles.AddRule();

    private void RemoveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppRuleRow row })
            _mouse.Profiles.RemoveRule(row);
    }

    private void SaveAutoSwitch_Click(object sender, RoutedEventArgs e) => _mouse.SaveAutoSwitch();
    private void RevertAutoSwitch_Click(object sender, RoutedEventArgs e) => _mouse.RevertAutoSwitch();
    private void LoadMacro_Click(object sender, RoutedEventArgs e) => _mouse.LoadMacro();
    private void SaveMacro_Click(object sender, RoutedEventArgs e) => _mouse.SaveMacro();
    private void DeleteMacro_Click(object sender, RoutedEventArgs e) => _mouse.DeleteMacro();

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_mouse.ToggleRecording())
            ScriptBox.Focus(); // read-only while recording, so typed keys don't land anywhere
    }

    private void ScanDevices_Click(object sender, RoutedEventArgs e) => _mouse.ScanDevices();
    private void CopyDevices_Click(object sender, RoutedEventArgs e) => _mouse.CopyDevices();
}
