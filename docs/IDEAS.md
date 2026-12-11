# Ideas

Good ideas for future versions of PcWorkbench, not started yet.

## Dust and thermal-paste detector
Learn how hot the CPU and GPU normally run *at a given load* from the Timeline data, and warn when that drifts upward over weeks: "Your GPU runs 9 °C hotter at the same load than a month ago: clean the dust or replace the thermal paste." Show the trend per month.

## Crash explainer
Read Windows crash dumps (Minidump), the reliability history and event log, and explain crashes in plain words: "3 crashes this week, all caused by the NVIDIA driver (nvlddmkm.sys)". Link to Drivers to update or roll back the culprit.

## Privacy radar
Show which apps used the microphone, camera and location, and when, as a timeline (from Windows' capability access history). Flag apps never seen using them before; Sentinel can alert when something new does.

## Phone remote
A small page served on the home network, opened by scanning a QR code: see temps, end a stuck program, mute, lock or sleep the PC, start a cleanup. Local network only, protected by a pairing code.

## Game session reports
Detect when a game starts; record temperatures, thermal throttling (clock drops) and which background apps used CPU. When the game closes, show a one-page summary.

## Power and electricity cost
Estimate energy use from CPU/GPU power sensors: kWh per day, monthly cost at your electricity price, and a breakdown by activity (gaming, idle, work).

## Ask your PC (local AI)
Ask questions in the command bar in plain words, such as "why was my PC slow last night?" or "what's using my internet?", answered from PcWorkbench's own data (Timeline, processes, Sentinel, crashes, network).

Must be **fully free and lightweight**:
- Runs on the PC itself: no account, no API key, no subscription, nothing sent online.
- A small open model (around 0.5–1.5 billion parameters, quantized, roughly 0.4–1 GB) downloaded only if you turn the feature on, and removable with one click.
- Loaded only while a question is being answered, then unloaded, so it uses no memory in the background. Uses the GPU when available, otherwise the CPU.
- Most answers come from PcWorkbench's data itself; the model only words them, so even a small model stays accurate.

## Who's my PC talking to
A live view of which apps connect where: domains, countries and how much data each sends and receives. Flag connections to places an app has never contacted before, with one click to block that app in Windows Firewall (and undo it).

## Web answers in the command bar
Type a question (e.g. `? how tall is the eiffel tower` or `search cheap ssd 2tb`) and get a short answer right in the bar, with the top links underneath; Enter opens the full results in your browser.

Keep it free with no API keys:
- Quick facts from free sources that need no key (DuckDuckGo instant answers, Wikipedia summaries).
- Optionally, the local AI above summarizes the top results into a short answer, still on the PC.
- "Search Google" always available as a result that opens Google in the browser. (Google's own search API needs a key and has strict limits, so it isn't used directly.)
