namespace PcWorkbench.Mouse;

/// <summary>Rules for user-chosen names that become file names (profiles, macros).</summary>
public static class FileNames
{
    public const int MaxLength = 64;

    private static readonly char[] Forbidden = ['/', '\\', ':', '*', '?', '"', '<', '>', '|'];

    public static bool IsValid(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name == name.Trim()
        && name.Length <= MaxLength
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(Forbidden) < 0
        && name is not "." and not "..";
}
