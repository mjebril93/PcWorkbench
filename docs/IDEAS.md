# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

Already built from this list: the dust and thermal-paste detector (Cooling health on the Hardware monitor page), the Privacy radar, the Crash explainer (Crashes page), web answers in the command bar, Who's my PC talking to (Connections page), Power and electricity cost, Game session reports, Ask your PC (local AI), the Phone remote, lower background cost in the tray, the daily update check, Boot time (Start-up time card on Startup apps), Ask your PC knowing about Sentinel, the phone remote and start-up time, the weekly summary, "my ip" showing the public address, less memory in the tray, and the Bloatware page.

## Priority

1. **PC health check:** one button on the Dashboard that checks everything and lists what needs attention, most important first; each line opens its page. Only looks, never fixes by itself.
2. **Game trends:** compare a game's sessions (FPS, temperatures) with its earlier ones and point out a likely cause, such as a driver update in between. Also: your own picture and name for a game card.
3. **Low space warning:** a notification when a drive is nearly full, with what grew the most recently.
4. **Backup and move settings:** settings, mouse profiles and the game list in one file, to load on another PC.

## Set aside for now

1. **Drive tools** (on Drive health, per drive): speed test; recent drive problems from the Windows event log; check for errors and fix them (C: at the next restart); optimize (TRIM for SSDs, defrag for hard drives, never USB sticks). Later: health history with alerts, a link to the maker's own tool, and a check that TRIM and weekly optimizing are on.
2. **USB drives** (on Drive health): full write-and-read-back test for fake capacity and bad spots, check and fix errors, format, reset a stick to one clean drive, and a button that opens Microsoft's Media Creation Tool. Format and reset only ever for USB drives, with the drive's name typed to confirm; tested on a virtual disk.

## Looked at, not doing

- **Smaller download** (December 2026): compressing the file takes it from 196 MB to 75 MB, but it then starts 0.2 s slower and uses about 150 MB more memory the whole time it runs. Leaving out .NET's translations and unused tracing helpers only gets to 168 MB. Not worth it; kept as is.
