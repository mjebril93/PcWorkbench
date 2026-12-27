# PcWorkbench

An all-in-one Windows PC maintenance and monitoring app: junk cleaning, live hardware temperatures, startup and service control, app and driver updates, repair tools, and more, in one Windows 11–style window.

Built with C# / WPF on .NET 10.

![Dashboard](docs/screenshots/dashboard.png)

## Features

**Monitor**
- **Health check:** one button on the Dashboard checks drives, free space, junk, crashes, heat, start-up, changes, app and driver updates, and lists what needs attention, most important first. It only looks
- **Dashboard:** system overview, live memory, drives, temperatures, quick actions and one-click repair tools
- **Weekly summary:** a "This week" card on the Dashboard (and "how was my week" in the command bar): crashes, anything Sentinel flagged, hottest temperatures, electricity cost, games played, usual start-up time and how long the PC was on, each line one click from its page. One notification every Sunday evening (or the next time the PC is on), which can be switched off
- **Hardware monitor:** CPU/GPU temperatures, load, clocks, fans and power, with 60-second graphs and min/max
- **Cooling health:** learns how much your CPU and graphics card heat up under load and warns when that grows over the weeks (dust, dried thermal paste, a tired fan). Compares the rise above idle, so a warm room doesn't trigger it
- **Timeline:** records temps, load and the busiest programs every minute for 7 days, so you can see why the PC was slow at a given time
- **Crashes:** explains blue screens, sudden restarts, graphics driver resets and app crashes in plain words, e.g. "3 blue screens this week, all caused by the NVIDIA graphics driver (nvlddmkm.sys)", with what it means, what to do and a link to Drivers. Repeats are grouped ("Steam crashed 4 times, always in steamclient64.dll"), Windows' stability score is shown, and a notification names the likely cause after a new blue screen. As administrator, with the free Windows debugger (WinDbg) installed, "Find the cause" reads the crash dump to name the exact driver
- **Ask your PC:** ask in your own words, on its page or in the command bar ("why was my PC slow last night?", "what's using my internet?", "what changed on my PC this week?", "why is my PC slow to start?", "which phones can use the remote?"). A small AI model runs on the PC itself: nothing is sent online, no account or key. PcWorkbench gathers the answer from its own records (Timeline, Crashes, Connections, Power, Game reports, Sentinel, Start-up time, Phone remote) and the model only puts it into words; you can see what it was told. Off until you pick a model: Standard (Qwen3.5 2B, 1.3 GB) or Light (Qwen3.5 0.8B, 0.5 GB), with the right one recommended for your PC. Uses the graphics card when there is one, is unloaded after a minute, and removes with one click
- **Tray alerts:** temperature icon in the tray and notifications when CPU, GPU or drives get too hot. Light in the tray: 30 seconds after the window is closed, memory it no longer needs goes back to Windows (about 300 MB down to about 50 MB after using many pages)
- **Drive health, Battery, Network/Wi-Fi** pages

**Clean up**
- **Junk cleaner:** temp files, browser caches (never logins, cookies or history), Windows Update leftovers, crash dumps, Recycle Bin. You choose how old leftovers must be (1, 7, 30 or 90 days). Shows a preview first, deletes only inside known junk folders, never follows links, and can make a restore point before cleaning
- **Registry cleaner:** conservative checks only, with a `.reg` backup and one-click undo for every fix
- **Bloatware:** lists the apps that came with Windows or the PC, says what each one is for, and removes the ones you tick. Parts that Windows, games or hardware need are never offered; removed apps can be brought back, and you're told if Windows reinstalls one
- **Disk usage:** largest folders and files on any drive, and what was added in the last 30 days
- **Low space warning:** a notification when a drive gets nearly full, naming what was added to it lately

**Control**
- **Startup apps:** switch sign-in programs on/off, staying in sync with Task Manager. Left-over entries whose program no longer exists can be removed (one by one or all at once); each is saved first and can be put back. A **Start-up time** card (as administrator) shows how long Windows took to start, compared with your usual, a chart of the last 30 starts and what slowed them down (apps, drivers, services), with a button to switch a slow startup app off. One notification, at most weekly, after a start that was clearly slower than usual
- **Services:** start/stop and start-type changes, with core Windows services locked and a revert list
- **Processes:** live list with End task
- **Installed apps, App updates (winget), Drivers (Windows Update)**
- **Privacy & tweaks:** reversible switches for telemetry, Start menu ads, Bing search, Copilot and more
- **Privacy radar:** which apps used your microphone, camera and location, and when, with anything using them right now on top
- **Connections (Who's my PC talking to):** which apps are talking to which websites and servers, in which countries, with a "New" tag when an app reaches a place it never has before. As administrator it also shows how much data each app sends and receives, and can block an app from the internet with a Windows Firewall rule (and unblock it). Country data: IP to Country Lite by [DB-IP](https://db-ip.com) (CC BY 4.0), built into the app
- **Power and electricity cost:** how many watts the PC uses right now, kWh and cost per day and month (with where the month is heading), a 14-day chart split into gaming, working and idle, and which programs used the most processor energy. Processor and graphics card power come from their sensors; the rest of the PC and power supply losses are estimated, and you can add your monitor's watts. Recorded every minute while PcWorkbench runs, with daily totals kept for a year
- **Game reports:** scans for installed games (Steam, Epic, GOG, EA, Ubisoft, Xbox, Games folders, folders you add yourself and games Windows has seen) and shows a card for each; click one for its past reports. Notices when a game starts (games Windows' Game Bar knows, Steam, Epic, GOG, EA, Ubisoft and Xbox game folders, or anything full screen that keeps the graphics card busy for 2 minutes) and records it in the background. When it closes you get a report and a notification: average FPS, 1% lows and stutters (as administrator), temperatures over time, thermal throttling, what was holding the frame rate back, busy background programs and the energy used. Mark "Not a game" or add a game yourself After a few sessions it tells you when a game runs slower or hotter than usual, and what else changed, such as the graphics driver. You can rename games and choose their pictures
- **Sentinel:** notices when something adds itself to startup, installs a service, schedules a task, changes the hosts file, or a new app uses your mic, camera or location. Each change is explained in plain words (who made it, what it runs) with a verdict: Normal, Worth a look or Check this. Windows' own housekeeping is folded away and never pops up
- **File unlocker:** shows which program is locking a file and can close it or delete the file at next restart
- **Right-click menu manager:** one card per app with plain names; hide an app, one entry, or an entry in just one place (files, folders, empty space, drives), spot leftovers from uninstalled apps, and switch the classic menu on or off
- **Phone remote:** control the PC from your phone's browser on your home network: temperatures, load, memory, power use and the game you're playing, end a stuck program, volume and media keys, lock, sleep, restart or shut down (ending and power actions ask on the phone first). Off until you turn it on; pair a phone once by scanning a QR code. Only paired phones on your home network can connect, nothing goes through the internet, and paired phones can be removed any time. Needs administrator, and Windows must treat the network as Private
- **Mouse:** button remapping, macros and per-app profiles (from MouseMaster)
- **Command bar:** press **Alt+Shift+Space** anywhere and type things like `temps`, `kill chrome`, `my ip` (home-network and public address), `flush dns`, `what happened at 3pm` or `why did my pc crash`. Start with `?` or `search` to look something up online (`? how tall is the eiffel tower`): the top web results from DuckDuckGo with their snippets (ads left out), plus a one-line answer written on the PC from those results when Ask your PC is set up, and Google or DuckDuckGo one Enter away. Nothing else you type leaves the PC, and no account or key is needed
- **Back up and move:** settings, mouse profiles and games in one file, to load on another PC or after reinstalling Windows (Settings)

## Screenshots

| Hardware monitor | Junk cleaner |
|---|---|
| ![Hardware monitor](docs/screenshots/monitor.png) | ![Junk cleaner](docs/screenshots/cleaner.png) |
| **Services** | **Privacy & tweaks** |
| ![Services](docs/screenshots/services.png) | ![Privacy & tweaks](docs/screenshots/tweaks.png) |

**Command bar** (Alt+Shift+Space from anywhere)

![Command bar](docs/screenshots/command-bar.png)

## Requirements

- Windows 11 (x64). Windows 10 should work but hasn't been tested
- Administrator rights for the full feature set (sensors, system cleaning, services, drivers). The app runs without admin too, with those parts greyed out
- **Optional:** the free [PawnIO](https://pawnio.eu) driver, needed to read CPU and motherboard temperatures, fans and voltages

## Download and run

Download `PcWorkbench.exe` from the [latest release](https://github.com/mjebril93/PcWorkbench/releases/latest) and run it. It's a single file with nothing else to install.

**Windows may warn that it "isn't commonly downloaded" or has an unknown publisher.** That's because the app is new and not signed yet, not because something was found in it. Only continue if you downloaded it from this page. To check the file, compare its fingerprint with the `sha256` shown next to it on the release page:

```powershell
Get-FileHash PcWorkbench.exe
```

To keep it, open **Settings → About & install → Install on this PC**: it adds Start menu and desktop shortcuts and an entry in Settings → Apps, and needs no admin.

PcWorkbench checks GitHub once a day for a newer release and tells you once per version. **Settings → Updates → Update now** downloads it, checks the fingerprint GitHub lists for it, and restarts into the new version; your settings and history stay. The check can be switched off there, and nothing about your PC is sent.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build
dotnet test
dotnet run --project src\PcWorkbench.App
```

To build the single-file exe (includes .NET):

```powershell
dotnet publish src\PcWorkbench.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Useful launch options: `--page Startup` (open on a page), `--tray` (start hidden in the tray), `--command "kill chrome"` (run a command-bar query).

## Project layout

```
src/PcWorkbench.App/     WPF app: pages, view models, tray, command bar
src/PcWorkbench.Core/    Windows services and logic, no UI
src/PcWorkbench.Mouse/   mouse remapping, macros and profiles
tests/                   xUnit tests for Core and Mouse
```

## Safety

PcWorkbench changes real system settings, so it is built to be cautious: everything that deletes or ends something asks first, changes are reversible where Windows allows it (startup entries, services, tweaks, registry fixes, context-menu entries), and core Windows services and processes are protected. Still, use it at your own risk and keep backups of anything important.

## Privacy

No account, no ads, no tracking. The [privacy policy](docs/PRIVACY.md) lists every time PcWorkbench goes online.

## License

MIT. See [LICENSE](LICENSE).
