# Ideas

Good ideas for future versions of PcWorkbench, not started yet, in the order we plan to build them.

Already built from this list: the dust and thermal-paste detector (Cooling health on the Hardware monitor page), the Privacy radar, the Crash explainer (Crashes page) and web answers in the command bar.

## Priority

| # | Idea | Effort | Why this position |
|---|---|---|---|
| 1 | Who's my PC talking to | Medium | Useful security view; needs a free offline country lookup and firewall rules |
| 2 | Power and electricity cost | Small | Easy, but CPU power needs PawnIO and the rest of the PC is estimated, so numbers are approximate |
| 3 | Game session reports | Medium | Fun for gaming; detecting games reliably takes some work |
| 4 | Ask your PC (local AI) | Large | Most impressive, but needs a model runtime and download; better once crash, network and power data exist for it to explain |
| 5 | Phone remote | Medium–large | Cool, but used less often and needs careful security (pairing, home network only) |

## 1. Who's my PC talking to
A live view of which apps connect where: domains, countries and how much data each sends and receives. Flag connections to places an app has never contacted before, with one click to block that app in Windows Firewall (and undo it).

## 2. Power and electricity cost
Estimate energy use from CPU/GPU power sensors: kWh per day, monthly cost at your electricity price, and a breakdown by activity (gaming, idle, work).

## 3. Game session reports
Detect when a game starts; record temperatures, thermal throttling (clock drops) and which background apps used CPU. When the game closes, show a one-page summary.

## 4. Ask your PC (local AI)
Ask questions in the command bar in plain words, such as "why was my PC slow last night?" or "what's using my internet?", answered from PcWorkbench's own data (Timeline, processes, Sentinel, crashes, network).

Must be **fully free and lightweight**:
- Runs on the PC itself: no account, no API key, no subscription, nothing sent online.
- A small open model (around 0.5–1.5 billion parameters, quantized, roughly 0.4–1 GB) downloaded only if you turn the feature on, and removable with one click.
- Loaded only while a question is being answered, then unloaded, so it uses no memory in the background. Uses the GPU when available, otherwise the CPU.
- Most answers come from PcWorkbench's data itself; the model only words them, so even a small model stays accurate.
- Could also turn the command bar's web results (`? …`) into a short answer, still on the PC.

## 5. Phone remote
A small page served on the home network, opened by scanning a QR code: see temps, end a stuck program, mute, lock or sleep the PC, start a cleanup. Local network only, protected by a pairing code.
