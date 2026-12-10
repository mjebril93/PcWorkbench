namespace PcWorkbench.Mouse;

/// <summary>Reads and applies system mouse settings.</summary>
public interface IMouseSettingsProvider
{
    MouseSettings Read();

    /// <summary>Applies and persists the settings. Throws if they are invalid.</summary>
    void Apply(MouseSettings settings);
}
