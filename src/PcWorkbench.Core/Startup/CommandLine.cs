namespace PcWorkbench.Core.Startup;

public static class CommandLine
{
    private static readonly string[] ExecutableExtensions = [".exe", ".com", ".bat", ".cmd", ".lnk", ".vbs", ".ps1", ".dll"];

    /// <summary>
    /// Finds the program in a startup command: handles quotes, %ENV% variables, and unquoted paths with spaces
    /// (e.g. C:\Program Files\App\app.exe --minimized). Returns null if no existing file is found.
    /// </summary>
    public static string? ExtractExecutable(string? command, Func<string, bool>? fileExists = null,
        IReadOnlyList<string>? searchDirs = null)
    {
        var exists = fileExists ?? File.Exists;
        var dirs = searchDirs ?? DefaultSearchDirs.Value;
        // Bare names like "rundll32.exe" are looked up the way Windows does: System32, Windows, then PATH.
        fileExists = path => exists(path) || (!Path.IsPathRooted(path) && dirs.Any(d => exists(Path.Combine(d, path))));
        if (string.IsNullOrWhiteSpace(command)) return null;
        string cmd = Environment.ExpandEnvironmentVariables(command.Trim());

        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            string quoted = end > 1 ? cmd[1..end] : cmd.Trim('"');
            string? found = fileExists(quoted) ? quoted : WithExtension(quoted, fileExists);
            return found is null ? null : Resolve(found, exists, dirs);
        }

        // Grow the candidate one space-separated word at a time: "C:\Program", "C:\Program Files\App\app.exe", ...
        int index = 0;
        while (true)
        {
            int space = cmd.IndexOf(' ', index);
            string candidate = space < 0 ? cmd : cmd[..space];
            if (fileExists(candidate)) return Resolve(candidate, exists, dirs);
            if (WithExtension(candidate, fileExists) is { } withExt) return Resolve(withExt, exists, dirs);
            if (space < 0) return null;
            index = space + 1;
        }
    }

    private static readonly Lazy<IReadOnlyList<string>> DefaultSearchDirs = new(() =>
        new[] { Environment.SystemDirectory, Environment.GetFolderPath(Environment.SpecialFolder.Windows) }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(d => d.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList());

    private static string Resolve(string path, Func<string, bool> exists, IReadOnlyList<string> dirs)
    {
        if (Path.IsPathRooted(path) || exists(path)) return path;
        return dirs.Select(d => Path.Combine(d, path)).FirstOrDefault(exists) ?? path;
    }

    private static string? WithExtension(string path, Func<string, bool> fileExists)
    {
        if (Path.HasExtension(path) && ExecutableExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            return null;
        foreach (string ext in ExecutableExtensions)
            if (fileExists(path + ext)) return path + ext;
        return null;
    }
}
