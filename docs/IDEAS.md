# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

## Priority

| # | Idea | Effort | Why this position |
|---|---|---|---|
| 1 | Dust and thermal-paste detector | Small | Unique, and the Timeline already collects the data it needs |
| 2 | Privacy radar | Small | Windows already records mic/camera/location use; mostly a new page to show it |
| 3 | Crash explainer | Medium | Big help on the day something crashes; reads Windows' own crash records |
| 4 | Web answers in the command bar | Small–medium | Used every day; free sources need no key |
| 5 | Who's my PC talking to | Medium | Useful security view; needs a free offline country lookup and firewall rules |
| 6 | Power and electricity cost | Small | Easy, but CPU power needs PawnIO and the rest of the PC is estimated, so numbers are approximate |
| 7 | Game session reports | Medium | Fun for gaming; detecting games reliably takes some work |
| 8 | Ask your PC (local AI) | Large | Most impressive, but needs a model runtime and download; better once crash, network and power data exist for it to explain |
| 9 | Phone remote | Medium–large | Cool, but used less often and needs careful security (pairing, home network only) |

## 1. Dust and thermal-paste detector
Learn how hot the CPU and GPU normally run *at a given load* from the Timeline data, and warn when that drifts upward over weeks: "Your GPU runs 9 °C hotter at the same load than a month ago: clean the dust or replace the thermal paste." Show the trend per month.

## 2. Privacy radar
Show which apps used the microphone, camera and location, and when, as a timeline (from Windows' capability access history). Flag apps never seen using them before; Sentinel can alert when something new does.

## 3. Crash explainer
Read Windows crash dumps (Minidump), the reliability history and event log, and explain crashes in plain words: "3 crashes this week, all caused by the NVIDIA driver (nvlddmkm.sys)". Link to Drivers to update or roll back the culprit.

## 4. Web answers in the command bar
Type a question (e.g. `? how tall is the eiffel tower` or `search cheap ssd 2tb`) and get a short answer right in the bar, with the top links underneath; Enter opens the full results in your browser.

Keep it free with no API keys:
- Quick facts from free sources that need no key (DuckDuckGo instant answers, Wikipedia summaries).
- Later, the local AI (idea 8) can summarize the top results into a short answer, still on the PC.
- **Google:** a "Search Google" result is always there and simply opens the full Google results in the browser. No Google API is used.

## 5. Who's my PC talking to
A live view of which apps connect where: domains, countries and how much data each sends and receives. Flag connections to places an app has never contacted before, with one click to block that app in Windows Firewall (and undo it).

## 6. Power and electricity cost
Estimate energy use from CPU/GPU power sensors: kWh per day, monthly cost at your electricity price, and a breakdown by activity (gaming, idle, work).

## 7. Game session reports
Detect when a game starts; record temperatures, thermal throttling (clock drops) and which background apps used CPU. When the game closes, show a one-page summary.

## 8. Ask your PC (local AI)
Ask questions in the command bar in plain words, such as "why was my PC slow last night?" or "what's using my internet?", answered from PcWorkbench's own data (Timeline, processes, Sentinel, crashes, network).

Must be **fully free and lightweight**:
- Runs on the PC itself: no account, no API key, no subscription, nothing sent online.
- A small open model (around 0.5–1.5 billion parameters, quantized, roughly 0.4–1 GB) downloaded only if you turn the feature on, and removable with one click.
- Loaded only while a question is being answered, then unloaded, so it uses no memory in the background. Uses the GPU when available, otherwise the CPU.
- Most answers come from PcWorkbench's data itself; the model only words them, so even a small model stays accurate.

## 9. Phone remote
A small page served on the home network, opened by scanning a QR code: see temps, end a stuck program, mute, lock or sleep the PC, start a cleanup. Local network only, protected by a pairing code.
