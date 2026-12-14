# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

Already built from this list: the dust and thermal-paste detector (Cooling health on the Hardware monitor page), the Privacy radar, the Crash explainer (Crashes page), web answers in the command bar, Who's my PC talking to (Connections page), Power and electricity cost, Game session reports, Ask your PC (local AI), the Phone remote, lower background cost in the tray, the daily update check, Boot time (Start-up time card on Startup apps), Ask your PC knowing about Sentinel, the phone remote and start-up time, and the weekly summary.

## Priority

## 1. "My ip" also shows the public address

Typing "my ip" in the command bar only shows the home-network (local) address, like 192.168.1.20. Also show the public address the internet sees, fetched only when asked (e.g. from a simple "what is my IP" service), with Enter copying either one.

## 2. Less memory

About 200 MB even in the tray. Release pages and their data when they haven't been opened for a while, and measure which parts (sensors, AI, page caches) hold the most.

## Looked at, not doing

- **Smaller download** (December 2026): compressing the file takes it from 196 MB to 75 MB, but it then starts 0.2 s slower and uses about 150 MB more memory the whole time it runs. Leaving out .NET's translations and unused tracing helpers only gets to 168 MB. Not worth it; kept as is.
