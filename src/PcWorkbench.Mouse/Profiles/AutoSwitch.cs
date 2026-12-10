namespace PcWorkbench.Mouse.Profiles;

/// <summary>Decides which profile to use when the app in front changes, and which profile comes next.</summary>
public static class AutoSwitch
{
    /// <summary>"Chrome.exe " becomes "Chrome".</summary>
    public static string NormalizeApp(string app)
    {
        app = app.Trim();
        return app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
    }

    /// <summary>
    /// Returns the profile to apply now that <paramref name="processName"/> is in front, or null to change
    /// nothing: switching is off, no rule or default applies, the profile no longer exists, or it's already active.
    /// </summary>
    public static string? Decide(string processName, AppSettings settings, IReadOnlyList<string> profiles)
    {
        if (!settings.AutoSwitch)
            return null;

        var app = NormalizeApp(processName);
        var rule = settings.AppRules.FirstOrDefault(r => string.Equals(NormalizeApp(r.App), app, StringComparison.OrdinalIgnoreCase));
        var wanted = rule?.Profile ?? settings.DefaultProfile;
        if (string.IsNullOrWhiteSpace(wanted))
            return null;

        var target = profiles.FirstOrDefault(p => string.Equals(p, wanted.Trim(), StringComparison.OrdinalIgnoreCase));
        if (target is null || string.Equals(target, settings.ActiveProfile, StringComparison.OrdinalIgnoreCase))
            return null;
        return target;
    }

    /// <summary>The profile after <paramref name="active"/>, wrapping around; the first if none is active.</summary>
    public static string? Next(IReadOnlyList<string> profiles, string? active)
    {
        if (profiles.Count == 0)
            return null;
        var index = -1;
        for (var i = 0; i < profiles.Count; i++)
        {
            if (string.Equals(profiles[i], active, StringComparison.OrdinalIgnoreCase))
                index = i;
        }
        return profiles[(index + 1) % profiles.Count];
    }

    /// <summary>Returns the problems with the switching settings; empty when valid.</summary>
    public static IReadOnlyList<string> Validate(AppSettings settings, IReadOnlyList<string> profiles)
    {
        var errors = new List<string>();
        bool Exists(string name) => profiles.Any(p => string.Equals(p, name.Trim(), StringComparison.OrdinalIgnoreCase));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in settings.AppRules)
        {
            var app = NormalizeApp(rule.App);
            if (app.Length == 0)
                errors.Add("A rule has no app name.");
            else if (!seen.Add(app))
                errors.Add($"'{app}' has more than one rule.");
            if (!Exists(rule.Profile))
                errors.Add($"'{app}': there is no profile called '{rule.Profile}'.");
        }
        if (!string.IsNullOrWhiteSpace(settings.DefaultProfile) && !Exists(settings.DefaultProfile))
            errors.Add($"Default: there is no profile called '{settings.DefaultProfile}'.");
        if (settings.CycleHotkey.Trim().Length > 0 && !Input.Hotkey.TryParse(settings.CycleHotkey, out _, out var hotkeyError))
            errors.Add($"Hotkey: {hotkeyError}");
        return errors;
    }
}
