# Tweak Bench

Check what is running on Windows, see which settings are active and review tweaks before applying them. History lets
you restore recorded tweaks on the same PC. Separate tools help you investigate slowdowns, network drops and disk use.

**Tweak Bench never restarts your PC.** When a change needs a restart, sign-out or File Explorer restart, it says so and
leaves the timing to you.

## Download

[**Download Tweak Bench for Windows**](https://github.com/curtner04/tweak-bench-downloads/releases/latest/download/TB-Setup.exe)
(64-bit Windows 11) · [release history](https://github.com/curtner04/tweak-bench-downloads/releases)

The installer puts Tweak Bench in your user profile. From 1.19.0, new profiles open with standard rights.
Choose **Run as administrator** for system-wide changes. Upgrading preserves your startup preference.

From 1.12.0, installed copies check GitHub on startup. **Settings → Updates** turns this off. Choose **Update now**
to download the installer, close Tweak Bench, install the update and reopen the app. From 1.19.0, the download must match
the version, exact byte count and SHA-256 checksum in the [release record](https://raw.githubusercontent.com/curtner04/tweak-bench-downloads/main/latest.json).
The record and installer both come from the same GitHub repository. A checksum verifies consistency with that record.
It does not establish the identity of a Windows publisher.

From 1.25.0, updates pause for a running monitor, recorder, sharing, notification helper or another Tweak Bench session.
When you are ready, stop the named task yourself and retry. Re-enable it afterwards if needed. The updater checks the
installation scope again and rechecks the file before launching it. The helper runs with standard rights. An all-users
installation asks for administrator approval for setup itself.

## How it works

1. **See what is set.** Every tweak is a card with a plain title, one sentence on what it does, a "Why" line, a risk badge
   and its current state on this PC (On, Off, Partly on, Not available here). "What it changes" lists every registry
   value, service, scheduled task or power setting with its current value.
2. **Flip the switches.** Nothing changes yet. Your choices wait in the bar at the bottom of the window ("N changes ready").
   Presets (Recommended basics, Privacy, Gaming & performance, Clean & quiet desktop) pick a set for you.
3. **Review and apply.** The review lists exactly what will be turned on or off, offers a System Restore point first, then
   shows the result of each change. **History** saves previous values for recorded tweaks and can undo eligible changes
   individually or as a batch. App removal, permanent file deletion and repair tools have separate effects outside History.

For a first look, open **Start here**. Check the current state of a setting, expand **What it changes** and review the risk
badge. Or open **What's using my PC** to see which apps are using the most resources without changing a setting.

### Help and privacy

Open **Safety, privacy and support** from **Start here** or the **⋯** menu. **Copy summary** includes only the app
version, installation type, Windows build and access level. It sends nothing. The [GitHub issue tracker](https://github.com/curtner04/tweak-bench/issues)
is public. Describe the steps, expected behavior and the actual result. Leave out private screenshots, paths and raw logs.

Settings, history and profiles stay under `%LOCALAPPDATA%\Tweak Bench\data`. Local logs can contain app names and paths.
The optional network monitor, resource recorder and sharing with paired PCs can run while the window is closed. Disable them on their respective pages.
App downloads use package sources. Network tests and monitoring contact external services, and stress tests can use hundreds
of MB. See **Network health** and **What's using my PC** below for details.

**History → Save snapshot…** reads the current tweak IDs and states into a new local text file. Choose an unused filename.
No automatic upload occurs. The file omits account and PC names, paths, raw values and staged choices. Settings can still
be sensitive, so review it before sharing. Snapshots are for comparison. Use a saved profile to reapply settings.
For a before and after comparison, capture the same PC, Windows account, access level and app version.
In 1.19.1, History checks the desktop account before export and Undo. If verification fails, reopen as the signed-in user.
From 1.25.0, newly recorded changes include the Windows account ID in local History. Personal values can be
restored automatically only for that account on the same PC. For an older entry with only a matching account name,
use **History → Review old Undo…** for that single change. Review the saved values and choose No if you are unsure.
A name match cannot establish who used the account. Only import configuration archives from a source you trust.

### What the X button does

Open **⋯ → Settings → When I click X**. Choose **Close Tweak Bench** (the default) or **Minimize to the system tray**. The choice applies immediately and travels with the rest of your configuration.

In tray mode, clicking X hides the same window while work continues. Click the Tweak Bench icon near the clock (look under **Show hidden icons** if needed), right-click it and choose **Restore Tweak Bench**, or open Tweak Bench again. If Windows cannot register the icon, the window stays accessible.

Use **⋯ → Exit Tweak Bench** or right-click the tray icon and choose **Exit Tweak Bench** to quit. Alt+F4 also exits. The usual busy-work checks still apply. Independently configured background monitors keep their own settings.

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
| Storage Lens | Expandable folder sizes, largest files, installed apps and games, review groups, duplicate and reference checks, selective cleanup and before/after measurements |
| Remove built-in apps | A curated list of removable inbox and Store apps with what each one is; removal for your account, optionally for new accounts too |
| Install apps | About 100 popular apps through winget, with installed status, "Check for updates" and "Update everything" |
| Windows features | Windows Sandbox, Hyper-V, WSL, .NET 3.5, SMB 1.0 and other optional features, enabled or disabled with DISM (no automatic restart) |
| Repair & tools | System File Checker, DISM repair and clean-up, Windows Update reset, network reset, DNS flush, temporary file review, restore point, File Explorer restart, and 27 classic Windows tools |
| Event viewer | What Windows logged, in plain words: "What matters" (crashes, freezes, restarts that did not come back, hardware, graphics, disk and app problems, each explained with a likely cause and what to do), start-ups and shutdowns, and every event with filters |
| Network health | Check my internet gives a short result and a next step. Expand Technical details for individual tests. Optional interruption monitoring, router diagnostics and heavy-use tests |
| Diagnostics | Run diagnostic: graphics card (device status, NVIDIA sensors, driver resets and Xid errors), memory and processor load tests, drive health, battery wear, device problems and stability. Watch while you play: samples an NVIDIA card every second under load |
| What's using my PC | Right now: apps (their processes added up) by processor, graphics card and memory use, with each card's power, plain findings and an End button. Timeline: an optional background recorder notes card power every second and the busiest apps every 5 seconds, so after a UPS alarm or a freeze you can look back at what ran; kept 30 days by default |
| Motherboard | A picture of your own board: what is in each slot, which drive sockets are free, and what a new drive would do to the graphics cards' lanes (read-only preview). Beside it, the USB ports on the back with each device's speed and the port's, and "Identify a port" to correct a place. Drawn for the ASUS ROG CROSSHAIR X870E HERO; other boards get a list |
| GPU power limit | Cap the most power each NVIDIA card may draw (per card or all cards at once, as a share of the default), with live draw, reset to default, and an optional start-up task that sets the limits again after a restart. Needs administrator rights; uses nvidia-smi from the NVIDIA driver |
| Other PCs | See which settings your other PCs on the same network have and tick yes or no for each one to copy here, then review and apply as usual. PCs pair once with a 6-digit code; a PC can only read another's settings, never change them. Settings that depend on the PC (power plans, hibernate, GPU power limits) are flagged and never ticked for you |
| History | Recorded tweaks, undo for eligible changes, local snapshots and saved profiles |

**Install apps** and **Remove built-in apps** fit more columns as you widen the window. Select an app by clicking its entry or pressing Space on its checkbox.
Hover for the package ID. On **Install apps**, filter by name, description or ID. Press Esc in the filter to show all apps again. Filtering keeps your selections.

## Storage Lens

Open **Tools → Storage Lens**. Select a drive or enter a local folder and press **Scan**. **All fixed drives** covers ready fixed volumes, skipping known duplicate drive letters. **Stop** keeps partial results. A scan reads metadata only. Standalone Storage Lens, its settings and snapshots stay independent.

- **Folders** expands with **+**. Each bar shows the item's share of its parent by logical length. After scanning, an expanded folder lists the largest 5,000 immediate files from a fresh reading. Filters apply to the expanded tree. **Largest** searches the top 1,000 files per scan root. **Types** groups by extension. Select a row for paths and actions.
- **Size on disk** adds a slower allocation check for compressed and sparse files. It counts a hard-linked identity once per root and excludes linked names from review. Fast mode counts every name and reports logical lengths. Both skip reparse points, cloud placeholders, unsafe paths and inaccessible entries. Inspect **Issues** for gaps. Drive totals can also include filesystem metadata, alternate streams and snapshots. Sizes use 1,024 bytes per KB.
- **Review** ranks groups by estimated space on disk, using logical length in fast mode. Each classified file contributes to one group. A parent group excludes files attributed to a child group. Check generated caches separately from profiles, saves, engines and source assets. A missing installed name cannot establish that an app is gone. **Repair & tools** now sends Temp review here because even old files can hold active virtual machines.
- **Apps & games → Load apps** reads uninstall registrations, local Steam and Epic manifests, Steam play records, running process paths and Explorer activity. A process can be a helper. Explorer activity is inconclusive and a file date gives no last-use evidence. Reported sizes may overlap. Use the official launcher or Windows Installed apps after checking saves and shared dependencies. Tweak Bench never runs a discovered uninstall command.
- **Checks** lists models, possible automated captures, crops and manual or uncertain images. **Check duplicates** reads equal-size candidates in full and compares SHA-256. This covers recognized models and eligible large files of at least 100 MB. Equal content at read time can still be required in two locations. Reconfigure and test each consumer before moving a copy.
- **Check references** looks for filenames in local files you choose, including databases and journals, settings, manifests and project indexes. It searches uncompressed UTF-8 and UTF-16LE text, including strings in database pages. Matches can be stale or ambiguous. Locked files, encoding, compression, references by ID and unselected sources can hide dependencies. An empty result never clears a file for removal.
- **Cleanup** starts with nothing selected. Check individual files and choose **Preview selection**. Only standard per-user npm SHA-512 cache blobs and Windows process crash dumps on fixed NTFS volumes can qualify. Preview reads the selected content. Files must be at least 24 hours old by creation and write time, exclusively accessible, owned by the signed-in user and free of extra links, alternate streams and unsafe attributes. Redirected and nonstandard locations can be skipped. Stop npm tasks first. Keep evidence for support and any packages you need offline.
- **Remove permanently…** asks again, then rechecks each approved path, identity, metadata and content and removes the file through the verified handle. **This bypasses the Recycle Bin and has no undo.** Stop keeps remaining files. The report separates removed, skipped, kept and unconfirmed outcomes. It shows known logical lengths, allocation and actual free-space readings before and after. Concurrent writes and delayed filesystem changes prevent exact attribution. Copied reports include local paths.
- For external actions, click **Measure changes**, use the official manager, then click **Compare now**. This compares volume free space, bin bytes and bin item counts. It cannot count files removed by another app. Recycled files still occupy space. Tweak Bench never empties the bin.

Scans, selections, app records, checks and the last cleanup report stay in memory for this session. No additional configuration or credentials are saved. Review tracks up to 30,000 groups, the largest 10,000 cleanup candidates, and up to 100,000 candidates each for hashing and references. Scan a smaller folder when a limit is reported.

## Diagnostics

**Diagnostics** (under Tools) has two parts. **Run diagnostic** takes about a minute: it reads Windows' device status, drive health,
battery capacity and the last 30 days of logs, asks `nvidia-smi` for NVIDIA cards' sensors, writes and reads back up to 2 GB of memory,
and runs every processor thread at full load for 30 seconds checking each answer. **Watch while you play** samples an NVIDIA card
every second while a game or benchmark runs, because a failing card usually only misbehaves under load. The tests change nothing on the PC.
Drive wear and temperature need administrator rights.

The result starts with every finding in one sentence. What this run measured is kept apart from what Windows recorded in the weeks before.
A finding lists **what it could be**: Tweak Bench rules out what it can measure, you tick what you checked, and **Run this test again** repeats
only that part and compares. **I know what this was** stops counting an event you can explain until it happens again. Your ticks are kept in
`diagnostics.json` in the data folder and are ignored on another PC. Only two things change the PC, each when you press it: **Switch to Best performance**
(Windows' power mode, with a button to put it back) and **Find a driver** followed by **Install** (through Windows Update, with administrator approval).

**How thorough** sets how long the load tests run: Quick (about a minute), Thorough (15 to 20 minutes) or Long (about 2 hours), or choose each part. The processor runs every core
together, then each alone. The memory test can take most of the free memory. The graphics test (DirectX 11, any maker) checks calculations, video memory and a drawn 3D scene, and
compares its benchmark with this PC's last one. **Test sound** plays a quiet tone on each speaker, listens with the microphone and asks what you heard; the recording is never saved.
Checking Windows' own files needs administrator rights. No test inside Windows reaches all of the memory: the **Windows Memory Diagnostic** button restarts the PC to do that.

Command line: `"Tweak Bench.exe" --diagnose [--quick | --deep] [--gpu SECONDS] [--watch SECONDS] [file]`.

## What's using my PC

**What's using my PC** (under Tools) has two tabs. **Right now** reads every process every 2 seconds (the same counters Task Manager uses,
no administrator rights) and adds each app's processes up: processor share of the whole CPU, graphics (the busiest engine of the busiest card,
with which card), private memory, video memory and network use (Windows 11 24H2 and later; Windows' services only when run as
administrator; traffic inside the PC included), plus each NVIDIA card's power draw and load from NVML (nvml.dll, part of the NVIDIA driver).
Click a column heading or use Tab and Enter to sort. Click it again to reverse the arrow. The first 25 apps follow this order as readings change.
**Show every app** removes the limit. In **Timeline**, the list for a selected moment can be sorted separately.
**End** closes an app's processes after asking; parts of Windows are never offered.

**Timeline** shows what the background recorder saw. It runs `"Tweak Bench.exe" --resource-recorder` without a window or administrator rights,
one copy, started at sign-in by a `Tweak Bench Resource Recorder` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Every second it
reads card power; every 5 seconds it writes one line with the totals, each card (average and highest watts, load) and the apps that used the most
processor, graphics or memory to `%LOCALAPPDATA%\Tweak Bench\logs\resources\resources-<date>.tsv`. Finished days are compressed (`.tsv.gz`), kept
30 days by default and never more than 1 GB in all. Command line: `"Tweak Bench.exe" --resource-report [--hours N] [--at "15:02" [--minutes N]] [file]`.

## Network health

Choose **Tools → Network health → Check my internet**. You’ll get a dated result and one thing to try.
Check again while a problem is happening. A successful check can miss trouble that comes and goes.

- **Copy summary** uses fixed explanations and simple readings. It leaves out names, addresses, router details, apps and notes.
  **Technical details** contains individual tests and suggestions. Its **Copy full report** button asks first. Review the text
  before sharing. The full report can identify your network, computer activity and equipment.
- **Check my internet** takes about 15 seconds. It checks your adapter, Wi-Fi signal when available, router, internet response
  (Cloudflare and Google), configured DNS servers, Microsoft’s test page and recent Windows network events. It reads the last
  seven days of available history, including monitor records when present. It changes no settings. A missing signal reading can
  mean Windows did not share Wi-Fi details. Internet timing checks can be blocked even when the web page opens.
- **Advanced tests and settings → Detailed network check** also looks for nearby Wi-Fi networks, traces the route, requests
  router address information and reads available router status pages. Run it only on networks you are authorized to check.
  The existing command-line check still runs this detailed version.
- **Does your internet cut out? → Watch for interruptions** is optional. Choose a time range and **Show drop report** to review
  recorded problems. Only time spent monitoring is covered. Expand **Technical details** for charts.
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
- **Double NAT**: the detailed check traces the first routers on the way and warns when two routers in your home both translate
  addresses (for example the provider's gateway plus your own router), which doubles the connection tables that can overflow and
  breaks port forwarding. It explains bridge mode / IP passthrough.
- **Gateway status**: the detailed check reads the router's (and a provider gateway's) status pages without signing in. AT&T gateways
  give their model, restarts, connection table use and event log; for other makes it says where their log is.
- **Suggested fixes**: after the check, step-by-step fixes for common problems it found (double NAT, a weak or 2.4 GHz Wi-Fi
  link, a crowded channel, a slow cable link, adapter power saving, an old driver, slow DNS, a provider line problem, bufferbloat),
  with the steps for the router or gateway it recognised (AT&T, Xfinity, TP-Link Deco, eero, Netgear, ASUS and more). Offline; it
  changes nothing itself. The check, drop report and stress tests keep their latest result, with buttons to switch back and to hide.
- **Short blips**: losses of 1 or 2 seconds are too short to be drops, but the monitor counts them, per hour and day, notes whether
  the router missed too, and charts them.
- **Notifications** (tick them on the monitor card): when the connection drops for 10 seconds and when it is back, and for patterns
  (repeated drops, frequent blips, a drop right after heavy activity). They pause by themselves when the connection keeps flapping.
- **Stress tests** require confirmation. **Bufferbloat test** (about 25 seconds, potentially hundreds of MB or more from Cloudflare’s speed test) grades how much the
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

Choose **Run as administrator** to change system-wide settings. In **Settings**, you can ask for administrator rights on
startup. If you decline, your own settings still work and system-wide settings remain read-only.

## Profiles and moving to a new PC

**History > Profiles** saves your setup as a profile you can review and apply on any PC, export or import. Tweak Bench also
keeps **My setup (automatic)** up to date after every change.

**Export / import configuration** (in the ⋯ menu, and as a Start menu shortcut after installation) carries Tweak Bench's
whole data folder (`%LOCALAPPDATA%\Tweak Bench\data`: settings, staged choices, history and profiles) in a
password-encrypted archive. It does not copy the Windows settings themselves: on the new PC open **History > Profiles >
My setup (automatic) > Review & apply**. Undo of old history entries only works on the PC where they were made. Removed apps,
installed apps and Windows features are not repeated automatically.

From 1.19.1, in-app transfer waits for the drop monitor and resource recorder to close, and from 1.20.0 for sharing too. When
ready, switch them off in **Network health**, **What's using my PC** and **Other PCs**. Turn them on again after transfer where needed. A failed save stops
restart, elevation or transfer and leaves the window open.

### Copying settings from another PC on the network

**Other PCs** (under Tools) finds Tweak Bench on your other PCs on the same network. On the PC whose settings you want, turn on
**Let my paired PCs see this PC's settings**, wait for it to show that it is listening, then press **Pair a new PC**
to show a 6-digit code. On the PC you are setting up, press **Search network**, find that
PC under **On this network**, press **Pair** and type the code. Then **Compare settings** lists every setting that differs, with a tick
for each: the ones changed with Tweak Bench on the other PC start ticked, Windows' own defaults there and settings that depend on the
PC itself (power plans, hibernate, USB power saving, GPU scheduling, the print spooler) do not, and GPU power limits are shown but
never copied. **Review & apply** goes through the usual review, and **Save as profile** keeps the ticked settings as a normal profile.

Sharing starts a background service at sign-in with standard rights. From 1.25.0 it needs both the saved preference
and the local sign-in entry for this copy. Confirm again in Other PCs after moving the app. A configuration transfer alone
does not grant permission. You can turn sharing off and still request settings from another PC that shares its own.

Search and sharing require trusted Private or Domain networks and Windows Firewall. An active Public network, a disabled
firewall on an active profile, or a failed check pauses sharing. It resumes when conditions allow. Select **Check status**
after a network change. Inbound Windows Firewall rules are for this executable, the local subnet and TCP/UDP port 47630
on Private and Domain networks. Adding or removing them requires administrator rights. Check any warning about rules left
behind. Discovery can reveal your PC name, sharing ID, app version and pairing status. Paired PCs can also see your Windows
version, tweak states, settings previously touched by Tweak Bench and GPU power limits. No changes can be applied remotely.

## Safety

- A restore point warning can mean Windows did not make a new point. Cancel if you need one before proceeding.
- Undo may overwrite later changes. It can only restore recorded values. If rollback fails, pause and review the error.
  History cannot undo a failed entry. Check your backup or recovery options before continuing.
- Before applying a tweak, Tweak Bench captures its previous state. If part of the operation fails, check the rollback result.
- Turning a tweak off restores the values from before Tweak Bench changed it, or the Windows default when there is no history.
- Review the risk badge and details for each tweak. Leave advanced options off unless you understand the tradeoffs.
- Repairs that reset or delete something ask first. The Windows Update reset renames folders instead of deleting them.
- Restart waits while a change, repair or install is running, and never runs an installer.

## Command line

| Argument | Effect |
| --- | --- |
| `--version` | Prints the version |
| `--changelog` | Prints the changelog |
| `--audit [file]` | Read-only report of every tweak's state on this PC |
| `--apply-profile <profile.json> --scope machine\|user [--dry-run] [--report <file.json>]` | Applies a saved profile with no window (see below) |
| `--motherboard [file]` | What is in each motherboard slot and rear USB port, as text (read-only, no serial numbers; exit code 2 when something could not be read) |
| `--network-check [file]` | Detailed network check as text, including router information. Review before sharing. Exit code 2 when a problem was found |
| `--network-report [--days N] [--all] [file]` | What the drop monitor recorded, with likely causes; from the latest fresh start unless `--all` |
| `--network-bufferbloat [file]` / `--network-burst [N] [file]` | The stress tests as text (they send real traffic; exit code 2 on a problem) |
| `--network-mark ["what changed"] [--at "<date time>"] [--fresh]` | Marks a change for the before-and-after comparison (`--fresh` also starts fresh); lists the marks |
| `--share-agent` | The background sharing service itself (no window; started by the Other PCs switch and at sign-in) |
| `--net-monitor` | The background drop monitor itself (no window; started by the Network health switch and at sign-in) |
| `--no-elevate` | Opens without asking for administrator rights |
| `--render <folder> [--theme light\|dark]` | Development: renders every page from demo data to PNG files; never touches the PC |

### Applying a profile unattended

`--apply-profile` makes a PC match a profile from **History > Profiles > Export**. It opens no window and asks nothing. A PC takes two runs:

- `--scope machine`, as administrator or SYSTEM, makes only the changes that need administrator rights.
- `--scope user`, as the person who will use the PC, makes only the changes to their own settings.

A tweak with both kinds of change gets each half from its own run. History records each run for the account it ran as. The command
makes no restore point and never restarts anything. `--dry-run` reports what would happen and changes nothing.

| Exit code | Meaning |
| --- | --- |
| 0 | Everything in scope matches the profile. Tweaks this PC or this version does not have are listed and skipped |
| 1 | Bad arguments, not a profile, or the report cannot be written there. Nothing changed |
| 2 | At least one tweak failed; the others were applied |
| 3 | Wrong account: `machine` without administrator rights, or `user` as SYSTEM or as someone other than the signed-in person. Nothing changed |
| 4 | Tweak Bench is open for this account. Nothing changed |

The report goes to standard output and, with `--report`, to a file: `schema`, `version`, `scope`, `dry_run`, `exit_code`, `message` (why
nothing ran, for codes 1, 3 and 4), `needs_explorer_restart`, `needs_sign_out`, `needs_pc_restart`, and `tweaks` with `id`, `title`,
`want` (`on` or `off`), `result` and `message`. A result is `changed`, `already`, `unavailable` (on this PC), `unknown` (to this
version), `other_scope` (nothing to do in this run) or `failed`. It holds no computer name, user name or file path.

Two tweaks, **Keep web results out of Start search** and the Copilot policy, write a per-user policy that Windows lets only
administrators change. Without administrator rights the `user` run reports them as failed.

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
- Run `powershell -NoProfile -STA -File tests\TrayUi.ps1` after building to test close and restore behavior on a private desktop. The shell icon, tray menu and replacement launches are simulated.
- Run `powershell -NoProfile -STA -File tests\LensUi.ps1` after building for the off-screen Storage Lens smoke test. It uses a private fixture and never shows a window. The headless cleanup suite removes only its own synthetic files.
- Run `powershell -NoProfile -STA -File tests\CatalogUi.ps1` and `powershell -NoProfile -STA -File tests\ResourceUi.ps1` to check the app lists and sortable resource headings with off-screen demo data.
- Run `powershell -NoProfile -STA -File tests\BoardUi.ps1` to check the motherboard map (pop-ups, keyboard, selection, resizing, screen reader names) with made-up readings.
- Installers are made only by the 4:00 AM Daily App Installer Queue (`C:\dev\App Maintenance`, app code **TB**).
- `DESIGN.md` describes the architecture, catalog rules and file layout.

Data: `%LOCALAPPDATA%\Tweak Bench\data` (transferred; `settings.json` also holds the notification option, spot and learned pop-up
names) and `%LOCALAPPDATA%\Tweak Bench\logs` (this PC only; includes `notifications.log` and `notifications-status.json`
from the helper, and the drop monitor's `network` folder).
