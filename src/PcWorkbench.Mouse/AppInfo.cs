namespace PcWorkbench.Mouse;

/// <summary>Basic facts about the app, shared by the UI and tests.</summary>
public static class AppInfo
{
    public const string Name = "MouseMaster";

    /// <summary>
    /// Folder for all mouse data: %AppData%\MouseMaster, kept from the standalone MouseMaster app so existing
    /// profiles, macros and mappings carry over. Test copies of PcWorkbench (PCWORKBENCH_SETTINGS_DIR) use a
    /// "mouse" folder there instead. Nothing is stored anywhere else.
    /// </summary>
    public static string DataDirectory { get; } =
        Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } test
            ? Path.Combine(test, "mouse")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name);
}
