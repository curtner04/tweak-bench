# Tweak Bench changelog

## 1.27.0 - 2026-12-28

- **Diagnostics** can test much longer and deeper. Choose **Quick** (about a minute, as before), **Thorough** (15 to 20 minutes) or **Long** (about 2 hours), or set the processor, memory and graphics tests one by one. The PC stays awake while a test runs, and Stop ends it at any time.
- **Processor**: up to 3 hours. Every core works together on two kinds of calculation, then each core alone at its highest speed. A wrong answer names the core, which helps to find an unstable undervolt or curve optimizer setting.
- **Memory**: most of the free memory instead of up to 2 GB, with six patterns and their opposites, once or for up to 45 minutes. Windows and open programs keep the rest, so the button for the full Windows Memory Diagnostic stays, and its result now shows in the report.
- **Graphics card**: a stress test for NVIDIA, AMD and Intel. It compares calculations at full load, fills most of the free video memory and reads it back, and draws a 3D scene whose pixels must be the same every time. It ends with a benchmark that is compared with this PC's last one. It runs in its own process, so a driver crash does not take Tweak Bench down.
- **Test sound**: checks Windows' sound service, devices, volume and gaps, plays a quiet tone on each speaker, listens with the microphone and asks what you heard. Your recording is never saved.
- **Windows and programs**: programs that crash often, and, as administrator with the longer tests, whether Windows' own files are damaged.
- After the tests, Diagnostics reads what Windows logged while they ran. Hardware errors that were corrected on the way are reported even when every answer was right.
- Command line: `--diagnose [--quick | --deep] [--gpu SECONDS]`.

## 1.26.0 - 2026-12-28

- **Diagnostics** says what it found and why. The top of the result lists every finding in one sentence with a **Show** button, and keeps what this run measured apart from what Windows recorded in the weeks before, with the date it last happened. A single stop without a crash record is now "Worth a look" instead of "Problem", because it is most often a power cut.
- **I know what this was** on a finding from Windows' records stops counting it. If it happens again, it comes back.
- **What it could be**: findings with several possible causes list them, each with a tick for "checked, not it". Tweak Bench rules out what it can measure by itself, such as battery power when the charger was plugged in for the whole test, marks the most likely one, and says so when one is left. Ticks are remembered for 60 days, or until the check comes back good.
- **Run this test again** repeats only that part and shows the result before and after.
- Buttons where the advice is: **Switch to Best performance** (with a button to put the power mode back), open the laptop maker's app and support page, graphics drivers, Device Manager, and **Find a driver**, which asks Windows Update for a device without a driver and installs it once you confirm.
- The processor test tells "slow from the first seconds" (a power limit) from "slowed down during the test" (heat), and records whether the charger was plugged in and keeping up.
- **Slowed by firmware** counts slowdowns instead of log lines. Windows writes one line per processor thread, so 120 lines on a 20-thread laptop can be 6 slowdowns.

## 1.25.0 - 2026-12-26

- **Network health** now starts with a short internet check. See what happened and one thing to try, then open Technical details for individual tests, charts and suggestions. A web page can open even when timing checks are blocked. That case now shows a partial result.
- **Copy summary** leaves out names, addresses, app activity and notes. Copying a full network report asks first. Router status pages and nearby Wi-Fi checks are in Advanced tests and settings, along with separate confirmations for tests that use a lot of data or connections.
- **History** now distinguishes Windows accounts by ID when restoring personal values. An older record with only a matching account name needs individual review. Batch Undo, turning a tweak off and unattended profiles skip unsafe restores.
- **Other PCs** now searches only when asked. Sharing checks the local sign-in permission and the app location. It pauses if an active network is public, Windows Firewall is off, or Windows cannot confirm the network and firewall. If you moved the app, confirm sharing again.
- **Updates** wait for background work and other copies to close. The updater checks the installation scope, file size and checksum again before starting setup. Only an all-user installation requests administrator approval.

## 1.24.0 - 2026-12-22

- The **Motherboard** page now shows the ports on the back of your PC next to the board, seen from behind. Each USB port shows what is plugged in and the port's top speed. Point at one, tap it or press Tab to compare the two, such as "A 12 Mbps receiver in a 10 Gbps port. That is all it needs."
- Blue is in use and green is free. A port turns amber only when the device and the port could both go faster, or when Windows could not start the device. A slow device in a fast port is normal and stays blue. A drive that is held back by a USB 2.0 hub is named in the text.
- New **Identify a port** button: plug something in, then click where you put it. Windows does not say which port is which, so this confirms or corrects the picture. Corrections are saved with your settings and can be undone.
- Front ports and USB devices inside the case are in a list. Boards without a picture get a list of all their USB devices, and `--motherboard` prints the ports too.
- On a wide window the page puts the rear ports, the board and "Try a new drive" in one row.

## 1.23.0 - 2026-12-22

- New **Motherboard** page: a simple picture of your own board with what is in each slot. Blue is installed, grey is an empty memory socket, green is a free drive socket and amber is a free drive socket that shares lanes with a graphics card. Point at a slot, tap it or press Tab to see one plain sentence, such as "Adding a drive here would disable your RTX 3070."
- Select an empty drive socket to compare the lanes each graphics card has now with what it would have after adding a drive. It is only a preview: nothing on your PC changes.
- The first board with a drawing is the ASUS ROG CROSSHAIR X870E HERO, with lane effects for desktop Ryzen 9000 processors and two graphics cards. Other boards get a plain list of what their firmware reports. Whatever cannot be read or is not documented says "Unknown" and is never guessed.
- New command: `"Tweak Bench.exe" --motherboard [file]` prints the same map as text, without serial numbers.

## 1.22.0 - 2026-12-21

- New command for setting up a PC unattended: `"Tweak Bench.exe" --apply-profile <profile.json> --scope machine|user [--dry-run] [--report <file.json>]`. It applies a saved profile with no window, prompt or restore point, waits until it is done, and reports every tweak as JSON. Run it once as administrator for the system-wide settings and once as the person for their own. A second run changes nothing. It never restarts anything: the report says what still needs a restart. The README lists the exit codes.
- **History**: when only your own half of a tweak was applied, it can be undone without administrator rights and leaves the system-wide half alone.
- A change that Windows refused is no longer described as "could not be put back" when nothing had changed. Settings under your account's policies now say that only administrators can change them.

## 1.21.2 - 2026-12-21

- **Update now works when Tweak Bench is installed for all users** (installed with administrator rights, in Program Files). Before, the installer stopped at once ("You must be logged in as an administrator") and Tweak Bench reopened on the old version. Such an install now asks Windows for administrator approval once, installs, and opens Tweak Bench again as you. Installs for one user update as before, without a prompt. A PC already on 1.19.1 to 1.21.1 that is installed for all users needs this version installed once by hand with TB-Setup.exe; after that, Update now works.

## 1.21.1 - 2026-12-21

- What's using my PC: fixed impossible **VRAM** numbers, such as thousands of GB for a small program that has run for days. Windows' own counter for that (the one Task Manager shows) can keep growing without the memory being in use, so Tweak Bench now also reads what is really on the card and shows the smaller number. The recorder does the same. Impossible numbers in older recordings (over 128 GB) are left out; smaller mistakes in them cannot be told apart from real use.

## 1.21.0 - 2026-12-21

- What's using my PC: a **Network** column. It shows how much each app downloads and uploads right now, in Mbps with its processes added up; point at a number for each direction. Click the heading to sort by it, **Details** shows it per process, and the line at the top shows what the whole PC downloads and uploads. It needs Windows 11 version 24H2 or later. Windows only tells an administrator about its own services, so those show a dash unless Tweak Bench runs as administrator. Traffic between two programs on this PC counts for both. To make room, the video memory heading now says VRAM.
- The timeline records network use too: a network chart by app under the memory chart, and the numbers in the details of a moment and in the reports. Recordings made before this version stay readable and have no network numbers. The background recorder needs no new setting.

## 1.20.0 - 2026-12-21

- New tool page: **Other PCs**, to copy settings from your other PCs on the same network without exporting and importing. It lists the PCs on the network that run Tweak Bench with sharing on. **Compare settings** reads a paired PC's settings and lists every one that differs from this PC, with a yes/no tick for each, what it is on both PCs, and **Review & apply** for the ticked ones (the usual review: nothing changes before you confirm). **Save as profile** keeps the ticked settings as a normal profile (History > Profiles) to apply later, export, or hand to another tool.
- Ticks start sensibly: settings that were changed with Tweak Bench on the other PC start ticked; ones that are only Windows' own setting there do not. Settings that depend on the PC itself (power plans, hibernate, sleep when plugged in, USB power saving, GPU scheduling, power throttling, the print spooler) are marked **Depends on the PC** and never ticked for you, and GPU power limits are shown but never copied.
- **Pairing**: PCs see each other's settings only after pairing once. **Pair a new PC** shows a 6-digit code (one try, 5 minutes); type it on the other PC. The code is checked without ever crossing the network (SPAKE2), each pair gets its own key (kept with Windows' per-user protection, never carried by Export / import), and every answer is encrypted. A PC only ever reads: another PC can never change this one. **Unpair** forgets the pairing on both PCs.
- **Let my paired PCs see this PC's settings** runs a small background service (`Tweak Bench.exe --share-agent`, no window, normal rights, starts at sign-in) on port 47630, answering only the local network. Turning it on as administrator adds a Windows Firewall rule limited to Tweak Bench, the local subnet and private networks; the page says when the rule is missing or the network is set to Public. **Connect by address** pairs with a PC the search cannot see (some mesh routers block it). Export / import configuration still works as before.
- **Update now** and **Export / import configuration** also wait for sharing to stop, as they do for the drop monitor and the resource recorder.

## 1.19.1 - 2026-12-18

- **Review and apply** asks before continuing if Windows reports a restore point warning. Review the outcome of each change. Failed entries cannot be undone through History.
- **History** checks the active Windows account before snapshot export and Undo. Undo now asks before replacing settings that may have changed since the original entry.
- Restart, switching to administrator and configuration transfer keep the app open if saving fails. Transfer explains how to finish background recording first and uses the helper beside the app.

## 1.19.0 - 2026-12-18

- **Start here** opens with standard permissions for new profiles. Choose **Run as administrator** when a change needs it. Existing startup choices stay in place.
- **Safety, privacy and support** explains what History can undo and when the app connects to other services. Preview and copy a short support summary without including names, paths or logs. Nothing is submitted automatically.
- **History → Save snapshot…** reads current tweak states into a new text file. It leaves out names, paths, raw settings and pending choices. Review the file before sharing.
- **Update now** checks the installer against the published version, file size and SHA-256 checksum. A canceled or mismatched download stops before installation. Updates wait for active work and require saving your pending choices.

## 1.18.0 - 2026-12-18

- **Install apps** and **Remove built-in apps** now fit more apps side by side as you widen the window. Click anywhere in an available entry to select it. Removal advice stays visible. The Install filter is beside the title, and you can hover over an app to see its package ID.
- In **What's using my PC**, click a heading or focus it and press Enter to sort by app name, processor, graphics, memory or video memory. Select it again to reverse the order. The arrow and the live dropdown follow your choice through refreshes. Timeline details keep their own sort order.

## 1.17.0 - 2026-12-17

- Choose **⋯ → Settings → When I click X**. The default still closes Tweak Bench. **Minimize to the system tray** keeps your window, staged work and running tasks available. The setting saves immediately.
- Click the tray icon or launch Tweak Bench again to restore it. Right-click the icon for **Restore Tweak Bench** or **Exit Tweak Bench**. The main **⋯** menu also offers **Exit Tweak Bench**.

## 1.16.0 - 2026-12-17

- Open **Tools → Storage Lens** or search for storage. Scan a folder, a local drive or all fixed drives. Expand folders, see the largest files and file types, and turn on **Size on disk** for allocation and hard-link checks. **Stop** keeps partial results.
- **Review** groups possible savings separately from protected files. **Apps & games** shows Windows, Steam and Epic install records, activity clues and official management routes. **Checks** can compare whole files by SHA-256 and look for capture or model names in selected databases and settings.
- **Repair & tools → Review temporary files** replaces the old bulk Temp cleaner. Virtual disks and app data can live in Temp indefinitely. Only selected, verified npm cache blobs and crash dumps can be removed directly, with a separate preview and permanent-removal confirmation.
- **Cleanup** reports individual outcomes, logical and allocated bytes, and the observed change in free space. **Measure changes** compares free space and Recycle Bin totals across actions in other apps. Storage Lens never empties the bin.

## 1.15.0 - 2026-12-07

- New tool page: **What's using my PC**, to see which apps use the processor, the graphics cards and memory, now and earlier. Each app's processes are added up (a browser's tabs count for the browser, WebView2 for the app that uses it) and shown with the program's own name, so a program with an odd file name shows by its real name.
- **Right now** lists the apps every 2 seconds by processor, graphics or memory use, with which card each app uses and its video memory, each card's power draw and load, and plain findings ("The processor is nearly fully busy: Chrome uses 46% of it", "The RTX 3070 is at its power limit: Unreal Editor is using it"). **Details** lists an app's processes, and **End** closes an app (or one of its processes) after asking. Parts of Windows and Tweak Bench itself are never offered. **Pause** holds the list still; **Copy** copies it.
- **Timeline**: an optional background recorder (`Tweak Bench.exe --resource-recorder`, no window, no administrator rights, starts at sign-in, efficiency mode) reads each NVIDIA card's power every second and every 5 seconds notes the processor, memory and graphics use and the apps behind them. It costs about half a second of processor time a minute. Days are compressed when they end (about 1 to 2 MB a day) and kept for 30 days (7, 14, 30 or 90), never more than 1 GB.
- The timeline draws card power (average, with the highest second shaded), processor, graphics load and memory by app on one time axis for the last 15 minutes to 7 days, or 30 minutes around a time you type (for example when the UPS alarmed). Hover for the numbers, click for every app at that moment. **Busiest moments** lists the highest card power, processor and memory with the apps behind them, and **Copy report** copies it as text. Also `--resource-report [--hours N] [--at TIME [--minutes N]] [file]`.

## 1.14.0 - 2026-12-07

- New tool page: **GPU power limit**. It caps the most power each NVIDIA graphics card may draw, for when a heavy job (an AI model, rendering, a long benchmark) overloads a UPS or a power supply, or makes the PC hot and loud. Each card shows what it draws now (updated every 2 seconds), its current and default limit and the range NVIDIA allows, with a slider or a number in watts, **Apply** and **Reset to default**. **All NVIDIA cards** sets every card to a share of its default at once (a card never goes below its lowest allowed limit) and shows the total draw and limits together. Needs administrator rights; uses nvidia-smi, which comes with the NVIDIA driver. Other graphics (AMD, Intel) are listed as not supported.
- **Set these limits again every time Windows starts**: the NVIDIA driver forgets a limit on restart, so this optional switch adds a Task Scheduler task (\Tweak Bench\GPU power limits) that runs nvidia-smi from the Windows folder as SYSTEM after start-up and after each sign-in. Turning it off removes the task.

## 1.13.0 - 2026-12-02

- Network health: **Start fresh**. After you change something (a router setting, a cable, a driver), **Start fresh…** on the drop monitor card marks the change and makes the drop report count from then on, so drops from before it stop distracting. The report's counts, causes, blips, slow spells, event list and activity chart all start at the fresh start, and so do the network check's "Drops recorded" and the monitor's "drops today" line ("drops since you started fresh"). Nothing is deleted: a line under the buttons says since when it counts, with **Show earlier drops** (and **Hide earlier drops**) to switch, and the report says how many drops and blips it leaves out. The fresh start is also a marked change, so the before-and-after comparison, which still reads the whole log, shows whether the change helped. Remove it from the marked changes to undo it. Also `--network-mark --fresh` and `--network-report --all`.

## 1.12.0 - 2026-12-02

- **Updates itself.** When Tweak Bench opens it asks GitHub, in the background, whether a newer version has been published. If so, a banner says "Tweak Bench X is available" with **Update now** and **Not now**. Update now downloads the installer, saves your staged choices like Restart does, closes Tweak Bench, installs the new version silently (no installer windows, never restarts the PC) and opens Tweak Bench again. The next start says whether the update worked, or why not with the installer's log. The network monitor is stopped for the install and starts again with the new version. Only a copy installed with TB-Setup.exe checks and updates; a copy run from a build folder never does. Settings > Updates turns the check off.

## 1.11.0 - 2026-12-01

- Event viewer: the events behind a problem ("Show the events behind this") are now listed **newest first**, like the All events tab. Copy report lists them the same way. Problems themselves stay most serious first.
- **Acknowledge**: each problem on What matters has an Acknowledge button next to its label. An acknowledged problem keeps its card, shrunk to the title line (what, when, category). Press Acknowledged to open it again. If the same problem happens again after you acknowledged it, the card opens again by itself. Acknowledgements are kept in data\event-acks.json, so they survive restarts.

## 1.10.1 - 2026-12-01

- Network health: **Hide** no longer throws a result away. Hidden results stay above the results area as **Show network check**, **Show drop report** and so on, until a new run replaces them.

## 1.10.0 - 2026-12-01

- Network health: **Suggested fixes**. After Check my network (and a poor bufferbloat grade), the results start with step-by-step fixes for common, well-understood problems it found: double NAT (with AT&T IP passthrough and Xfinity bridge mode steps, or access point mode for Deco, eero, Netgear, ASUS and others), a weak Wi-Fi signal, 2.4 GHz instead of 5 GHz, a crowded channel, a cable link stuck at 100 Mbps, adapter power saving (Energy-Efficient Ethernet, "Allow the computer to turn off this device") when the link keeps dropping, an old or generic network driver, slow DNS, a lossy cable link to the router, a provider line problem, and smart queueing (SQM) for bufferbloat. Each says why, gives the steps for the router or gateway it recognised, has shortcuts (open the gateway's page, Device Manager, the DNS chooser) and says how to confirm it worked. Works offline; Tweak Bench changes none of it itself. The adapter's driver and power settings are read from the registry, read-only. Fixes are included in Copy report.
- **Results stay**: the network check, drop report and stress tests each keep their latest result. Buttons above the results switch between them, so the check is still there after looking at the drop report, and **Hide** (or Show drop report again, now Hide drop report) closes the one on screen.

## 1.9.0 - 2026-12-01

- Network health: **Gateway status**. Check my network now reads the router's status page, and that of a provider gateway right behind it, without signing in. It understands AT&T gateways (BGW210/320, Pace 5268AC, Arris NVG): model, firmware, time since the last restart, how full its connection (NAT) table is and which address uses it most, broadband line counters, and its event log sorted into restarts, line or WAN drops and address renewals. For other makes it names the device and says where its log is (TP-Link Deco, Netgear/Orbi, ASUS, eero, Google/Nest, Xfinity, Verizon, UniFi, Spectrum, ARRIS/Motorola modems, FRITZ!Box, Linksys, OpenWrt). Read-only.

## 1.8.0 - 2026-12-01

- Network health: **notifications** from the drop monitor, each switched on separately on the monitor card (both off until you tick them). **Drops**: a notification when the internet has been down for 10 seconds and another when it is back, with how long and where; if the connection keeps flapping, they pause for 30 minutes and say so. **Patterns**: 3 or more drops in an hour, 20 or more short blips in an hour, or a drop right after heavy network activity (naming the app), each at most every 2 hours. **Send a test notification** shows one. They are ordinary Windows notifications, so Do not disturb and Settings > System > Notifications apply.

## 1.7.0 - 2026-12-01

- Network health: **Stress tests**. **Bufferbloat test** downloads and then uploads as fast as possible for 10 seconds each (Cloudflare's speed test) while pinging, and grades how much slower the connection answers when full (A+ to F), with the speeds and how to set SQM / smart queueing in the router. **Connection burst test** opens 250 to 2,000 connections within 5 seconds, like a browser restoring many tabs, holds them 15 seconds and says whether the router and the internet kept answering, and if not, which one gave up.

## 1.6.0 - 2026-12-01

- Network health: **Double NAT check**. Check my network now traces the first routers on the way to the internet and warns when two routers in your home both translate addresses (typically the provider's modem-router plus your own). That doubles the connection tables that can overflow when many connections open at once, and breaks port forwarding and UPnP. It explains the fix (bridge mode or IP passthrough on the provider's gateway, or access point mode on your own router). It also asks your router for its own internet address (UPnP, read-only): a public address means no double NAT even when a provider's gateway in IP passthrough still shows up on the way, and a private one confirms it. Carrier-grade NAT at the provider is noted too.
- **Short blips**: the drop monitor already noticed 1 or 2 second losses that are too short to count as drops. The drop report now counts them per hour and per day, says whether the router missed too (this PC or Wi-Fi) or kept answering (modem or provider), and the activity chart has a blips lane. The overview also gives the share of the monitor's tests the internet answered.
- **Before and after**: **Mark a change…** on the monitor card notes something you changed, with the time you changed it. The drop report compares drops a day, blips an hour, online time and typical answer time before and after each of your three latest marks, and the chart shows marks as dashed lines. Also `--network-mark "what changed" [--at "<date time>"]`.

## 1.5.0 - 2026-12-01

- Network health: the drop monitor now also records **network activity**. Every 5 seconds it counts each app's connections (TCP connections and UDP sockets, which browsers use for HTTP/3) and the new connections each app made, plus the PC's download and upload speed. Per-app connection counts need no administrator rights. Per-app data amounts would need an administrator-only Windows trace, so speed is for the whole PC.
- **Drops after heavy activity**: each drop keeps what happened in the minutes before it. A drop is flagged when the 2 minutes before it had far more new connections than usual for this PC (at least 150 and 4 times the hour's usual), or the 30 seconds before it had a download or upload far above usual. The drop report names the busiest app, notes which app keeps showing up before drops, and explains the likely cause. For example, hundreds of browser tabs opening at once can overflow a router's connection table.
- **Network activity chart** in the drop report: download speed and new connections per app (the five busiest in their own colours), with drops marked in red. Hover for the numbers. **Just before each drop** shows a 5-second chart of the 3 minutes before each recent drop.
- A copy of Tweak Bench run with a private data folder (as tests and scratch builds do) now runs its own monitor instead of being blocked by, or stopping, the real one.

## 1.4.0 - 2026-12-01

- New: **Network health** (under Tools). **Check my network** takes about 15 seconds and tests each step to the internet separately, so a problem can be pinned to one of them, with what to do:
  - **This PC's connection**: the adapter in use, its link speed (a cable stuck at 100 Mbps is pointed out), packet errors during the test, and VPNs or second connections.
  - **Wi-Fi**: signal strength, band (2.4, 5 or 6 GHz), channel, standard and link rate, how many other networks share the channel, and whether your router also offers the network on 5 GHz. Read with Windows' Wi-Fi API, so it works in every display language; since Windows 11 24H2 this needs location access for desktop apps (the page says how).
  - **Router**, **Internet** (1.1.1.1 and 8.8.8.8) and **DNS**: losses, typical and worst answer times, spikes and jitter. DNS servers are asked directly, so the Windows cache cannot hide a failure. Windows' own connection test page shows sign-in pages (hotel or guest Wi-Fi) and filtering proxies.
  - **Where the trouble is**: one verdict (this PC or Wi-Fi, the router, the modem or provider, or DNS), and a router that ignores pings is not mistaken for a fault.
  - **Recent drops**: Windows' records from the last 7 days of Wi-Fi disconnects (with Windows' reason, leaving out sleep, shutdown and your own disconnects), cable link loss, adapter resets, DNS timeouts, IP address conflicts and failed DHCP.
- **Drop monitor**: switch it on and it checks the router and the internet every second and DNS every 30 seconds, in the background, without a window or administrator rights, also while Tweak Bench is closed (it starts when you sign in). Every drop is logged with its length and where it happened: this PC's Wi-Fi or cable, the Wi-Fi link to the router, the router, or the modem and internet provider. Slow spells (with whether the delay was before or beyond the router) and DNS failures are logged too; one- or two-second blips and sleep are not counted as drops. **Show drop report** sums it up for the last 24 hours, 7 or 30 days: time online, drops by cause with advice, and every event with its time, to give to your provider. The log stays on this PC (`logs\network`, minutes kept 35 days, drops 180 days).
- Command line: `--network-check [file]`, `--network-report [--days N] [file]`.

## 1.3.0 - 2026-11-23

- New: **Diagnostics** (under Tools). **Run diagnostic** checks the PC in about a minute and explains each result in plain words, with what to do:
  - **Graphics card**: whether Windows reports the card working (code 43 and other device errors), the driver's age, and for NVIDIA cards the temperature, power, clocks, hardware slowdowns and PCIe connection (from nvidia-smi). The last 30 days of logs are searched for driver resets and NVIDIA errors; Xid codes are named, and hardware-level ones (such as 79, "fell off the bus") are marked as problems.
  - **Memory**: a write-and-read-back pattern test of up to 2 GB, low-memory events, and a button for the full Windows Memory Diagnostic.
  - **Processor**: 30 seconds of full load on every thread, checking every answer, and whether it slowed down under load; firmware slowdowns from the logs.
  - **Drives**: Windows' health status, plus wear, temperature and uncorrected read errors where Windows reports them (administrator), disk errors and nearly full drives.
  - **Battery** (laptops): how much of its original charge it still holds, and its charge cycles.
  - **Devices**: devices with a driver problem. **Stability**: blue screens, freezes, stops without a shutdown, hardware (WHEA) errors and overheating shutdowns.
- **Watch while you play**: samples an NVIDIA card every second for 2 to 20 minutes while a game or benchmark runs, then reports its worst temperature, slowdowns, the PCIe connection under load, lost contact with the card and driver resets during the watch. A failing card often looks fine when idle.
- **Copy report** copies the results as text. Nothing on the PC is changed. Command line: `--diagnose [--quick] [--watch SECONDS] [file]`.

## 1.2.1 - 2026-11-15

- **Ask me before installing updates** is now the recommended way to avoid surprise restarts, and the highlighted card on Start here. Windows downloads updates and waits for you to install them, so it does not restart for them on its own. Its notes now say what still happens: once you install, Windows restarts outside your active hours unless you restart first; Defender definitions and Store apps still update by themselves; and at the end of a Windows version's support Windows starts the upgrade itself.
- **Stop automatic restarts for updates** is renamed **Install updates at 3 AM and ask Windows not to restart** and is no longer recommended. Windows 11 does not always honour its "do not restart while signed in" part: on a test PC, Windows Update restarted at the 3 AM install time with the user signed in. It changes the same settings as before, so history, undo and profiles keep working. Turning on "Ask me before installing updates" turns it off.
- Event viewer: advice about restarts Windows Update chose now depends on how the PC is set. With the old setting on, it says Windows did not do as asked and points to "Ask me before installing updates".
- Event viewer: a restart that did not come back now names both places the PC can stall (the restart itself, or the BIOS/UEFI start-up), since Windows cannot see which. Gaps between problems are counted in calendar days. A blue screen no longer claims how long the restart took.
- Event viewer: crashes of test, probe and development programs (names ending in Tests, Checks, Probe and similar, or run from a build folder) are one note under "Smaller things". Store app updates that failed weeks ago are only for information and show the app's name, with Store advice.
- Copy report and `--event-report` list only real problems under "What matters"; minor notes follow as one line each under "Smaller things".
- Event viewer: a Windows upgrade started from Setup (an ISO or the Media Creation Tool) gets the same longer restart limits as Windows Update and says an upgrade was installing. A failed Defender definition update is cleared by a later one that installed. On Windows Home, restart advice points to active hours and pausing updates (Home has no "Ask me before installing updates"). The headline names the stuck restart even when another item sorts first.

## 1.2.0 - 2026-11-14

- New: **Event viewer** (under Tools). It reads the Windows System and Application logs and explains them in plain words. Reading the logs changes nothing and needs no administrator rights.
- **What matters** shows only real problems, most serious first, each with what happened, the likely cause, what you can do and the events behind it: blue screen crashes (with the stop code explained), freezes ended with the power button, stops without a shutdown, restarts that did not come back, graphics driver resets, hardware (WHEA), disk and file system errors, apps and services that keep crashing, failed updates and low memory. Crashes while Windows was closing apps anyway, one-off app crashes and restarts Windows Update did by itself are listed separately under "Smaller things".
- A restart that did not come back is pinned down with Windows' start-up check and start-up numbers: they tell a PC stuck in its own start-up (BIOS/UEFI) apart from Windows getting stuck while starting. The PC's own start-up time is compared with its usual time, a second Windows Update restart and the update it installed are named, and a clock reset at start-up is pointed out. Windows Update restarts get longer limits, because installing updates can take a while.
- Advice uses this PC's facts: the motherboard and BIOS version with its age, and whether the memory runs faster than its standard speed (an EXPO/XMP profile).
- Also found: overheating shutdowns, fatal and corrected hardware errors (with PCI Express advice), black-screen reports Windows captures (for example when the power button is held), crashes of the Windows desktop (dwm.exe, explorer.exe), memory test results, crash details that could not be saved, a nearly full drive, and other events marked serious. Blue screens are explained per stop code (50 common codes), and 0x4E is told apart as memory or driver from its detail code.
- Crashes of one app minutes apart count as one burst, so a test run or a service that fails twice in a minute is not "worth a look". The page says when a log no longer reaches back to the start of the time range or was only read partly.
- **Start-ups and shutdowns** lists every start of Windows and how the run before it ended: restarted, shut down, stuck restart, blue screen, froze or stopped.
- **All events** lists every warning and error (information events on request) with a plain-English title, how much it matters, its explanation and Windows' own text, with filters and search. Routine noise such as DCOM 10016 is marked "Usually harmless" and hidden by default.
- **Copy report** copies the findings as text. **Windows Event Viewer** opens the classic tool. Time ranges: 24 hours, 3 days, 7 days or 30 days.
- Command line: `--event-report [--days N] [file]` writes the same report (read-only).

## 1.1.0 - 2026-11-11

- New: **Notification pop-ups** on the System & desktop page. Windows always shows notification pop-ups in the bottom-right corner of your main screen. Tweak Bench can now put them at any spot on any screen: use a quick spot (top left, top centre, top right, bottom left, bottom centre, bottom right) or drag a card to exactly where you want it.
- A small helper, **Tweak Bench Notifications**, does the moving. It runs quietly in the background without administrator rights and starts when you sign in. Turn the option off and it is removed from sign-in and stopped, and Windows places pop-ups itself again; nothing in Windows is changed.
- A **Send a test notification** button shows a sample pop-up so you can see the spot. It also learns the pop-up's name for other display languages.
- Limits: a pop-up can flash in the corner for a moment before it moves; its see-through edge still catches clicks while it shows (a taller edge on a screen with other scaling than the main screen); pop-ups that apps draw themselves are not moved; and with Do Not Disturb on Windows shows no pop-ups at all. It works with the current Windows 11 design and may need an update if Windows changes it.

## 1.0.0 - 2026-11-11

- First release: Windows power-user tweaks explained in plain English, in the spirit of WinUtil but easy to follow.
- 118 tweaks in 8 categories (Windows Update, Privacy, Start/taskbar/search, File Explorer, Performance & gaming, System & desktop, Network, Background services). Every card shows its live state on this PC, a summary, why you might want it, its risk, when it takes effect and exactly what it changes.
- Headline tweak **Stop automatic restarts for updates**: updates keep installing automatically, but Windows is set not to restart the PC while you are signed in.
- Flip switches to stage changes, then **Review & apply** with an optional System Restore point. Presets: Recommended basics, Privacy, Gaming & performance, Clean & quiet desktop.
- **History** keeps the exact previous values of every change: undo one change or a whole batch. A change that fails part-way is rolled back. Profiles save and re-apply a setup; "My setup (automatic)" is kept current.
- Tools: Remove built-in apps, Install apps (winget, with update checks), Windows features (DISM), Repair & tools (SFC, DISM, Windows Update and network resets, temporary files, classic Windows tools) and a DNS chooser with undo.
- Never restarts the PC. Asks for administrator rights at start and works read-only for system-wide settings without them.
- Restart button, changelog, Export / import configuration (shared Configuration Transfer helper, app code TB), single instance, light and dark themes.
- Enrolled in the Daily App Installer Queue; the first installer is produced by the scheduled run.
