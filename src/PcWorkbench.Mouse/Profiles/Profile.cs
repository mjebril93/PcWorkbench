using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Profiles;

/// <summary>
/// A saved setup: Windows mouse settings plus button mappings.
/// <see cref="Buttons"/> is null for profiles saved before Phase 3; applying those leaves mappings alone.
/// </summary>
public sealed record Profile(MouseSettings Settings, MappingSet? Buttons = null);
