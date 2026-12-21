# Tweak Bench

Windows power-user tweaks explained in plain English, with live status, a review step before anything changes, and exact
undo. It is in the spirit of Chris Titus Tech's WinUtil, built to be easy to follow.

**Tweak Bench never restarts your PC.** When a change needs a restart, sign-out or File Explorer restart, it says so and
leaves the timing to you.

## Download

[**Download Tweak Bench for Windows**](https://github.com/curtner04/tweak-bench-downloads/releases/latest/download/TB-Setup.exe)
(64-bit Windows 11) · [release history](https://github.com/curtner04/tweak-bench-downloads/releases)

The installer puts Tweak Bench in your user profile without asking for administrator rights; Tweak Bench itself asks when it
opens. If the link says "Not Found", the first installer has not been published yet.

From 1.12.0 an installed Tweak Bench checks for a new version when it opens and offers **Update now**, which installs it silently
and reopens Tweak Bench (Settings > Updates turns this off). Older versions do not check: run the latest TB-Setup.exe once over them.

## How it works

1. **See what is set.** Every tweak is a card with a plain title, one sentence on what it does, a "Why" line, a risk badge
   and its current state on this PC (On, Off, Partly on, Not available here). "What it changes" lists every registry
   value, service, scheduled task or power setting with its current value.
2. **Flip the switches.** Nothing changes yet. Your choices wait in the bar at the bottom of the window ("N changes ready").
   Presets (Recommended basics, Privacy, Gaming & performance, Clean & quiet desktop) pick a set for you.
3. **Review and apply.** The review lists exactly what will be turned on or off, offers a System Restore point first, then
   shows the result of each change. **History** saves the exact previous values of every change, so you can undo one change
   or a whole batch at any time.

Start with **Start here**: the highlighted card is **Ask me before installing updates**. Windows then downloads updates but waits
for you to install them, so it does not restart for them on its own; install once a month and restart right after.

## Pages

| Page | What it has |
| --- | --- |
| Start here | How it works, the "Ask me before installing updates" card (no surprise update restarts), presets, a summary of this PC (Windows version, uptime, restart pending) and quick actions |
| Windows Update (11) | Ask before installing (recommended), install at 3 AM and ask Windows not to restart, active hours, restart notices, no waking the PC for updates, delays for feature/quality updates, no driver updates, no peer sharing |
| Privacy (25) | Diagnostic data, telemetry service and tasks, advertising ID, activity history, location, speech and typing, Recall / Windows AI and other data collection |
| Start, taskbar & search (25) | Widgets, Task View, search box, alignment, End task, Start recommendations, web results in search, lock-screen tips, suggested apps and nags |
| File Explorer (20) | File extensions, hidden files, open to This PC, Home clean-up, classic right-click menu, OneDrive ads, long paths |
| Performance & gaming (14) | Power plans, hibernation, Fast Startup, Game Bar recording, GPU scheduling, mouse acceleration, animations, sleep and USB power |
| System & desktop (13 + pop-up position) | Notification pop-up position (put pop-ups anywhere on any screen), dark mode, accessibility shortcut pop-ups, Num Lock, sign-in status messages, crash screen details, snapping and other everyday settings |
| Network (4 + DNS) | DNS provider for all connected adapters (with undo), Teredo, IPv4 preference, LLMNR |
| Background services (6) | Optional services many people never use (Advanced ones are hidden until you turn on "Show advanced tweaks") |
| Remove built-in apps | A curated list of removable inbox and Store apps with what each one is; removal for your account, optionally for new accounts too |
| Install apps | About 100 popular apps through winget, with installed status, "Check for updates" and "Update everything" |
| Windows features | Windows Sandbox, Hyper-V, WSL, .NET 3.5, SMB 1.0 and other optional features, enabled or disabled with DISM (no automatic restart) |
| Repair & tools | System File Checker, DISM repair and clean-up, Windows Update reset, network reset, DNS flush, temporary files, restore point, File Explorer restart, and 27 classic Windows tools |
| Event viewer | What Windows logged, in plain words: "What matters" (crashes, freezes, restarts that did not come back, hardware, graphics, disk and app problems, each explained with a likely cause and what to do), start-ups and shutdowns, and every event with filters |
| Network health | Check my network: Wi-Fi signal and channel, router, internet and DNS tested separately, with where the trouble is and what to do, plus Windows' record of recent drops. Drop monitor: logs every drop and blip in the background with its likely cause, and compares before and after changes you mark. Double NAT check |
| Diagnostics | Run diagnostic: graphics card (device status, NVIDIA sensors, driver resets and Xid errors), memory and processor load tests, drive health, battery wear, device problems and stability. Watch while you play: samples an NVIDIA card every second under load |
| What's using my PC | Right now: apps (their processes added up) by processor, graphics card and memory use, with each card's power, plain findings and an End button. Timeline: an optional background recorder notes card power every second and the busiest apps every 5 seconds, so after a UPS alarm or a freeze you can look back at what ran; kept 30 days by default |
| GPU power limit | Cap the most power each NVIDIA card may draw (per card or all cards at once, as a share of the default), with live draw, reset to default, and an optional start-up task that sets the limits again after a restart. Needs administrator rights; uses nvidia-smi from the NVIDIA driver |
| Other PCs | See which settings your other PCs on the same network have and tick yes or no for each one to copy here, then review and apply as usual. PCs pair once with a 6-digit code; a PC can only read another's settings, never change them. Settings that depend on the PC (power plans, hibernate, GPU power limits) are flagged and never ticked for you |
| History | Every change with its previous values, undo per change or per batch, and saved profiles |

## Diagnostics

**Diagnostics** (under Tools) has two parts. **Run diagnostic** takes about a minute: it reads Windows' device status, drive health,
battery capacity and the last 30 days of logs, asks `nvidia-smi` for NVIDIA cards' sensors, writes and reads back up to 2 GB of memory,
and runs every processor thread at full load for 30 seconds checking each answer. **Watch while you play** samples an NVIDIA card
every second while a game or benchmark runs, because a failing card usually only misbehaves under load. Nothing on the PC is changed.
Drive wear and temperature need administrator rights. Command line: `"Tweak Bench.exe" --diagnose [--quick] [--watch SECONDS] [file]`.

## What's using my PC

**What's using my PC** (under Tools) has two tabs. **Right now** reads every process every 2 seconds (the same counters Task Manager uses,
no administrator rights) and adds each app's processes up: processor share of the whole CPU, graphics (the busiest engine of the busiest card,
with which card), private memory and video memory, plus each NVIDIA card's power draw and load from NVML (nvml.dll, part of the NVIDIA driver).
**End** closes an app's processes after asking; parts of Windows are never offered.

**Timeline** shows what the background recorder saw. It runs `"Tweak Bench.exe" --resource-recorder` without a window or administrator rights,
one copy, started at sign-in by a `Tweak Bench Resource Recorder` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Every second it
reads card power; every 5 seconds it writes one line with the totals, each card (average and highest watts, load) and the apps that used the most
processor, graphics or memory to `%LOCALAPPDATA%\Tweak Bench\logs\resources\resources-<date>.tsv`. Finished days are compressed (`.tsv.gz`), kept
30 days by default and never more than 1 GB in all. Command line: `"Tweak Bench.exe" --resource-report [--hours N] [--at "15:02" [--minutes N]] [file]`.

## Network health

**Network health** (under Tools) has two parts. Nothing in Windows is changed by either.

- **Check my network** (about 15 seconds) tests each step to the internet on its own: this PC's adapter (link speed, errors, VPN),
  the Wi-Fi link (signal, band, channel, neighbours on the channel, a 5 GHz twin of a 2.4 GHz network), the router, the internet
  (1.1.1.1 and 8.8.8.8: loss, typical and worst times, jitter), each DNS server (asked directly, past the Windows cache) and Windows'
  connection test page (sign-in pages and filtering proxies). It then says where the trouble is: this PC or its Wi-Fi, the router,
  the modem or internet provider, or DNS. It also reads the last 7 days of Windows' network events: Wi-Fi disconnects with
  Windows' reason (not counting sleep, shutdown or your own disconnects), cable link loss, adapter resets, DNS timeouts, IP address
  conflicts and failed DHCP. Since Windows 11 24H2, Windows shares Wi-Fi signal details only with apps allowed to use the location
  (Settings > Privacy & security > Location > Let desktop apps access your location); Tweak Bench does not use the location.
- **Drop monitor** runs `"Tweak Bench.exe" --net-monitor` in the background: no window, no administrator rights, one copy, started at
  sign-in by a `Tweak Bench Network Monitor` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Every second it
  pings the router, 1.1.1.1 and 8.8.8.8 and reads the adapter and Wi-Fi state; every 30 seconds it asks the DNS server. A drop
  starts after 3 seconds without any internet answer and is put down to: **this PC** (the adapter or Wi-Fi disconnected), **the
  Wi-Fi link** (still connected, router silent), **the router** (cable connected, router silent), **the modem or provider** (router
  answers, internet does not), or **router or provider** when the router never answers pings. Slow spells and DNS failures are logged
  too. Sleep and the reconnect after waking are not drops. **Show drop report** gives time online, drops by cause with advice and
  every event with its time. Every 5 seconds the monitor also counts each app's connections and new connections (no administrator
  rights needed; per-app data amounts would need them, so speed is for the whole PC), so the drop report can show a **Network
  activity** chart (download speed and new connections by app, drops in red) and flag drops that followed a spike, naming the busiest
  app, for example a browser opening hundreds of tabs at once. Switch the monitor off and the sign-in value is removed and the monitor stops. Its files are in
  `%LOCALAPPDATA%\Tweak Bench\logs\network` (`drops.jsonl`, one `minutes-<date>.jsonl` per day, `status.json`), on this PC only.
- **Double NAT**: the check also traces the first routers on the way and warns when two routers in your home both translate
  addresses (for example the provider's gateway plus your own router), which doubles the connection tables that can overflow and
  breaks port forwarding. It explains bridge mode / IP passthrough.
- **Gateway status**: the check also reads the router's (and a provider gateway's) status pages without signing in. AT&T gateways
  give their model, restarts, connection table use and event log; for other makes it says where their log is.
- **Suggested fixes**: after the check, step-by-step fixes for common problems it found (double NAT, a weak or 2.4 GHz Wi-Fi
  link, a crowded channel, a slow cable link, adapter power saving, an old driver, slow DNS, a provider line problem, bufferbloat),
  with the steps for the router or gateway it recognised (AT&T, Xfinity, TP-Link Deco, eero, Netgear, ASUS and more). Offline; it
  changes nothing itself. The check, drop report and stress tests keep their latest result, with buttons to switch back and to hide.
- **Short blips**: losses of 1 or 2 seconds are too short to be drops, but the monitor counts them, per hour and day, notes whether
  the router missed too, and charts them.
- **Notifications** (tick them on the monitor card): when the connection drops for 10 seconds and when it is back, and for patterns
  (repeated drops, frequent blips, a drop right after heavy activity). They pause by themselves when the connection keeps flapping.
- **Stress tests**: **Bufferbloat test** (about 25 seconds, a few hundred MB from Cloudflare's speed test) grades how much the
  connection slows down when a download or upload fills it. **Connection burst test** opens hundreds of connections at once, like a
  browser restoring many tabs, and shows whether the router or the line beyond it gives up.
- **Before and after**: **Mark a change…** notes something you changed (a new router, a setting, a cable) with its time; the drop
  report then compares drops, blips and online time before and after it.
- **Start fresh**: after a change, **Start fresh…** marks it and makes the drop report, its charts, the network check's drop
  summary and the monitor's drop count start from then, so earlier drops stop distracting. Nothing is deleted: **Show earlier
  drops** brings them back, and the before-and-after comparison still uses the whole log.

Command line: `"Tweak Bench.exe" --network-check [file]` and `--network-report [--days N] [--all] [file]` (read-only), and
`--network-mark "what changed" [--at "<date time>"] [--fresh]` to mark a change (and start fresh).

## Event viewer

**Event viewer** (under Tools) reads the Windows System and Application logs. It only reads: nothing is changed, and it works
without administrator rights.

- **What matters** lists the real problems in the chosen time range (24 hours to 30 days), most serious first. Each one says what
  happened, the likely cause and what you can do, and can show the events behind it (newest first). It covers blue screen crashes (stop code
  explained), freezes ended with the power button, stops without a shutdown, restarts that did not come back, graphics driver
  resets, hardware (WHEA) errors, disk and file system errors, apps and services that keep crashing, failed updates and low memory.
  Smaller things (one-off app crashes, crashes while Windows was closing apps anyway, restarts by Windows Update) are listed
  separately. **Acknowledge** shrinks a problem's card to its title line; it opens again if the problem happens again.
- **A restart that did not come back** (Windows shut down cleanly to restart, then did not start again for 10 minutes or more;
  60 minutes for a Windows Update restart) is checked against Windows' start-up check (event 20 from Kernel-Boot). When its
  start-up numbers show no attempt to start Windows in between, the PC most likely stalled in its own start-up (BIOS/UEFI), where
  Windows cannot log anything; when the check shows an unfinished start, Windows itself got stuck while starting. The PC's own
  start-up time (event 30) is compared with its usual time, and a second Windows Update restart and the update it installed are
  named. Advice includes the motherboard, BIOS version and age, and whether the memory runs above its standard speed.
- **Start-ups and shutdowns** lists each start of Windows and how the run before it ended.
- **All events** lists every warning and error (tick Information for the rest) with a plain-English title, how much it matters,
  an explanation and Windows' own text. Routine notices Windows logs on every PC (for example DCOM 10016) are marked "Usually
  harmless" and hidden by default.
- **Copy report** copies the findings as text, and `"Tweak Bench.exe" --event-report [--days N] [file]` writes the same report
  from the command line.

## Notification pop-up position

Windows shows notification pop-ups in the bottom-right corner of your main screen and has no setting to move them. On
**System & desktop**, the **Notification pop-ups** panel moves them to any spot on any screen: pick a quick spot (top left,
top centre, top right, bottom left, bottom centre, bottom right) or **Choose a spot on any screen** and drag a card to where
you want pop-ups to appear. **Send a test notification** shows a sample.

A small helper, `Tweak Bench Notifications.exe`, does the moving. It has no window, runs without administrator rights, starts
when you sign in (a `Tweak Bench Notifications` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) and watches for
the Windows pop-up window, moving it to your spot each time Windows places it. To turn it off, switch **Move notification
pop-ups** off: the sign-in value is removed, the helper stops and Windows places pop-ups itself again. Nothing in Windows is
changed.

Limits:

- A pop-up can flash in the corner for a moment before it moves.
- The Windows pop-up window has a transparent edge that still catches mouse clicks while the pop-up shows. On a screen with a
  different scaling than your main screen (for example 100% next to a 150% main screen) that edge above the card is taller, about
  the height of the card itself.
- Pop-ups that an app draws itself (instead of Windows) are not moved.
- With Do Not Disturb on, Windows shows no pop-ups at all.
- It works with the current Windows 11 design of pop-ups and may need an update if Windows changes it.

## Administrator rights

Tweak Bench asks for administrator rights when it opens. Say no and it opens anyway: settings for your own account still
work, and system-wide ones are shown read-only with a **Run as administrator** button. You can turn the prompt off in Settings.

## Profiles and moving to a new PC

**History > Profiles** saves your setup as a profile you can review and apply on any PC, export or import. Tweak Bench also
keeps **My setup (automatic)** up to date after every change.

**Export / import configuration** (in the ⋯ menu, and as a Start menu shortcut after installation) carries Tweak Bench's
whole data folder (`%LOCALAPPDATA%\Tweak Bench\data`: settings, staged choices, history and profiles) in a
password-encrypted archive. It does not copy the Windows settings themselves: on the new PC open **History > Profiles >
My setup (automatic) > Review & apply**. Undo of old history entries only works on the PC where they were made. Removed apps,
installed apps and Windows features are not repeated automatically.

### Copying settings from another PC on the network

**Other PCs** (under Tools) finds Tweak Bench on your other PCs on the same network. On the PC whose settings you want, turn on
**Let my paired PCs see this PC's settings** and press **Pair a new PC** to show a 6-digit code. On the PC you are setting up, find that
PC under **On this network**, press **Pair** and type the code. Then **Compare settings** lists every setting that differs, with a tick
for each: the ones changed with Tweak Bench on the other PC start ticked, Windows' own defaults there and settings that depend on the
PC itself (power plans, hibernate, USB power saving, GPU scheduling, the print spooler) do not, and GPU power limits are shown but
never copied. **Review & apply** goes through the usual review, and **Save as profile** keeps the ticked settings as a normal profile.

Sharing runs a small background service (`Tweak Bench.exe --share-agent`, normal rights, starts at sign-in, port 47630 on the local
network only) that only answers PCs paired with a code, and only says which settings are on; nothing on the network can change a PC.
It needs a Windows Firewall rule (added when you turn sharing on with administrator rights) and a network set to Private.

## Safety

- Every change saves the exact previous state first, and a tweak that fails part-way is put back as it was.
- Turning a tweak off restores the values from before Tweak Bench changed it, or the Windows default when there is no history.
- Nothing weakens Windows security: Defender, SmartScreen, UAC, the firewall and Windows Update itself are never turned off.
- Repairs that reset or delete something ask first; the Windows Update reset renames folders instead of deleting them.
- Restart waits while a change, repair or install is running, and never runs an installer.

## Command line

| Argument | Effect |
| --- | --- |
| `--version` | Prints the version |
| `--changelog` | Prints the changelog |
| `--audit [file]` | Read-only report of every tweak's state on this PC |
| `--network-check [file]` | Network health check as text (read-only; exit code 2 when a problem was found) |
| `--network-report [--days N] [--all] [file]` | What the drop monitor recorded, with likely causes; from the latest fresh start unless `--all` |
| `--network-bufferbloat [file]` / `--network-burst [N] [file]` | The stress tests as text (they send real traffic; exit code 2 on a problem) |
| `--network-mark ["what changed"] [--at "<date time>"] [--fresh]` | Marks a change for the before-and-after comparison (`--fresh` also starts fresh); lists the marks |
| `--share-agent` | The background sharing service itself (no window; started by the Other PCs switch and at sign-in) |
| `--net-monitor` | The background drop monitor itself (no window; started by the Network health switch and at sign-in) |
| `--no-elevate` | Opens without asking for administrator rights |
| `--render <folder> [--theme light\|dark]` | Development: renders every page from demo data to PNG files; never touches the PC |

## Building and testing

- `powershell -NoProfile -ExecutionPolicy Bypass -File Build.ps1` builds `Tweak Bench.exe` and the helper
  `Tweak Bench Notifications.exe` here (Roslyn from
  `C:\dev\Toolchains\VS2022`, .NET Framework 4.8). `-OutputDirectory <folder>` builds elsewhere and also refreshes the exe
  here; `-Test` also builds `TweakBench.Tests.exe`.
- The build also compiles a few shared sources (`AppRestart.cs`, `SingleInstance.cs`, `ConfigurationTransfer.cs`,
  `ReleaseNotes.cs`, `ReleaseAttributes.cs` and `Build.Common.ps1`) from `C:\dev\App Maintenance\shared`, or from a `_shared`
  folder next to `Build.ps1`. They are not part of this repository, so a fresh clone does not build on its own yet.
- `tests\Test.ps1` builds and runs the tests in a temporary folder. Tests use an in-memory PC; the only real writes are a
  private `HKCU\Software\TweakBench.SelfTest` key that the registry test deletes again.
- Installers are made only by the 4:00 AM Daily App Installer Queue (`C:\dev\App Maintenance`, app code **TB**).
- `DESIGN.md` describes the architecture, catalog rules and file layout.

Data: `%LOCALAPPDATA%\Tweak Bench\data` (transferred; `settings.json` also holds the notification option, spot and learned pop-up
names) and `%LOCALAPPDATA%\Tweak Bench\logs` (this PC only; includes `notifications.log` and `notifications-status.json`
from the helper, and the drop monitor's `network` folder).
