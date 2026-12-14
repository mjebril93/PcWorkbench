# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

Already built from this list: the dust and thermal-paste detector (Cooling health on the Hardware monitor page), the Privacy radar, the Crash explainer (Crashes page), web answers in the command bar, Who's my PC talking to (Connections page), Power and electricity cost, Game session reports, Ask your PC (local AI), the Phone remote, lower background cost in the tray, and the daily update check.

## Priority

## 1. Boot time

Windows records how long each start-up took and which apps slowed it down (Diagnostics-Performance event log, event 100 and 101-103; needs admin to read). A card on Startup apps: "Started in 38 s (was 25 s last month). Slowest: Armoury Crate, +6 s", with a button to disable the culprit (asks first, reversible like other startup entries). A small chart of the last 30 starts, and a command bar answer ("why is my pc slow to start").

## 2. Ask your PC knows about Sentinel and the phone remote

Questions like "what changed on my PC this week?" or "did anything install itself?" answered from Sentinel's verdicts (Normal, Worth a look, Check this), and "which phones can use the remote?" from the paired phones list. Same rule as now: PcWorkbench works out the facts, the model only words them.

## 3. Weekly summary

One notification a week (e.g. Sunday evening): crashes, hottest temperature, electricity cost, games played, and anything Sentinel marked "Check this". Clicking it opens a short summary page. Can be switched off; never more than once a week.

## 4. Smaller download

The release exe is 196 MB. Try compressing the single file (EnableCompressionInSingleFile) and trimming unused parts; measure size and first-start time before deciding. Expected roughly 80-90 MB.

## 5. "My ip" also shows the public address

Typing "my ip" in the command bar only shows the home-network (local) address, like 192.168.1.20. Also show the public address the internet sees, fetched only when asked (e.g. from a simple "what is my IP" service), with Enter copying either one.

## 6. Less memory

About 200 MB even in the tray. Release pages and their data when they haven't been opened for a while, and measure which parts (sensors, AI, page caches) hold the most.
