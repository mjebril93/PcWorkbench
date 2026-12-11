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
