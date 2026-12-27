# PcWorkbench: instructions for Claude

PcWorkbench is the owner's personal Windows PC maintenance and monitoring app (C# / WPF, .NET 10), used on their desktop PC and laptop and shared publicly at github.com/mjebril93/PcWorkbench. See README.md for the feature list and docs/IDEAS.md for planned features.

## How the owner likes to work

- **Explain in plain words.** The owner is not a developer. Report what changed in terms of what they'll see in the app, not class names. Keep replies short.
- **Build in slices.** Each feature works end to end (Core logic, tests, page, menu, command bar entry) before the next one starts. One commit per feature.
- **Ask before anything that changes their real PC.** Settings, registry, services, startup entries, tweaks, files, installs: prove these with tests on scratch data, and let the owner try the real action themselves. List what still needs checking by them (usually anything that needs admin).
- **Pushing is public.** Commit freely, but only `git push` or create releases when asked. Never commit personal data (the owner's file paths, IP addresses, PC name in text files).
- **Check ideas against docs/IDEAS.md** before suggesting new features, and add agreed ideas there. Things the owner declined: duplicate finder, scheduled auto-clean, mission modes, HUD overlay, MouseMaster RGB/DPI.

## Layout

```
src/PcWorkbench.App/     WPF app (WPF-UI Fluent controls, CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting DI)
  Views/Pages/           one page per feature: XPage.xaml + .xaml.cs
  ViewModels/            one view model per page
  Services/              tray, hotkeys, command bar, instance channel
  Mouse/                 Mouse page view models and the hook service
src/PcWorkbench.Core/    all Windows logic, no UI (one folder per feature)
src/PcWorkbench.Mouse/   remapping, macros, profiles (copied from the owner's MouseMaster repo)
tests/                   xUnit: PcWorkbench.Core.Tests, PcWorkbench.Mouse.Tests
docs/                    IDEAS.md, README screenshots
```

## Adding a page

1. Logic in `PcWorkbench.Core/<Feature>/`, with tests in `tests/PcWorkbench.Core.Tests/`.
2. View model in `ViewModels/`, page in `Views/Pages/`. Register both as singletons in `App.xaml.cs`.
3. Menu item in `Views/MainWindow.xaml` under the right group (CLEAN UP, CONTROL, HARDWARE), and a page name for `--page` in `MainWindow.PageType` (Views/MainWindow.xaml.cs).
4. A command bar entry, so the page and its main actions can be typed.
5. Page layout: title and main buttons in a top row **outside** the ScrollViewer (so they stay pinned), content in the ScrollViewer with a right margin of 14 so it clears the scrollbar.
6. Shared resources in `App.xaml`: styles `PageTitle`, `TextPrimary`, `TextSecondary`, `StatLabel`, `StatValue`; converters `BoolToVisible` (`ConverterParameter=invert`), `NullToCollapsed`, `NullToFalse`, `Not`.
7. Features that need admin show "Needs administrator" and stay greyed out when not elevated (`Elevation.IsElevated`), never crash.

## Safety rules in the code

- Deleting: only inside each feature's own allowed folders, re-check paths right before deleting, never follow junctions or symlinks, skip files in use.
- Every change that Windows allows to be undone is reversible from the app (startup, services, tweaks, registry fixes, context menu), with the original value saved first.
- Core Windows services and processes are protected and can't be stopped from the app.
- Destructive actions (delete, end, restart, shut down) always ask first.

## Build, test, publish

```powershell
dotnet build
dotnet test
dotnet publish src\PcWorkbench.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

- Version is in `src/PcWorkbench.App/PcWorkbench.App.csproj`.
- Publishing fails if a PcWorkbench is running from `publish\`: ask the owner to exit it from the tray. Never close their copy yourself.
- The owner's installed copy lives in `%LOCALAPPDATA%\Programs\PcWorkbench`. To update it: exit from the tray, run `publish\PcWorkbench.exe`, then Settings → **Update the installed copy** → **Switch now**.
- Releases, only when asked: set the version, commit and push `main`, then push a tag `vX.Y.Z`. GitHub Actions (`.github/workflows/build.yml`) tests, builds and makes a draft release; check that exe, then `gh release edit vX.Y.Z --draft=false --latest --notes-file <notes>`. Don't use `gh release create` (the tag run would clash with it). GitHub CLI is installed and signed in.

## Checking the UI without disturbing the owner

The owner is often using the PC while you work. When checking the app visually:

- Build a separate test copy into a scratch folder: `dotnet build src/PcWorkbench.App "-p:OutputPath=<scratch>\appbuild\"`. Only ever start, capture or close that copy, never the owner's running one.
- Launch it with these environment variables:
  - `PCWORKBENCH_SETTINGS_DIR=<scratch>\settings` (own settings; mouse data goes to `<dir>\mouse`)
  - `PCWORKBENCH_SILENT_NOTIFICATIONS=1` (no pop-ups)
  - `PCWORKBENCH_NO_ACTIVATE=1` (never takes focus)
  - `PCWORKBENCH_NO_MOUSE_HOOK=1` (doesn't touch the mouse)
  - `PCWORKBENCH_INSTANCE_SUFFIX=.claude-test` (doesn't hand off to, or get commands from, the owner's copy)
- Phone remote: `PCWORKBENCH_REMOTE_LOCALHOST=1` makes the test copy listen on localhost only (no admin, no firewall rule), so the phone page can be opened at `http://localhost:8765/` in a browser on this PC. Never press its sound or power buttons (they act on the real PC).
- To see a page full of crashes on a PC that has none, also set `PCWORKBENCH_CRASH_SAMPLES=<file.json>` (a list of crash records; the Crashes page, Dashboard and command bar show those instead).
- Bloatware: `PCWORKBENCH_BLOAT_SAMPLES=<file.json>` (a list of StorePackage records) shows made-up Store apps; removing them then only changes the list in memory. **Uninstall…** on classic programs is still real, never press it. Never press **Remove selected** or **Get it back** without this variable.
- Start-up time: `PCWORKBENCH_BOOT_SAMPLES=<file.json>` (a BootHistory: Boots and Slowdowns) shows sample starts instead of the PC's own; the real ones need administrator.
- Right-click menu: `PCWORKBENCH_MENU_SAMPLES=1` reads and changes entries (and the classic menu switch) only under `HKCU\Software\PcWorkbenchTests\Menu`; put made-up entries there first and delete the key afterwards. Never press a switch on that page, or any switch in Privacy & tweaks, without it, and never press **Restart Explorer**.
- Low space: `PCWORKBENCH_LOW_SPACE=<folder>` treats that folder as an almost full drive a few seconds after the start. With silent notifications, what would have been shown is written to `<settings>\notifications.log`.
- Backup: `PCWORKBENCH_BACKUP_FILE=<file>` makes **Save/Load a backup** use that file instead of asking. Loading restarts the test copy, so close the second one too.
- Updates: `PCWORKBENCH_UPDATE_FEED=<release.json>` makes the test copy read that file instead of GitHub's latest release (same shape as GitHub's answer). Only press **Update now** in a copy running from a scratch folder.
- Open pages with `--page <Name>`, the command bar with `--command "<query>"`. Press buttons only through UI Automation patterns, never with mouse clicks.
- Capture only the app's window with `PrintWindow`, never the whole screen. Close with `CloseMainWindow` so no ghost tray icon is left.
- Never press buttons that change the real system (Clean, Fix, Uninstall, End task, Install, Apply).
- Admin-only screens: write a capture script and let the owner start it elevated (one admin prompt they approve themselves).

Other launch options: `--tray` (start hidden), `--unlock <path>`, `--disk <path>`, `--uninstall [--quiet]`.
