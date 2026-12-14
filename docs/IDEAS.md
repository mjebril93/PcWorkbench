# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

Already built from this list: the dust and thermal-paste detector (Cooling health on the Hardware monitor page), the Privacy radar, the Crash explainer (Crashes page), web answers in the command bar, Who's my PC talking to (Connections page), Power and electricity cost, Game session reports, Ask your PC (local AI), the Phone remote, lower background cost in the tray, the daily update check, Boot time (Start-up time card on Startup apps), and Ask your PC knowing about Sentinel, the phone remote and start-up time.

## Priority

## 1. Weekly summary

One notification a week (e.g. Sunday evening): crashes, hottest temperature, electricity cost, games played, and anything Sentinel marked "Check this". Clicking it opens a short summary page. Can be switched off; never more than once a week.

## 2. Smaller download

The release exe is 196 MB. Try compressing the single file (EnableCompressionInSingleFile) and trimming unused parts; measure size and first-start time before deciding. Expected roughly 80-90 MB.

## 3. "My ip" also shows the public address

Typing "my ip" in the command bar only shows the home-network (local) address, like 192.168.1.20. Also show the public address the internet sees, fetched only when asked (e.g. from a simple "what is my IP" service), with Enter copying either one.

## 4. Less memory

About 200 MB even in the tray. Release pages and their data when they haven't been opened for a while, and measure which parts (sensors, AI, page caches) hold the most.
