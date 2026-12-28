# Tweak Bench — design and build guide

Tweak Bench (app code **TB**) is a Windows power-user tweak app, in the spirit of Chris Titus Tech's WinUtil but
**easy to follow**. Source: `C:\dev\Windows`. Executable: `Tweak Bench.exe`. Data: `%LOCALAPPDATA%\Tweak Bench\data`.
Install folder (installer queue): `%LOCALAPPDATA%\Programs\Tweak Bench`. .NET Framework 4.8 WPF, compiled by Roslyn
(`C:\dev\Toolchains\VS2022\MSBuild\Current\Bin\Roslyn\csc.exe`, `-langversion:latest`) through `Build.ps1`. No NuGet, no extra DLLs:
one self-contained exe plus the shared `Configuration Transfer.exe` helper.

This file is a development guide; it is not shipped.

## Why WinUtil is hard to follow, and what Tweak Bench does instead

| WinUtil problem | Tweak Bench answer |
| --- | --- |
| A wall of terse checkboxes | One card per tweak: plain-English title, one-sentence summary, a "why" line, risk badge |
| No idea what is already set | Live status on every card ("On", "Off", "Partly on", "Not available here") read from the PC |
| "Run Tweaks" vs "Undo Selected" is confusing | Flip switches to say what you want, then **Review & apply** shows exactly what will change |
| Undo restores generic defaults | **History** restores recorded values for eligible tweaks individually or by batch. Undo can overwrite newer changes. |
| Unclear what needs admin / restart | Shield marker for admin-only tweaks; "takes effect after…" note; Tweak Bench never restarts the PC |
| Technical details hidden or missing | "What it changes" expander lists every registry value / service / task with its current value |

## Hard rules (for everyone building this)

1. **Never change the real PC while developing or testing.** Read-only queries only (`reg query`, `Get-ItemProperty`,
   `Get-Service`, `schtasks /query`, `powercfg /q`, `Get-AppxPackage`, `winget list/show/search`, `Get-DnsClientServerAddress`).
   Do not run the app's apply/undo paths against `RealSystem`, do not run SFC/DISM repairs, winget installs, AppX removals,
   `sc config`, `reg add`, `netsh` changes or restore points. Tests use `MemorySystem` and a temp data folder only.
2. Never build or run an installer, and never edit `C:\dev\App Maintenance\Installers`. The 4:00 AM queue builds installers.
3. Never stop or restart running apps, Explorer or the PC.
4. Compile with `powershell -NoProfile -ExecutionPolicy Bypass -File C:\dev\Windows\Build.ps1 -OutputDirectory <your private scratch folder>`
   (add `-Test` for tests). Never build into `C:\dev\Windows` itself while other agents work. Errors in files you do not own are
   other agents' work in progress; your files must compile cleanly.
5. Only edit the files you own (see the ownership table). If you need a small API addition in a file you do not own,
   put it in your own file (extension methods, partial classes) and mention it in your final report.
6. C# style: `-langversion:latest` is fine, but keep it plain: no `dynamic` outside `RealSystem`, no reflection tricks. Messages to the
   user are short, plain English, no jargon in titles. Never use "simply"/"just".

## Storage Lens

The `storage` page lives in `src\App\Pages\Storage{Page,Views,Actions}.cs` with the Lens row templates in MainWindow.xaml. `src\Tools\Lens*.cs` contains the scanner, review rules, evidence readers, drive and app inventory and cleanup backend. The scanner and evidence readers never authorize deletion. Do not restore the old age-only Temp remover. Preview is a single-use list of individual files. There is no persisted deletion queue or history undo for permanent removal. The independent desktop Storage Lens project stays separate.

## Architecture

```
src\Core      engine and contracts (no WPF): Model, Changes, ISystem, Catalog, Engine, History, Storage, ProcessRunner,
              RealSystem, MemorySystem, RestorePoint, SystemInfo, Audit
src\Catalog   the tweaks, one file per category (partial methods of Catalog)
src\Notify    notification pop-up positioning (no WPF; compiled into the app, the helper and the tests)
src\Tools     non-UI logic for the tool pages: built-in apps, winget catalog, Windows features, repair tasks, DNS, legacy panels,
              event log reading, explanations and analysis (Event*.cs)
helper        entry point of Tweak Bench Notifications.exe (outside src so the app build sees one Main)
src\App       WPF shell and pages (excluded from the test build)
tests         headless tests (TestRunner.cs finds every static class named *Tests with `public static void Run(T t)`)
```

Key contracts (already written — read them before coding): `src\Core\Model.cs` (Tweak, Change, Snapshot, enums),
`src\Core\Changes.cs` (RegValue, ServiceStart, TaskState, PowerValue, CustomChange and the `Reg`, `Svc`, `Sched`, `Power`, `Custom`
factories), `src\Core\ISystem.cs`, `src\Core\Engine.cs` (Status, Apply with rollback, Undo, profiles), `src\Core\History.cs`,
`src\Core\Storage.cs` (Paths, Json, AtomicFile, AppSettings), `src\Core\ProcessRunner.cs`, `src\App\UiContext.cs` (UiContext, PageBase),
`src\App\Ui.cs` (UI helpers, OutputConsole), `tests\TestRunner.cs`.

### Platform API (written by the Platform agent; UI and Tools code against exactly these signatures)

All in namespace `TweakBench.Core`, files under `src\Core`:

```csharp
public sealed class RealSystem : ISystem { public RealSystem(); }                 // talks to Windows (64-bit registry view)
public sealed class MemorySystem : ISystem                                         // in-memory; never touches the PC
{
    public MemorySystem(int build = 26300, string edition = "Professional", bool elevated = true);
    public static MemorySystem Demo();                // seeded with a realistic mix of on/off states for screenshots
    public List<string> Commands { get; }             // every Run() call as "file args"
    public Func<string, string, ProcessResult> RunHandler;   // optional fake for Run(file, args)
    public bool FailWrites;                           // tests: every write throws UnauthorizedAccessException
    public void AddService(string name, StartMode start, bool running, string displayName = null);
    public void AddTask(string path, bool enabled);
}
public sealed class RestorePointResult { public bool Ok; public string Message; }
public static class RestorePoint { public static RestorePointResult Create(ISystem sys, string description); }   // admin; runs PowerShell via sys.Run
public sealed class SystemInfo
{
    public string ProductName, DisplayVersion, Edition, ComputerName, UserName;   // ProductName says "Windows 11" on build >= 22000
    public int Build, Ubr; public bool IsElevated, ElevatedAsOtherUser;
    public TimeSpan Uptime; public DateTime LastBoot;
    public bool RestartPending; public List<string> RestartPendingReasons;
    public static SystemInfo Read(ISystem sys);
}
public static class Audit { public static void Write(ISystem sys, TextWriter w); }   // read-only status of every tweak
public static class ExplorerShell { public static bool Restart(out string message); }  // restarts File Explorer as the signed-in user (not elevated)
public static class AutoProfile                                                     // keeps profiles\My setup (automatic).json current
{
    public const string Name = "My setup (automatic)";
    public static void Update(Engine engine, ProfileStore profiles);   // every tweak this PC's history touched, with its current on/off state; never throws
}
```

### File ownership

| Owner | Files |
| --- | --- |
| Lead (already written) | `src\Core\{Model,Changes,ISystem,Catalog,Engine,History,Storage,ProcessRunner}.cs`, `src\App\{UiContext,Ui,AppIdentity,Release}.cs`, `tests\TestRunner.cs`, `Build.ps1`, `app.manifest`, `DESIGN.md` |
| Catalog: update | `src\Catalog\Update.cs` |
| Catalog: privacy | `src\Catalog\Privacy.cs` |
| Catalog: start & explorer | `src\Catalog\StartTaskbar.cs`, `src\Catalog\Explorer.cs` |
| Catalog: performance & system | `src\Catalog\Performance.cs`, `src\Catalog\SystemDesktop.cs`, `src\Catalog\Network.cs`, `src\Catalog\Services.cs` |
| Platform | `src\Core\{RealSystem,MemorySystem,RestorePoint,SystemInfo,Audit,ExplorerShell,AutoProfile}.cs`, `tests\EngineTests.cs`, `tests\CatalogTests.cs`, `tests\StorageTests.cs`, `tests\Test.ps1` |
| UI | `MainWindow.xaml`, `src\App\{Program,Theme,MainWindow,TweakCard,CategoryPage,SearchPage,StartPage,HistoryPage,ReviewDialog,SettingsDialog,ChangelogWindow,Render}.cs`, `src\App\Pages\` except the tool pages |
| Tools | `src\Tools\*.cs`, `src\App\Pages\{AppsPage,InstallPage,FeaturesPage,RepairPage,DnsPanel,EventsPage,DiagnosticsPage,NetworkHealthPage}.cs`, `tests\ToolsTests.cs`, `tests\EventTests.cs`, `tests\DiagnosticsTests.cs`, `tests\NetworkTests.cs` |
| Enrollment | `C:\dev\App Maintenance\…`, `C:\dev\App Management\…`, `assets\TB.ico`, `assets\TB.png`, `tools\Make-Icon.ps1` |

## Catalog authoring (src\Catalog\*.cs)

Each file implements one partial method, for example:

```csharp
namespace TweakBench.Core
{
    public static partial class Catalog
    {
        static partial void AddExplorer(List<Tweak> list)
        {
            // Source: https://learn.microsoft.com/... (or a well-known, verifiable reference)
            list.Add(new Tweak
            {
                Id = "explorer.show-extensions", Category = "explorer",
                Title = "Show file extensions",
                Summary = "File names show their type at the end, like report.pdf or setup.exe.",
                Why = "You can tell a document from a program at a glance, which also makes disguised malware (invoice.pdf.exe) easy to spot.",
                Recommended = true, Presets = new[] { "basics" }, TakesEffect = Takes.Immediately,
                Changes = { Reg.Dword(Hive.User, Reg.ExplorerAdvanced, "HideFileExt", 0, windowsDefault: 1).WhenMissing(1u) },
            });
        }
    }
}
```

Rules:

- **Accuracy first.** Every registry path, value name, type and value must be correct for current Windows 11 (this PC is
  Windows 11 Pro 26H2, build 26300). Put a `// Source:` comment with a Microsoft Learn / ADMX / well-known reference URL above each
  tweak. Verify paths against this PC read-only (`reg query`). When unsure, leave the tweak out rather than guess.
- No placebo tweaks (no "speed up internet" myths, no `NetworkThrottlingIndex`, no "disable Nagle" for everyone). No tweaks that
  weaken security: never disable Defender, SmartScreen, UAC, the firewall, Windows Update entirely, VBS/Memory Integrity, or
  Spectre mitigations. Never delete user files.
- Ids are permanent: `"<category>.<kebab-name>"`. Category ids: `update`, `privacy`, `start`, `explorer`, `performance`, `system`,
  `network`, `services`.
- Title says what "on" means, positively phrased ("Hide the Widgets button", "Show file extensions"). Summary: one sentence of what
  happens. Why: who wants it and the trade-off. `Caution` only for real downsides. `OffMeans` when the default is not obvious.
- `Risk`: Safe (no downside for most people), Moderate (some people will miss it), Advanced (can break a feature/app; hidden unless
  "Show advanced tweaks" is on). An Advanced tweak cannot be Recommended.
- `Recommended = true` only for changes that are right for nearly everyone (implies the "basics" preset). Other presets:
  `privacy`, `gaming`, `clean`.
- `TakesEffect`: `Immediately`, `ExplorerRestart` (taskbar/Start/Explorer view changes that need Explorer restarted), `SignOut`,
  `PcRestart`.
- `windowsDefault`: give the explicit Windows default for settings that exist on a clean install (HKCU Explorer values);
  leave it null for policy values (`SOFTWARE\Policies\...`), which restore by deletion. Use `.WhenMissing(x)` when an absent
  value behaves like `x`.
- HKCU (`Hive.User`) changes do not need administrator rights; HKLM, services, tasks, power and commands do.
- Policies that only work on Enterprise/Education: set `NotApplicable = sys => sys.Edition == "Professional" ... ? null : "..."`
  or leave them out. Use `MinBuild = 22000` for Windows 11-only tweaks.
- Services: `Svc.Start("DiagTrack", StartMode.Disabled, StartMode.Automatic)`. Tasks: `Sched.Disable(@"\Microsoft\Windows\...\Name")`.
  Prefer Manual over Disabled for anything another feature might start.
- `CustomChange` for commands (powercfg, netsh, bcdedit, dism): use `Custom.Make(...)` and `Custom.Must(sys, file, args)` so all
  commands go through `ISystem.Run`. `Check` must be read-only and fast (it runs on every refresh).
- Mutually exclusive alternatives share an `ExclusiveGroup`.

## UI (src\App)

Look: a calm, modern Windows 11 style. Reuse the proven code-built WPF approach from `C:\dev\Anvil Aide` (`MainWindow.xaml` style
block, `src\App\Theme.cs`, `src\App\Ui.cs`): theme brushes as `DynamicResource`, light/dark following Windows. Accent is Windows blue.

Palette (Dark / Light): Bg #111318/#F3F5F8, Card #1A1D24/#FFFFFF, Card2 #22262F/#F6F8FB, Input #15181E/#FFFFFF, Border #2E333D/#D9DEE6,
Text #E8EAED/#1B1F27, Muted #A0A7B4/#5B6575, Accent #4CA8FF/#0A64C8, AccentFg #0B1220/#FFFFFF, AccentText #6CB8FF/#0A5BB5,
BtnBg #2A2F3A/#E8ECF2, Good #6CCB8A/#1E7D3C, GoodBg #1B3326/#E2F3E7, Warn #F0B44C/#8A5A00, WarnBg #3A2E14/#FFF2D6,
Bad #FF8A80/#B3261E, BadBg #45201E/#FBE4E1, Info #7FB7FF/#0A5BB5, InfoBg #1B2A40/#E4EEFB, Selected #243246/#E3ECF8.

Window (default 1280×840, min 980×640):

- **Sidebar** (≈250 px): app icon + "Tweak Bench" + version; a search box ("Search all tweaks"); nav: **Start here**; "TWEAKS":
  the 8 categories (with a small count of pending changes); "TOOLS": Remove built-in apps, Install apps, Windows features, Repair &
  tools; **History**. Bottom: administrator status chip, a visible **Restart** button, and a "⋯" menu with Changelog, Export /
  import configuration, Settings.
- **Admin banner** when not elevated: "Running without administrator rights. You can change your own settings; system-wide ones
  are read-only." [Run as administrator].
- **Page header**: title, one-line subtitle, and on category pages: "Select recommended" and a "Show advanced tweaks" switch.
- **Tweak card** (`TweakCard`): title (semibold) + badges (Recommended, Moderate/Advanced, shield "Admin" when not elevated);
  summary; "Why: …" muted; caution note (Warn); a status pill (On = Good, Off = Muted, Partly on = Warn, Not available = Muted with
  reason, Unknown); a **switch** showing the *desired* state. Flipping the switch stages a change (card shows "Will turn on/off"
  and a highlight); flipping back un-stages it. Disabled switch + tooltip when unavailable or when it needs admin and the app is
  not elevated. "What it changes ▸" expander lists each `Change.Describe()` with "now: " + `DescribeCurrent()`. Effect note:
  "Takes effect after restarting File Explorer / signing out / restarting the PC". "Turned on by Tweak Bench — off restores your
  previous values" when `HasUndo`.
- **Pending bar** (bottom of the content, only when something is staged): "N changes ready" [Discard] [Review & apply].
- **Review dialog**: every staged item ("Turn on: …" / "Turn off: …") with its risk and effect, a checkbox to drop items,
  "Create a restore point first" (default from settings; needs admin), [Apply N changes] / [Cancel]. Applying runs on a background
  thread with progress; then a results list (✓ done / – skipped with reason / ✗ failed with message) and follow-ups:
  [Restart File Explorer now] when needed, "Restart your PC when convenient — Tweak Bench never restarts it for you" when needed.
- **Start here**: welcome + 3-step "how it works"; a highlighted card for **"Ask me before installing updates"**
  (tweak `update.notify-before-install`, AUOptions 3; since 1.2.1. It was `update.no-auto-restart` before, whose "no restart while
  signed in" policy Windows 11 did not honour on a test PC, so that tweak is now worded as a request and not recommended) with its status and a one-click "Review & apply"; the 4 preset cards (title, blurb, "N changes to
  make", [Review]); a "This PC" summary (Windows edition/version/build, uptime, administrator status, restart pending); quick
  actions (Create restore point, Restart File Explorer, Open History).
- **Search results** page across all categories.
- **History**: batches newest first (time, label, items with ✓/✗, "Undo" per entry when `Engine.CannotUndo` is null, "Undo this
  batch"), entry details (each snapshot's What / Was). **Profiles**: "Save my current setup as a profile…", list with
  [Review & apply] [Export…] [Delete], [Import profile…].
- **Settings dialog**: theme (Auto/Light/Dark), create restore point before applying, ask for administrator rights at start,
  show advanced tweaks.
- Status line at the very bottom.

Behaviour:

- Startup (`Program.cs`): `--version` / `--changelog` print and exit. `--audit [file]` prints `Audit.Write` (read-only) and exits.
  `--render <folder> [--theme light|dark]` = demo mode (MemorySystem.Demo(), temp data folder) that renders every page to PNG and
  exits; it never touches the real PC. Otherwise: single-instance mutex `Local\TweakBench.App` (an `UnauthorizedAccessException`
  opening it means an elevated copy owns it: treat as "already running"); bring an existing window forward and exit;
  refuse while Configuration Transfer is open (`SingleInstance.TransferWindowOpen()`). If not elevated and `Settings.AskForAdmin`
  and no `--no-elevate`/`--restart-after`: release the mutex, start itself with `Verb = "runas"` and `--elevated-after <pid> <ticks>`,
  and exit; if the user declines the UAC prompt (Win32Exception 1223), continue without admin. `--elevated-after` /
  `--restart-after` call `AppShared.AppRestart.WaitForParent` before taking the mutex.
- **Restart** button: refuses while `UiContext.IsBusy` (says what is running); otherwise every page's `SavePending()`, settings
  saved, `AppRestart.Prepare()` (keeps the same elevation), close. Never runs an installer.
- **Run as administrator**: same save, then `runas` with `--elevated-after`; on decline stay open.
- **Export / import configuration**: confirm that Tweak Bench will close, save, start
  `ConfigurationTransfer.Start(ConfigurationTransfer.Find(appFolder, true), appFolder, Paths.Data, true)`, close.
- **Changelog** window shows `AppShared.ReleaseNotes.Read()` with the version in the title.
- Missing or unreadable settings use `AppSettings.NewProfile()` without an elevation request. Existing files retain their
  choice. A legacy file missing the field keeps the earlier default. The banner permits a later switch to administrator.
- **Safety, privacy and support** in the menu and Start page offers a local preview and copy only. Its typed summary
  permits the app version, installation type, Windows build and current access level. Keep personal data and logs out.
- **History → Save snapshot…** reads current catalog states into a new file only. This is a comparison artifact,
  with no import function, automatic submission, raw setting values, system names or pending choices.
- Staged selections (`Settings.PendingOn/PendingOff/PendingInstall/PendingRemove`) are restored after Restart / elevation.
- After every batch and every undo call `AutoProfile.Update(ctx.Engine, ctx.Profiles)`, so a restored configuration on a new PC
  has "My setup (automatic)" ready to review & apply (Windows settings themselves are not copied by Export / import).
- Status reads can be slow (services, tasks, powercfg): compute statuses on a background thread and update cards when ready.

## Tools (src\Tools + src\App\Pages)

- **Remove built-in apps** (`AppsPage`): curated list of removable inbox/Store apps (friendly name, what it is, "safe to remove"
  note), installed status from `Get-AppxPackage` (current user), select → confirm → `Remove-AppxPackage` for the current user;
  optional "also stop it being installed for new user accounts" (`Remove-AppxProvisionedPackage -Online`, admin). Never offer
  frameworks, the Store, App Installer (winget), Windows Security, Settings, Edge, Shell/system packages. Reinstall hint: Microsoft Store.
- **Install apps** (`InstallPage`): curated winget catalog (browsers, utilities, development, media, gaming, communication, office)
  with verified winget ids; installed status from `winget export` (or `winget list`); select → install one by one with live output;
  "Check for updates" (`winget upgrade`) and "Update everything" (`winget upgrade --all`). Missing winget → explain App Installer.
- **Windows features** (`FeaturesPage`): curated optional features (Windows Sandbox, Hyper-V, Virtual Machine Platform, WSL,
  .NET 3.5, Telnet client, SMB 1.0 (recommend off), legacy Media Player, NFS client, PowerShell 2.0 (recommend off)…) with state and
  enable/disable via DISM `/norestart`. Exit code 3010 = done, restart needed. Never restart.
- **Repair & tools** (`RepairPage`): System File Checker, DISM RestoreHealth, component store cleanup, reset Windows Update
  components, reset network stack, flush DNS, review temporary files in Storage Lens, create restore point, restart Explorer, open
  Windows Update settings; a grid of classic Control Panel tools (Control Panel, Network Connections, Power Options, Sound, System
  Properties, Programs and Features, Device Manager, Disk Management, Services, Event Viewer, Task Scheduler, Registry Editor,
  User Accounts (netplwiz), Environment Variables, …). Long tools stream into an `OutputConsole` with a Stop button. Confirm
  before anything that resets or deletes.
- **DNS** (`DnsPanel`, top of the Network page): current DNS per active adapter; choose Automatic (DHCP), Cloudflare, Cloudflare
  malware blocking, Google, Quad9, AdGuard, OpenDNS; apply to all active adapters (admin) and keep the previous servers so the
  change can be undone.

## Event viewer (src\Tools\Event*.cs, src\App\Pages\EventsPage.cs)

Read-only; never writes to or clears a log. System and Application logs need no administrator rights.

- **Reader** (`EventLogs.cs`): `EventLogReader` with an XPath query per log, newest first. The analysis read takes levels 1-3 plus
  the key information events in `EventLogSource.KeyInformation` (Kernel-General 12/13, Kernel-Power 41/42/107/109, Kernel-Boot 20/27,
  EventLog 6005/6006/6008, User32 1074/1076, Power-Troubleshooter 1, WindowsUpdateClient 19/20, WER-SystemErrorReporting 1001) with
  each event's data fields (`ToXml`); at most `EventsLimits.AnalysisPerLog` per log. "All events" with Information ticked does a
  second read of every level without data fields (`EventsLimits.AllPerLog`). Messages lose Windows' invisible direction marks.
- **Knowledge** (`EventKnowledge.cs`): rules keyed by provider + id give a plain title, meaning, advice, topic and importance
  (Serious, Worth a look, For your information, Usually harmless; unknown events are "Not explained" and keep Windows' first line
  as the title). Also the stop-code table (0x1000xxxx = 0xxxxx), `Requester` (who asked for a restart, from 1074 param1) and live
  kernel event codes.
- **Analysis** (`EventAnalysis.cs`, pure and unit-tested): walks events in time order. Each Kernel-General 12 is a start; Kernel-Power
  41 / EventLog 6008 / BugCheck 1001 within 10 minutes after it make it a blue screen (stop code), a freeze (power button time) or a
  stop without shutdown, with the 6008 time (its binary SYSTEMTIME, language-free) as the last time Windows was seen working; a 41
  with no start in range is still reported. Otherwise the previous Kernel-General 13 (or 6006) plus 1074 / 109 (ShutdownActionType
  5 = restart) say how it ended; a restart whose 13 -> 12 gap is 4+ / 10+ / 30+ minutes is slow / stuck / serious (20 / 60 / 120 for
  Windows Update restarts). Kernel-Boot 20 refines a stuck restart: LastBootGood false = Windows began starting and did not finish;
  LastBootId one higher than the previous start = no start recorded in between (most likely stalled in firmware). Kernel-Boot 30
  (LoadOSImageStart) is the firmware time, compared with the median; a Kernel-General 1 clock jump of 2+ minutes at start-up is
  noted. The stuck-restart text is worded as a best guess. Repeated problems are grouped (thermal, WHEA fatal/corrected, graphics:
  Display 4101 count, else live kernel reports grouped by 30 s, plus black-screen reports; disk; one per crashing app or service
  with 10-minute bursts; .NET 1026 duplicates of Application Error 1000 dropped; failed updates not installed since; update check
  failures; low memory; then any other event the knowledge marks Serious or Worth a look). Crashes within 3 minutes before a
  shutdown count as harmless. Another memory/hardware problem within 7 days is mentioned as possibly related. `PcFacts` (registry
  + WMI, read-only) adds the board, BIOS age and memory speed to the advice. `EventReport.Text` is the copyable report.
- **Page**: "What matters" (headline, Needs attention cards, collapsed Smaller things, Start-ups and shutdowns) and "All events"
  (level/log/harmless filters, search, 100 rows at a time, Details with explanation and Windows' text). Demo mode uses
  `EventSamples.Demo`. `--event-report [--days N] [file]` prints the report for this PC.

## Network health (src\Tools\Network*.cs, src\App\Pages\NetworkHealthPage.cs)

Read-only towards Windows; the monitor writes only its own files under `logs\network` and its HKCU Run value.

- **Probes** (`NetworkProbe.cs`): the active path is the adapter `GetBestInterface(1.1.1.1)` names (fallback: the first connected
  adapter with an IPv4 gateway), with its gateway, DNS servers, speed, VPN look and other connected adapters. Wi-Fi comes from the
  Native Wi-Fi API (`wlanapi.dll`: current connection, channel, RSSI and the cached BSS list for the exact frequency, neighbours on
  the channel and a same-name network on another band), never from `netsh` text, which is translated. Since 24H2 Windows answers
  `ERROR_ACCESS_DENIED` without location consent for desktop apps: reported as `NeedsLocation`, not as an error. Pings use
  `System.Net.NetworkInformation.Ping`; DNS is a hand-built A query over UDP to each server (rcode 0 or 3 = working); the web test is
  Windows' NCSI page (`http://www.msftconnecttest.com/connecttest.txt` = "Microsoft Connect Test"; anything else = portal/proxy).
- **Check** (`NetworkCheck.cs`): 40 pings at 250 ms to the router, 1.1.1.1 and 8.8.8.8 in parallel with the DNS and web tests; then
  `Judge` (pure) makes the checks and puts "Where the trouble is" first: router silent + nothing works = local; router answers +
  internet silent = modem/provider; a router that ignores pings while the internet works is Info, not a fault. Wi-Fi thresholds:
  -67 dBm good, -75 fair, below = problem. `NetEvents` reads WLAN-AutoConfig 8001/8003 and NetworkProfile 10000/10001 (Operational
  logs) and from System: DNS-Client 1014, Tcpip 4199, Dhcp-Client 1001, NDIS 10400, any level 2/3 event 27 whose text says the link
  is down, plus Kernel-Power 42/107 and Kernel-General 12/13 to drop disconnects within 2 minutes of sleep, shutdown or start, and
  8003s the user caused (ReasonCode 1).
- **Monitor** (`NetworkMonitor.cs`): `--net-monitor` in `Program.Main` runs `NetMonitor.Run` before the app's instance mutex: mutex
  `Local\TweakBench.NetworkMonitor`, manual-reset quit event `Local\TweakBench.NetworkMonitor.Quit` (ACL for the same user, so an
  elevated app can stop it), Run value `Tweak Bench Network Monitor` = `"<exe>" --net-monitor`, started through `NormalRights.Start`.
  `NetMonitorControl.Sync` mirrors the notification helper (replaces a monitor of another version or path). The setting is
  `AppSettings.NetworkMonitor`; `NetworkHealthPage.EnsureOnStart` restores it after Export / import. `DropDetector` (pure, unit-tested)
  turns one-second samples into drops (3 s with no internet answer; ends after 2 good seconds), slow spells (5 s above
  max(150 ms, 4x the median)) and DNS failures (2 failed tests in a row), with a 45 s grace after start and after a gap of 15+ s
  (sleep). Attribution: adapter down or Wi-Fi disconnected = pc; router answered at least half the time = provider; router silent =
  wifi-link (Wi-Fi) or router (cable); router never answered since the adapter came up = beyond-router. Files: `drops.jsonl` (one JSON
  per event, ISO times with offset), `minutes-<date>.jsonl` (samples, answers, blips, averages, signal), `status.json` (every 3 s).
  The installer must stop the monitor before replacing `Tweak Bench.exe` (signal the quit event, or end `Tweak Bench.exe --net-monitor`).
- **Activity** (`NetworkActivity.cs`): every 5 s `ActivityTracker` reads `GetExtendedTcpTable` (TCP_TABLE_OWNER_PID_ALL, IPv4 and
  IPv6; LISTEN and loopback left out) and `GetExtendedUdpTable` (UDP_TABLE_OWNER_PID) by owning process, which needs no administrator
  rights, and the adapter's byte counters. A connection is new when its key (pid, local, remote) was not in the previous read. Apps
  are process names (`NetActivity.FriendlyName`), so a browser's helper processes add up. Per-process bytes need the kernel network
  ETW provider (administrator), so traffic is the adapter total. The monitor keeps 65 minutes of samples in memory. Each finished
  minute gets `RxBytes/TxBytes/PeakRxBps/NewConns/OpenMax/Apps`, and each finished drop or slow spell gets a `DropActivity`
  (`NetActivity.Before`, pure): new connections in the 2 minutes before against the median 2-minute count over the hour before,
  download and upload in the 30 s before against the hour's median, the top apps, and a timeline from 3 minutes before to the end.
  Spike = new >= 150 and >= 4x usual, or rate >= 1 MB/s and >= 4x usual (with under 2 minutes of history: new >= 300).
  `ActivityChart` (App) draws download speed and new connections per app as two charts on one time axis, with drop bands and a hover
  tooltip. Theme brushes `Series1-5` and `SeriesOther` use the validated categorical order.
- **Double NAT** (`NetworkCheck.NatCheck`, pure): the check traces the first 5 hops to 1.1.1.1 (`NetProbe.TraceHops`, ping with TTL
  1..5, 3 tries each). Two or more leading private hops (10/8, 172.16/12, 192.168/16) that answer like a device in the home (within
  max(6 ms, hop 1 + 4 ms) on cable, max(15, hop 1 + 10) on Wi-Fi; a 10/172 hop must also be within hop 1 + 2 ms) = double NAT
  (Warning; "probably" unless the extra hops are 192.168). A 100.64/10 hop = carrier-grade NAT (Info). A far private hop is the
  provider's network (Good). The check also asks the router for its own WAN address over UPnP (`NetProbe.RouterWanAddress`: SSDP
  search answered by the gateway, device description, `GetExternalIPAddress` on WANIPConnection/WANPPPConnection; read-only). A
  public WAN address overrides the hops (a gateway in IP passthrough still shows up as hop 2: Good); a private one confirms double
  NAT; without UPnP the hops alone give "Probably double NAT" with a passthrough caveat. The demo shows a confirmed double NAT.
- **Gateway status** (`NetworkGateway.cs`): `GatewayReader.Targets` = the default gateway plus a private hop 2 (a provider gateway
  behind the router). Each gets HTTP GETs only, no sign-in, 3 s timeout: `/`, and for AT&T-looking pages (`.ha` links, BGW/5268AC/NVG)
  `/cgi-bin/sysinfo.ha`, `broadbandstatistics.ha`, `nattable.ha`, `logs.ha`, `eventlog.ha`. Parsing is generic and pure: table rows,
  two-cell label/value pairs, "sessions in use/available", sessions per address, log rows with a date cell classified by words
  (restart, line, address, wifi). `Judge`: table >= 80% full or 3+ line events = Warning; restarted within a day or 2+ restarts = Info.
  Unknown makes get `WhereIsTheLog` by words in the title/server.
- **Blips**: `DropDetector` counts 1-2 s internet losses per minute (`Blips`), the seconds lost (`BlipSeconds`) and blips in which the
  router missed too (`BlipsLocal`, so local vs beyond). `NetMonitorReport.BlipCheck` rates them per monitored hour (>= 4 Warning,
  >= 20 Problem, needs 10 minutes), per day and by hour, and the overview gives the share of tests answered. The overview chart has
  a blips lane (in the drop colour `Bad`, so it never looks like an app's series).
- **Before and after** (`NetworkChanges.cs`): `marks.jsonl` holds the user's changes (time, text up to 80 characters), added on the
  page (Mark a change…) or with `--network-mark`. `NetCompare.Compare` (pure) measures the stretch after a mark (to the next mark or
  now) against one as long before it (at least a day, stopping at the previous mark), per monitored hour: drops a day, blips an hour,
  online %, typical internet time. Under an hour of monitoring on either side = too early; a third fewer = better, half again more
  = worse. The 3 newest marks are compared in the drop report right after the overview, and drawn as dashed lines on the chart.
- **Stress tests** (`NetworkLoad.cs`, the only parts that send real traffic, and only on a click): `BloatTest` pings 1.1.1.1 every
  200 ms idle (5 s), then during 4 parallel downloads (`speed.cloudflare.com/__down`) and 4 chunked uploads (`__up`) of 10 s each;
  grade by the median increase (A+ < 5 ms, A < 30, B < 60, C < 200, D < 400, F). `BurstTest` opens N TCP connections (plain connect,
  no data) to port 443 of 1.1.1.1, 1.0.0.1, 8.8.8.8, 8.8.4.4, 9.9.9.9 and 149.112.112.112 spread over 5 s, plus N/2 one-off DNS
  queries from separate UDP ports, holds them 15 s while pinging the router and 1.1.1.1 every 250 ms, then pings 5 s more. Problem
  when >= 5% of connects fail, internet loss rises to >= 5%, or the internet is gone afterwards; the router's own loss says whether
  the router or what is past it gave up. `Judge` for both is pure.
- **Notifications** (`NetworkAlerts.cs`): `alerts.json` in the log folder (`Drops`, `Patterns`, `MinDropSeconds`, both off by
  default) is written by the page and re-read by the monitor every 30 s, so no restart. `AlertPolicy` (pure): "down" once a drop has
  lasted MinDropSeconds, "back" when it ends (drops at least that long); 4 drop alerts in 10 minutes pause them for 30 minutes with one
  "keeps dropping" alert; patterns (3+ drops or 20+ blips in the last hour, a finished drop with an activity spike) at most every 2
  hours per kind. `TrayNotifier` shows them without WinRT: a message-only STATIC window, a tray icon (`Shell_NotifyIcon` NIM_ADD) and
  its balloon (NIF_INFO), which Windows 10/11 turn into a normal notification; the icon is removed after 10 s. The monitor shows at
  most one every 8 s from a queue of 5.
- **Page**: toolbar (Check my network, Stop, Copy report, Choose DNS… = Network page), the monitor card (switch, live status from
  `status.json` every 2 s, report range, Show drop report, Mark a change…, Open log folder) and results drawn by `DiagnosticsPage.RenderChecks`.

## Diagnostics (src\Tools\Diagnostic*.cs, PowerState.cs, DriverFinder.cs, src\App\Pages\DiagnosticsPage.cs)

- `Diagnostics.Run` runs `DiagPart` steps and tags every check with its part, so **Run this test again** runs one part and `DiagReport.Merge` swaps
  it in. `DiagCheck.Id` is the stable name used for comparing runs and for remembered answers; never rename one. `FromLogs` marks findings from
  Windows' records (`LastSeen` is the newest event), which the headline and the summary list keep apart from this run's tests.
- `DiagCauses.Apply` (pure) fills "What it could be". Rule a cause out (`NotIt`) only when the measurement proves it; otherwise use `Found` with
  what was measured. Causes that only the person can check stay open.
- `DiagNotes` (`diagnostics.json`) keeps ticks and explained events for 60 days, tied to the machine name because Export configuration carries the file.
- `DriverFinder` uses the Windows Update agent (COM, through PowerShell). Only a parsed GUID may reach the elevated install script.
- **Load tests**: `DeepTests.cs` (each core alone through thread affinity, memory patterns, what Windows logged meanwhile, Windows' files), `GpuTest.cs`
  (DirectX 11 compute and pixel shaders through COM function tables, in a child process `--gpu-test INDEX SECONDS` that writes `P` progress lines and one
  `R` JSON line). Every GPU slice stays near 25 to 40 ms: Windows resets a card after 2 s. Memory tests always leave `ReserveMb` free.
- **Sound**: `AudioTest.cs` (WASAPI). `Verdict` and `ToneLevel` are pure. Never save a recording or change the volume.
- `PowerMode` uses `PowerSetUserConfiguredACPowerMode` (Windows 11) and falls back to the overlay functions.

## What's using my PC (src\Tools\Resource*.cs, src\App\Pages\Resources*.cs)

- **Sampler** (`ResourceSampler.cs`): one `NtQuerySystemInformation(SystemProcessInformation)` call per sample gives every
  process's CPU time, private memory, parent and start time; the idle process gives total CPU. Per-process GPU load and VRAM come
  from the PDH counters `\GPU Engine(*)\Utilization Percentage` and `\GPU Process Memory(*)\Dedicated Usage`
  (or `Local Usage` where that is smaller: Dedicated Usage leaks for long-running programs; see `GpuCounters.Smaller`) (sum per engine type,
  then the busiest engine per adapter); DXGI maps adapter LUIDs to names and NVML gives each NVIDIA card's watts, limit and load.
  `ResourceNames.Group` folds processes into apps: same image name, and hosted helpers (WebView2 and similar) count under their
  parent. Names come from a small Windows map, then `NetActivity.FriendlyName`, then the file description.
- **Network**: `NetCounters` reads each process's bytes in and out with `NtQueryInformationProcess(ProcessNetworkIoCounters = 114)`, Windows
  11 24H2 and later, limited query rights only. Loopback counts. A process that cannot be opened (services, without administrator rights)
  stays unknown (NaN, shown as a dash), never 0. `AdapterTotals` gives the PC's total from the adapters that have a gateway.
- **Advice and ending**: `ResourceAdvice.Now` (pure) turns a sample into findings. `ProcessEnder` checks the start time before it
  ends a process, so a reused pid is never hit, and refuses itself, pid 4 and below, and `ResourceNames.CannotEnd`.
- **Recorder** (`ResourceRecorder.cs`): `--resource-recorder` runs before the app's instance mutex, like the network monitor
  (mutex `Local\TweakBench.ResourceRecorder` plus the data-folder suffix, quit event, HKCU Run value, EcoQoS). Power is read every
  second and averaged; a record is written every 5 s. Off by default (`AppSettings.ResourceRecorder`).
- **Format**: `Logs\resources\resources-yyyy-MM-dd.tsv`, one `r1` line per record (time, CPU, memory, cards, then the top apps by
  CPU, GPU, VRAM, memory and network). 1.21.0 added a `net|down|up` field and two trailing app fields; both are optional. Past days are gzipped; `ResourceLog.Tidy` keeps `ResourceKeepDays` (7 to 365, default 30) and at most
  1 GB, never touching today. `Append` repairs a cut-off last line.
- **Timeline** (`ResourceTimeline`, pure): buckets, top apps, busiest moments, gaps and the text report used by the page, Copy report
  and `--resource-report [--hours N] [--at TIME [--minutes N]]`. `ResourceChart` draws card power plus stacked CPU, GPU and memory
  lanes on one time axis.
## Motherboard (src\Tools\Board*.cs, src\App\Pages\MotherboardPage.cs, src\App\Pages\BoardDrawing.cs)

- Read-only. `BoardReader` fills a `BoardSnapshot` off the UI thread: the raw SMBIOS table (`GetSystemFirmwareTable`, types 2, 9 and 17), PCI
  devices and link widths (cfgmgr32), drive sizes (WMI, 10 s limit) and widths from nvidia-smi (15 s limit). Each part fails alone. No serial
  number or device id is kept. The reading stays in memory until Refresh.
- `BoardMap.Resolve` ties a device to a slot by PCI address: the nearest address on the device's path to the root that a type 9 row also gives.
  `Win32_SystemSlot` is not used, because it reads those address bytes one position off.
- A board is drawn only when manufacturer, product and revision match a `BoardProfile` exactly. Other boards get the firmware's own list. To add a
  board, add a profile to `BoardProfiles`: coordinates, firmware names and a complete lane table from the maker's manual. Made-up layouts belong in tests.
- Never guess. A socket is Free or Shared only when the profile covers the processor, both cards are present, the measured widths equal the
  documented ones, every drive was matched and the shared sockets were read. Otherwise it is Unknown, with the reason.
- `BoardMap.Preview` adds a drive to a copy of the sockets in use. The detected state is never changed.
- The drawing keeps the approved dark look in both themes. Every slot is a Button; the state is always in words as well as colour, and Unknown and
  Disabled have dashed outlines. The pop-up is drawn in the page (not a ToolTip) so touch, keyboard, Escape and screenshots work the same way.
- Rear ports: `UsbReader` asks each USB hub (read-only IOCTLs, no administrator rights) for its ports, speeds and connector types. `RearPorts` joins
  the USB 2.0 and USB 3 halves of a socket and puts them on the profile's `RearPorts` by controller PCI path and USB 2.0 port number. Windows does not
  say where a port is, so those places are inferred per board; `AppSettings.RearPorts` holds the person's corrections (a swap, saved as differences).
- Slower (amber) needs three facts: the device reports a faster generation, the connection does not use it, and the port's documented speed is higher.
  A missing answer is never called slower. A USB 3 hub shows on both halves, so only the USB 3 half counts then.
- `PortFinder` (Identify a port) reads once a second only while it is open and the page is showing, for at most five minutes.

## GPU power limit (src\Tools\GpuPower.cs, src\App\Pages\GpuPowerPage.cs)

- Reads `nvidia-smi --query-gpu=index,name,uuid,power.draw,power.limit,power.default_limit,power.min_limit,power.max_limit
  --format=csv,noheader,nounits` through `ISystem.Run` (tests use MemorySystem). Sets a limit with `nvidia-smi -i <uuid> -pl <watts>`
  (administrator); cards are addressed by UUID, never by index, and whole watts inside the driver's min/max are the only values sent.
  Above-default values need a confirmation. Reset = `-pl <default>` (nvidia-smi has no reset switch).
- "All NVIDIA cards" applies a share of each default (100% to 50%), clamped to each card's minimum. The page polls every 2 s while
  visible (not marked busy); per-card controls are kept while the set of cards is unchanged, so a slider being dragged is not reset.
- Start-up: the driver forgets limits on restart. `AppSettings.GpuPowerAtStartup` keeps the task `\Tweak Bench\GPU power limits`
  (Task Scheduler XML via `schtasks /create /xml`, SYSTEM, boot + 1 min and any sign-in + 30 s, one Exec of nvidia-smi from the Windows
  folder per card below default) in step after every change; no card below default = the task is deleted. The task is read back from
  `schtasks /query /xml` to show what runs. It is hardware-specific (card UUIDs), so Export / import carries only the setting.
- AMD/Intel adapters (WMI `Win32_VideoController`) are listed as not supported.

## Other PCs (src\Tools\Sharing.cs, src\Tools\ShareSettings.cs, src\App\Pages\SharePage.cs)

Copy settings from another PC on the same network: the asking PC reads, compares and applies through the normal Review & apply. Nothing
on the network can change a PC.

- **Files**: `%LOCALAPPDATA%\Tweak Bench\sharing` (a sibling of `data`, so Export / import never carries it): `identity.json` (random
  32-hex id plus the MachineGuid it was made on; a copied folder makes a new id), `peers.json` (paired PCs; each pair's 32-byte key is
  DPAPI CurrentUser-protected), `pairing.json` (the code shown, its expiry and the last result), `status.json` (the agent), `sharing.log`.
  Read-modify-write goes through `sharing.lock` (a FileShare.None lock file, so an elevated app and the normal-rights agent agree).
- **Agent** (`ShareAgent`, `--share-agent`, `ShareAgentControl` like the resource recorder: mutex `Local\TweakBench.Sharing` plus the
  data-folder suffix, quit event, HKCU Run value `Tweak Bench Sharing`, started through `NormalRights.Start`, setting
  `AppSettings.Sharing`). Listens on UDP and TCP 47630 (all addresses; answers only private, link-local, CGNAT and loopback senders).
  Retries the port every minute. Builds the snapshot (`ShareSnapshots.Build`: every catalog tweak's state, `ByTweakBench` = touched by
  this PC's history as in `AutoProfile.Touched`, plus GPU limits below default as hardware items) only when asked, cached 60 s.
  `HistoryStore.ReadOnly` reads history without the load path's rename-aside. The updater stops it with the monitor and recorder; the
  App Maintenance installer must stop it too (quit event, or end `Tweak Bench.exe --share-agent`) before replacing the exe.
- **Discovery**: UDP `{"tb":"discover","v":1}` to 255.255.255.255 and each up IPv4 adapter's subnet broadcast; agents answer
  `{"tb":"here", id, name, version, pairing}` by unicast. SIO_UDP_CONNRESET is turned off on both sockets.
- **Wire**: TCP, one JSON object per message after a 4-byte big-endian length (at most 8 MB), 15 s timeouts, one exchange per connection.
- **Pairing** (SPAKE2, RFC 3526 group 14, g = 2, q = (p-1)/2; M and N = SHA-512 expansions of fixed labels, squared; w = SHA-256 of the
  6 digits mod q; 256-bit secret exponents; peer elements must satisfy 1 < v < p-1 and v^q = 1). The PC being paired with opens a
  window (`PairingWindow.Open`: crypto-random 6 digits, 5 minutes). Client: `pair1 {id, name, x}`. Agent: `PairingWindow.Take` (one try:
  the code is cleared at once), `pair2 {id, name, y, confirm_server}`. Client checks it, sends `pair3 {confirm_client}`; agent checks,
  saves the peer, answers `paired`. Transcript hash = SHA-256 of the length-prefixed label, both ids, X, Y, K and w; confirms and the
  long-term key are HMACs of it with fixed labels. Both PCs store each other, so either can read the other while its sharing is on.
- **Requests**: `hello {id, na}` -> `challenge {nb, proof = HMAC(key, "server proof", na, nb, server id, client id)}` -> `request {what,
  name, mac = HMAC(key, "client proof", na, nb, what, client id)}`. Session key = HMAC(key, "session", na, nb). `settings` answers
  `{iv, ct, mac}`: AES-256-CBC with HMAC(session, "encrypt"), then HMAC-SHA256 with HMAC(session, "authenticate") over iv and ct.
  `unpair` removes the asker and answers `unpaired` with an HMAC of the session.
- **Compare** (`ShareCompare.Compare`, pure): their on/off against this PC's status; same, not in this version (`NotHere`) and not
  on/off there (`NotThere`) are counted. A difference is ticked when it can be applied, was changed by Tweak Bench there and is not in
  `ShareHardware` (power plans, hibernate, never sleep, USB suspend, GPU scheduling, power throttling, print spooler). Unavailable here
  = not applicable. `ShareComparison.Plan` puts turn-offs before turn-ons; `ToProfile` makes a normal profile of the ticked items.
- **Firewall** (`ShareFirewall`, through `ISystem.Run`): `netsh advfirewall firewall add rule name="Tweak Bench sharing (TCP|UDP)"
  dir=in action=allow program=<exe> protocol=... localport=47630 remoteip=localsubnet profile=private,domain` (delete then add, admin);
  `show rule` exit code says whether it exists. Public networks come from `Get-NetConnectionProfile` (read-only).
- **Page** (`SharePage`, id `share`): This PC (switch, status, firewall and public-network notes, Pair a new PC with a code dialog that
  polls `pairing.json`), Paired PCs (Compare settings, Unpair), On this network (Search again, Connect by address, Pair), and the
  comparison with a tick per difference, Tick suggested / all / none, Review & apply (stages through `TweakModel.StagePlan`) and Save as
  profile. Rows that need administrator rights (when not elevated) or are blocked by the wrong-account rule cannot be ticked.

### Profile format (for other tools)

A profile is `data\profiles\<name>.json` (also what Export… writes): `{ "Schema": 1, "Name", "CreatedUtc" (ISO 8601 UTC), "Machine" (the
PC it came from), "Tweaks": [ { "Id": "<category>.<name>", "On": true|false } ] }`. Ids are permanent; ids this version does not know are
ignored. Other PCs saves only the rows the user ticked (hardware-specific rows are never ticked for them). A tool that sets up a fresh
PC applies one with `--apply-profile`, or drops it into the profiles folder for the user to apply with History > Profiles > Review & apply.

### Applying without a window (`src\Core\ProfileApply.cs`)

- The README has the arguments, exit codes and report. `ProfileApply.Host` supplies everything Windows-specific, so the tests run the
  whole command against `MemorySystem`.
- **Scopes split changes, not tweaks** (`ChangeScope`, `Engine.InScope`: `Machine` = `NeedsAdmin`, `User` = the rest). `Engine.Status` and
  `Engine.Apply` take a scope and then judge, make, save and roll back only those changes. The app always uses `All`.
- A scoped "on" entry in history holds only its half. `CannotUndo` and `Undo` look at the changes an entry holds. `TurnOff` collects the
  saved values from every open entry, newest first, and a scoped "off" leaves an entry open while its other half is still on.
- Order: "off" before "on"; alternatives (which include the power plans) last among the "off" ones and first among the "on" ones, because other
  tweaks set values inside the active plan. If a profile asks for two alternatives, the last one listed wins and the other is
  reported as failed. States are read again afterwards, because exit code 0 promises a match.
- **Locks.** The app and the command both hold `Local\TweakBench.App` and `Global\TweakBench.Data.<Paths.DataId>`. The second one is per data
  folder and is visible from every session, so SYSTEM is not blocked by a person's window but the same account is.
- HKCU `Software\Policies` is writable only for administrators (`RegValue.IsUserPolicy`). The user pass tries and reports the refusal;
  the dry run predicts it.

## Notification pop-up position (src\Notify, helper)

No Windows setting or API positions toast pop-ups, so a separate helper moves the window after Windows places it.

- **Helper.** `Tweak Bench Notifications.exe` is built by `Build.ps1` from `src\Core` + `src\Notify` + `helper\*.cs` plus a version
  source generated into the build stage from `src\App\Release.cs` (so its version always equals the app's). No WPF, no window,
  the same `app.manifest` (PerMonitorV2, asInvoker); it runs NOT elevated. The app starts it for an elevated caller through
  `NormalRights.Start` (borrowed normal token, as for the File Explorer restart).
- **Identification.** On the tested Windows 11 build every pop-up is one persistent top-level window of `ShellExperienceHost.exe`,
  class `Windows.UI.Core.CoreWindow`, title "New notification". It is not returned by `EnumWindows` (shell z-order band), so it is
  found with `FindWindowEx` loops, the owning process image name and the title (`ToastWindow`). When idle it is visible but
  DWM-cloaked with zero height; a pop-up uncloaks it and gives it a height. Titles for other display languages are learned from a
  test notification and kept in `AppSettings.NotificationTitles`.
- **Hooks.** `SetWinEventHook` (out of context, skip own process) on `EVENT_OBJECT_SHOW`..`LOCATIONCHANGE` and
  `CLOAKED`..`UNCLOAKED`, limited to the ShellExperienceHost process of this session; the process is re-resolved every few seconds
  and the window is always re-found, never cached. A slow poll is a safety net. A loop guard allows at most 12 moves per
  appearance (the shell re-places the window when content changes).
- **Spot model.** `NotificationSpot` anchors the visible card, not the window: monitor id (device interface path, stable across
  restarts) with the device name as fallback, horizontal anchor (left/center/right), vertical anchor (top/bottom) and offsets in
  DIPs from the work area. The card sits inside the window with transparent margins (insets 16/30/16/14 DIPs). `NotificationPlacement`
  is pure and unit-tested: `SpotFromCard`, `CardRect` (clamped inside the work area), `TargetWindowRect`, `Resolve`, `Preset`,
  `Describe`. A spot on a missing screen falls back to the main screen.
- **Layout and DPI (measured live on 26H2).** Rectangles are physical pixels (the helper thread is PerMonitorV2). The shell
  draws the card (or a stack of cards) at the window's bottom-left corner, 16 DIPs in from the left and 14 DIPs up from the bottom,
  at the DPI of the monitor the window is on, and keeps the content's pixel height when the window is resized: a shorter window
  cuts the card off (tried both in one step and after the move). So the helper measures the card where the shell placed it
  (`CardSizeDip`; it waits up to 400 ms for the fully grown pop-up in the corner), never changes the window height, and places the
  window by the card's bottom-left. On a monitor with another DPI the card is redrawn at that monitor's scale inside a window
  that is too wide; the width is trimmed to the card plus its side margins (the transparent rest still catches clicks), and
  trimming stops for the session if the shell sets the width back within 300 ms. The transparent band above the card (about
  115 px on a 100% screen when the main screen is 150%) cannot be trimmed and catches clicks while the pop-up shows.
- **Status file.** `logs\notifications-status.json` (machine-local, written atomically, at most once per second): pid, version,
  exe path, state (moving, waiting, off, stopped, error), moved count, last pop-up title and rectangles, last error. The app reads
  it for the status line and compares the helper's version and path with its own. `logs\notifications.log` rotates at 256 KB.
- **Control.** Named objects in the user's session: mutex `Local\TweakBench.Notifications` (single instance) and events
  `Local\TweakBench.Notifications.Reload` and `.Quit`, created with an ACL for the same user so an elevated app can signal them.
  Reload makes it re-read `settings.json` (it also notices file changes). On quit a visible pop-up is moved back to the main
  screen's bottom-right corner.
- **Run value.** `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Tweak Bench Notifications` = the quoted helper path. Written when
  the option is turned on, removed when it is turned off; on every app start the app repairs the value and restarts a helper that
  is old or runs from another path (this also restores the feature after Export / import on a new PC). The installer's uninstaller
  removes the value and stops the helper.

## Updates (src\Tools\SelfUpdate.cs, src\App\UpdateBanner.cs)

- Installed copies only: the exe's folder must equal InstallLocation in the Inno uninstall key
  `{D6E52E38-BF97-4330-94EE-82B154EEA445}_is1` (HKCU, then HKLM). Build folders such as C:\dev\Windows never check or update.
- On open, `CheckForUpdates` (default on) reads the public TB publisher record from the fixed raw GitHub URL. Require
  schema 1, app TB, matching version and hash in the immutable release URL, full SHA-256 and expected byte count.
  No files download from the release until Update now. This integrity check trusts the publishing account.
- Reject conflicting work before and after downloading. Require the precise byte length, executable header and SHA-256
  before asking recorders to stop. On handoff failure, restore configured monitors and keep the app open.
- After saving pending choices, invoke a hidden standard-rights PowerShell finisher in memory. Wait for the old process,
  recheck the installer under a read lock, run it with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /LOG=...`,
  write `version|exit code` to logs\update-result.txt and reopen Tweak Bench. The next start reports the result.
- An install for all users (uninstall key only under HKLM, `SelfUpdate.InstalledForAllUsers`) cannot be updated with standard
  rights: Inno keeps the previous install mode, respawns with `/ALLUSERS` and aborts with "must be logged in as an administrator"
  (exit code 1). For that install the finisher is started with `runas` (one UAC prompt; declining keeps the app open), skips the
  refuse-elevation check, passes `/ALLUSERS`, and reopens the app through `explorer.exe` so it runs as the signed-in user.
- Development never runs an installer (hard rule 2): tests cover the version parsing, folder match, download check, script and
  result text only.

## Testing

- `Build.ps1 -OutputDirectory <scratch> -Test` builds `build\TweakBench.Tests.exe`; run it with `TWEAKBENCH_DATA` pointing at a temp
  folder. Tests never touch the real PC.
- `"<scratch>\Tweak Bench.exe" --audit <file>` reads every tweak's state on this PC (read-only) — use it to confirm detection works.
- `--render <folder>` screenshots every page from demo data; run it on a hidden desktop:
  `& 'C:\dev\App Maintenance\shared\Invoke-HiddenDesktop.ps1' -File <script> -Log <log>` (or `-Command`).

## App standards

Visible Restart button; version in `src\App\Release.cs` + dated `CHANGELOG.md` embedded and shown in the app; Export / import
configuration through the shared helper (whole `data` folder: settings.json, history.json, profiles\); installer only through the
4:00 AM queue; App Management entry; never interrupt active work (Restart waits while busy).
