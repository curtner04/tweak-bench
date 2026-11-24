using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TweakBench.Tools
{
    /// <summary>How much an event (or a problem found in the logs) matters. Lower is more important.</summary>
    public enum Importance { Serious = 0, WorthALook = 1, ForYourInformation = 2, UsuallyHarmless = 3, NotExplained = 4 }

    /// <summary>A plain-English explanation of one event.</summary>
    public sealed class EventExplanation
    {
        public string Title = "";
        /// <summary>What the event means.</summary>
        public string Meaning = "";
        /// <summary>What to do about it, or null when nothing is needed.</summary>
        public string Advice;
        public Importance Importance;
        public string Topic = EventKnowledge.TopicWindows;
        public bool Known = true;
    }

    /// <summary>A Windows stop code (the code on a blue screen) in plain words.</summary>
    public sealed class StopCode
    {
        public uint Code;
        public string Name = "";
        public string Meaning = "";
        /// <summary>"memory", "driver", "graphics", "disk", "hardware", "power", "system", "power-button" or "other".</summary>
        public string Kind = "other";
        public string Hex { get { return "0x" + Code.ToString("X8", CultureInfo.InvariantCulture); } }
    }

    /// <summary>
    /// What well-known System and Application log events mean, in plain words. Explanations follow Microsoft's documentation of each
    /// event (Kernel-Power 41, EventLog 6008, the bug check code reference, Display 4101, WHEA-Logger, disk, NTFS and volume manager
    /// events, Service Control Manager) and the common understanding of which events are routine noise.
    /// </summary>
    public static class EventKnowledge
    {
        public const string KernelGeneral = "Microsoft-Windows-Kernel-General";
        public const string KernelPower = "Microsoft-Windows-Kernel-Power";
        public const string KernelBoot = "Microsoft-Windows-Kernel-Boot";
        public const string PowerTroubleshooter = "Microsoft-Windows-Power-Troubleshooter";
        public const string WindowsUpdate = "Microsoft-Windows-WindowsUpdateClient";
        public const string BugCheckProvider = "Microsoft-Windows-WER-SystemErrorReporting";
        public const string Whea = "Microsoft-Windows-WHEA-Logger";
        public const string Scm = "Service Control Manager";
        public const string Wer = "Windows Error Reporting";
        public const string MemoryDiagnostics = "Microsoft-Windows-MemoryDiagnostics-Results";
        public const string UserProfiles = "Microsoft-Windows-User Profiles Service";
        public const string KernelPnp = "Microsoft-Windows-Kernel-PnP";
        public const string Dcom = "Microsoft-Windows-DistributedCOM";
        public const string TimeService = "Microsoft-Windows-Time-Service";

        public const string TopicCrashes = "Crashes and restarts";
        public const string TopicHardware = "Hardware";
        public const string TopicGraphics = "Graphics";
        public const string TopicDisks = "Disks";
        public const string TopicMemory = "Memory";
        public const string TopicUpdates = "Updates";
        public const string TopicApps = "Apps";
        public const string TopicServices = "Services";
        public const string TopicNetwork = "Network";
        public const string TopicSleep = "Sleep and power";
        public const string TopicWindows = "Windows";

        /// <summary>Intel wired network drivers: event 27 = link down, 32 = link up (language-independent).</summary>
        public static readonly string[] IntelNetworkDrivers = { "e1dexpress", "e1rexpress", "e1iexpress", "e1cexpress", "e2fexpress", "e2fnexpress", "e1qexpress", "e1yexpress" };

        public static string ImportanceName(Importance i)
        {
            switch (i)
            {
                case Importance.Serious: return "Serious";
                case Importance.WorthALook: return "Worth a look";
                case Importance.ForYourInformation: return "For your information";
                case Importance.UsuallyHarmless: return "Usually harmless";
                default: return "Not explained";
            }
        }

        sealed class Rule
        {
            public int[] Ids;
            public Func<LogEvent, bool> When;
            public Importance Importance;
            public string Topic;
            public Func<LogEvent, string> Title;
            public Func<LogEvent, string> Meaning;
            public string Advice;
        }

        static readonly Dictionary<string, List<Rule>> byProvider = new Dictionary<string, List<Rule>>(StringComparer.OrdinalIgnoreCase);
        static readonly List<Rule> anyProvider = new List<Rule>();
        static readonly Dictionary<uint, StopCode> stopCodes = new Dictionary<uint, StopCode>();

        static void Add(string provider, int[] ids, Importance importance, string topic, string title, string meaning, string advice = null, Func<LogEvent, bool> when = null)
        {
            AddF(provider, ids, importance, topic, e => title, e => meaning, advice, when);
        }

        static void AddF(string provider, int[] ids, Importance importance, string topic, Func<LogEvent, string> title, Func<LogEvent, string> meaning, string advice = null, Func<LogEvent, bool> when = null)
        {
            var r = new Rule { Ids = ids, Importance = importance, Topic = topic, Title = title, Meaning = meaning, Advice = advice, When = when };
            if (provider == null) { anyProvider.Add(r); return; }
            List<Rule> list;
            if (!byProvider.TryGetValue(provider, out list)) byProvider[provider] = list = new List<Rule>();
            list.Add(r);
        }

        static int[] I(params int[] ids) { return ids; }

        const string DriverAdvice = "Update the drivers for your graphics card, chipset and network adapter from their makers' websites, and think about anything you installed shortly before this started.";
        const string MemoryAdvice = "Test the memory (Windows Memory Diagnostic, or MemTest86 for a longer test). If the memory runs with an XMP or EXPO speed profile, try it off or at a lower speed for a few days. Update the motherboard's BIOS/UEFI.";
        const string HardwareAdvice = "Check temperatures and remove any processor or memory overclock or undervolt (including XMP/EXPO and Curve Optimizer) to test. Update the BIOS/UEFI. If it keeps happening at stock settings, the part named in the event may be failing.";
        const string PcieAdvice = "Reseat the card or SSD named in the event, check its power cables or riser, update the BIOS/UEFI and chipset driver, and try setting that slot to PCIe Gen 4 (or lower) in the BIOS.";
        const string DiskAdvice = "Back up anything important now. Then check the drive's health (the maker's tool, or CrystalDiskInfo) and reseat or replace its cable if it has one.";
        const string ChkdskAdvice = "Run a disk check on that drive (chkdsk /f, or the drive's Properties > Tools > Check).";

        static EventKnowledge()
        {
            AddStopCodes();

            // ---- start-up, shutdown and crashes ----
            AddF(KernelPower, I(41), Importance.Serious, TopicCrashes,
                e => Num(e.Get("BugcheckCode")) != 0 ? "Windows restarted after a blue screen crash" : "Windows stopped without shutting down properly",
                e => "Windows started again without having shut down first. "
                    + (Num(e.Get("BugcheckCode")) != 0 ? "It had crashed with stop code " + StopHex(Num(e.Get("BugcheckCode"))) + "." :
                       IsSet(e.Get("PowerButtonTimestamp")) || IsTrue(e.Get("LongPowerButtonPressDetected")) ? "No stop code was recorded, and the power button had been pressed." :
                       "No stop code was recorded. The PC most likely froze, lost power, or was reset or unplugged; a crash Windows could not record is also possible."),
                "See \"What matters\" for what led up to it. One-off events after a power cut are nothing to worry about; repeats point at hardware, drivers or power.");
            Add("EventLog", I(6008), Importance.Serious, TopicCrashes, "The previous shutdown was unexpected",
                "Windows noticed at start-up that it had not shut down properly last time. The time in the message is roughly when it stopped.",
                "Look at the events just before that time, or at \"What matters\".");
            AddF(BugCheckProvider, I(1001), Importance.Serious, TopicCrashes,
                e => { var s = StopCodeOf(e); return s != null ? "Blue screen crash: " + s.Name : "Blue screen crash"; },
                e => { var s = StopCodeOf(e); return "Windows crashed with a blue screen and restarted." + (s != null ? " " + s.Meaning : ""); },
                "See the advice for this stop code under \"What matters\".");
            Add(KernelGeneral, I(12), Importance.ForYourInformation, TopicCrashes, "Windows started", "Windows began starting up at this time (the event is saved a little later, once logging has started).");
            Add(KernelGeneral, I(13), Importance.ForYourInformation, TopicCrashes, "Windows reached the last stage of shutting down",
                "Windows reached the last stage of shutting down at this time. A few seconds of final disk and registry writing and the restart or power-off itself follow; after that, until Windows starts again, the time belongs to the PC's firmware (BIOS/UEFI) and the boot loader. The \"last shutdown\" status in the next start-up check confirms it finished cleanly.");
            Add("EventLog", I(6005), Importance.ForYourInformation, TopicCrashes, "Event logging started", "The event log service started, usually 20 to 40 seconds after Windows began starting.");
            Add("EventLog", I(6006), Importance.ForYourInformation, TopicCrashes, "Event logging stopped (shutting down)", "The event log service stopped as part of a normal shutdown or restart.");
            Add("EventLog", I(6009), Importance.ForYourInformation, TopicCrashes, "Windows version at start-up", "Windows recorded its version as it started.");
            Add("EventLog", I(6013), Importance.ForYourInformation, TopicCrashes, "How long Windows had been running", "Windows records how long it has been running once a day and once when the event log service starts.");
            AddF("User32", I(1074), Importance.ForYourInformation, TopicCrashes,
                e => (IsRestartType(e.Get("param5")) ? "Restart" : "Shutdown") + " requested by " + Requester(e.Get("param1")),
                e => "Something asked Windows to " + (IsRestartType(e.Get("param5")) ? "restart" : "shut down") + ". Who: " + (e.Get("param1") ?? "unknown")
                    + (string.IsNullOrEmpty(e.Get("param3")) ? "" : ". Reason given: " + e.Get("param3")) + ".");
            Add("User32", I(1076), Importance.ForYourInformation, TopicCrashes, "Reason given for an unexpected shutdown", "Someone typed a reason for the last unexpected shutdown.");
            AddF(KernelPower, I(109), Importance.ForYourInformation, TopicCrashes,
                e => Num(e.Get("ShutdownActionType")) == 5 ? "Windows began restarting" : "Windows began shutting down",
                e => "The kernel started the final step of a shutdown or restart. This is normal.");
            AddF(KernelBoot, I(20), Importance.ForYourInformation, TopicCrashes,
                e => string.Equals(e.Get("LastBootGood"), "false", StringComparison.OrdinalIgnoreCase) ? "Windows' start-up check: the previous start-up did not finish"
                    : string.Equals(e.Get("LastShutdownGood"), "false", StringComparison.OrdinalIgnoreCase) ? "Windows' start-up check: the previous shutdown did not finish"
                    : "Windows' start-up check: the previous shutdown and start-up finished fine",
                e => "At every start Windows checks whether the previous shutdown and the previous start-up completed, and numbers its start-ups (this is number " + (e.Get("LastBootId") ?? "?") + ").");
            Add(KernelBoot, I(27), Importance.ForYourInformation, TopicCrashes, "Start-up type", "How Windows started: 0 = a full start, 1 = Fast Startup (a light hibernate), 2 = waking from hibernate.");
            AddF(KernelBoot, I(30), Importance.ForYourInformation, TopicCrashes,
                e => "The PC's own start-up took " + FirmwareSeconds(e) + " seconds",
                e => "How long the PC's firmware (BIOS/UEFI) took before it handed over to Windows: checking the memory and devices and starting the graphics card.");
            Add(KernelBoot, I(29), Importance.WorthALook, TopicCrashes, "Windows could not start in one go", "The boot manager reported a failure while starting Windows (often a failed Fast Startup or hibernate resume).", "If this repeats, turn off Fast Startup or run Startup Repair.");
            Add(KernelBoot, I(32), Importance.ForYourInformation, TopicCrashes, "Time spent waiting at the start-up screen", "How long the boot loader waited for you (for example at a BitLocker or boot menu prompt).");
            Add(KernelBoot, null, Importance.UsuallyHarmless, TopicCrashes, "Start-up details", "Windows records details of each start-up (boot options, security features, timing). They are routine.");
            AddF(KernelPower, I(86), Importance.Serious, TopicHardware,
                e => "The PC shut down because it was too hot",
                e => "A temperature sensor reached its critical limit and the PC was shut down to protect the hardware.",
                "Clean the dust out of the PC, check that all fans spin and that the processor cooler is seated properly, and remove any overclock.");

            // ---- sleep and power ----
            Add(KernelPower, I(42), Importance.ForYourInformation, TopicSleep, "The PC went to sleep", "Windows put the PC to sleep (or hibernate).");
            Add(KernelPower, I(107), Importance.ForYourInformation, TopicSleep, "The PC woke from sleep", "Windows resumed from sleep or hibernate.");
            Add(KernelPower, I(506, 507), Importance.ForYourInformation, TopicSleep, "Screen-off standby (Modern Standby) started or ended", "The PC entered or left low-power standby.");
            Add(KernelPower, I(566), Importance.ForYourInformation, TopicSleep, "Power state change", "Windows recorded a change of power state (for example the screen turning off, or sleep).");
            AddF(KernelPower, I(187), Importance.ForYourInformation, TopicSleep,
                e => "A program asked for sleep or shutdown" + (string.IsNullOrWhiteSpace(e.Get("ApiCallerName")) ? "" : ": " + e.Get("ApiCallerName")),
                e => "A program asked Windows to change the power state (sleep, hibernate or shut down).");
            Add(KernelPower, I(172, 105, 55, 130, 131, 174, 238, 242, 243, 244, 245, 577), Importance.ForYourInformation, TopicSleep, "Power information", "Routine power-management information.");
            Add(KernelPower, I(125, 126, 137), Importance.UsuallyHarmless, TopicSleep, "Firmware power information", "The firmware reported its power and temperature-zone setup. Routine.");
            AddF(PowerTroubleshooter, I(1), Importance.ForYourInformation, TopicSleep,
                e => "The PC woke from sleep" + (string.IsNullOrWhiteSpace(e.Get("WakeSourceText")) ? "" : " (woken by " + e.Get("WakeSourceText") + ")"),
                e => "The PC came out of a low-power state. The message says when it went to sleep and what woke it.",
                "If the PC wakes by itself, the \"Wake source\" in the message names the device or timer that did it.");
            Add("Microsoft-Windows-Kernel-Processor-Power", I(37), Importance.UsuallyHarmless, TopicSleep, "The processor speed was limited by the firmware", "The BIOS/UEFI held the processor back for a moment, usually for temperature or power. It is common and harmless when it happens now and then. The BIOS does not say why.", "If it happens all the time while gaming, check the cooling.");
            Add("Microsoft-Windows-Kernel-Processor-Power", I(55), Importance.UsuallyHarmless, TopicSleep, "Processor power features", "Windows recorded which power features each processor core has. Routine at start-up.");
            Add("Microsoft-Windows-UserModePowerService", I(12), Importance.UsuallyHarmless, TopicSleep, "A program changed the power plan", "An app (often a graphics or motherboard utility) switched the power plan.");

            // ---- hardware (WHEA): fatal by id, level or text; corrected otherwise ----
            Add(Whea, I(3), Importance.ForYourInformation, TopicHardware, "Hardware error reporting notice", "The hardware error reporting system logged a notice.");
            AddF(Whea, I(48), Importance.Serious, TopicMemory, e => "Fatal memory error", e => "The memory reported an error it could not correct. Windows usually crashes right after one of these.", MemoryAdvice);
            AddF(Whea, I(49), Importance.WorthALook, TopicMemory, e => "Corrected memory error", e => "The memory found an error and fixed it by itself. One now and then is not a problem; many mean the memory or its settings are not stable.", MemoryAdvice);
            AddF(Whea, null, Importance.Serious, TopicHardware,
                e => "Fatal hardware error" + Component(e, " in the "),
                e => "The hardware reported an error it could not correct" + Component(e, " in the ") + ". Windows usually crashes right after one of these." + (IsBootRecord(e) ? " It was recorded at start-up, about the session before." : ""),
                HardwareAdvice, IsFatalWhea);
            AddF(Whea, null, Importance.WorthALook, TopicHardware,
                e => "Corrected hardware error" + Component(e, " in the "),
                e => "The hardware found an error and fixed it by itself" + Component(e, " in the ") + ". One now and then is not a problem; many in a row mean a part or a setting is not stable.",
                HardwareAdvice);

            // ---- graphics ----
            Add("Display", I(4101), Importance.WorthALook, TopicGraphics, "The graphics driver stopped responding and recovered",
                "The graphics card stopped responding for a couple of seconds. Windows reset the driver and carried on; screens flicker or go black briefly when this happens.",
                "Update the graphics driver (or go back to the previous one if this started after an update). Check the graphics card's temperature and remove any overclock.");
            Add("nvlddmkm", null, Importance.WorthALook, TopicGraphics, "NVIDIA graphics driver error", "The NVIDIA graphics driver reported an error.", "Update or reinstall the NVIDIA driver. Repeated errors with black screens can also mean power or cable problems.");
            Add("amdkmdag", null, Importance.WorthALook, TopicGraphics, "AMD graphics driver error", "The AMD graphics driver reported an error.", "Update or reinstall the AMD driver.");
            Add("igfx", null, Importance.WorthALook, TopicGraphics, "Intel graphics driver error", "The Intel graphics driver reported an error.", "Update the Intel graphics driver.");

            // ---- disks ----
            Add("disk", I(7), Importance.Serious, TopicDisks, "A drive has a bad block", "Part of a drive could not be read or written.", DiskAdvice);
            Add("disk", I(52), Importance.Serious, TopicDisks, "A drive says it is about to fail", "The drive's own health check (S.M.A.R.T.) predicts it will fail.", "Back up everything on it now and replace the drive.");
            Add("disk", I(11), Importance.WorthALook, TopicDisks, "A drive controller reported an error", "Windows could not talk to a drive properly for a moment.", DiskAdvice);
            Add("disk", I(15), Importance.ForYourInformation, TopicDisks, "A drive was not ready yet", "Windows tried to use a drive before it was ready (common after sleep, and with card readers and optical drives).");
            Add("disk", I(51), Importance.WorthALook, TopicDisks, "An error while Windows was swapping memory to disk", "A read or write failed while Windows was moving memory to or from the drive.", DiskAdvice);
            Add("disk", I(153), Importance.WorthALook, TopicDisks, "A drive was slow and Windows had to retry", "A read or write took too long and was retried. Now and then is harmless; often means a tired drive, cable or controller.", DiskAdvice);
            Add("disk", I(154), Importance.WorthALook, TopicDisks, "A drive reported a hardware error", "A read or write failed because the drive reported a hardware error.", DiskAdvice);
            Add("disk", I(157), Importance.WorthALook, TopicDisks, "A drive disappeared from the system",
                "Windows lost contact with a drive that is not meant to be removed (an internal drive, or an external one that reports as fixed). It is also logged, harmlessly, when a backup mounts or unmounts a virtual disk.", DiskAdvice);
            Add("Ntfs", I(55), Importance.Serious, TopicDisks, "The file system on a drive is damaged", "Windows found damage in the file system structure.", "Back up, then " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1));
            Add("Ntfs", I(131), Importance.Serious, TopicDisks, "File system damage Windows could not repair", "Windows found damage on a drive that it could not repair by itself.", "Back up, then " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1));
            Add("Ntfs", I(130), Importance.WorthALook, TopicDisks, "File system damage was found and repaired", "Windows found damage on a drive and repaired it.", "If this repeats, " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1) + " and check the drive's health.");
            Add("Ntfs", I(132, 133), Importance.ForYourInformation, TopicDisks, "File system repair notices", "Windows is limiting how often it reports file system repairs.");
            Add("Ntfs", I(50, 57, 137), Importance.WorthALook, TopicDisks, "File system problem on a drive", "Windows could not write some data, or found a volume that needs checking.", "If this repeats, " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1));
            AddF("Microsoft-Windows-Ntfs", I(98), Importance.ForYourInformation, TopicDisks,
                e => (e.Message ?? "").IndexOf("healthy", StringComparison.OrdinalIgnoreCase) >= 0 ? "A drive was checked and is healthy" : "A drive was checked at start-up",
                e => "Windows checked a volume at start-up and reports whether it is healthy (the message says).", "If the message says the volume needs repair, " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1));
            Add("Microsoft-Windows-Ntfs", I(140), Importance.WorthALook, TopicDisks, "File system problem on a drive", "Windows could not write some data to a drive.", "If this repeats, check the drive's health and " + ChkdskAdvice.Substring(0, 1).ToLowerInvariant() + ChkdskAdvice.Substring(1));
            Add("storahci", I(129), Importance.WorthALook, TopicDisks, "A SATA drive had to be reset", "A SATA drive stopped responding and Windows reset it.", DiskAdvice + " Turning off SATA link power management in the BIOS can help.");
            Add("stornvme", I(129), Importance.WorthALook, TopicDisks, "An NVMe drive stopped responding", "An NVMe SSD stopped responding and Windows reset it.", "Update the SSD's firmware and the chipset driver. " + DiskAdvice);
            Add("stornvme", I(11), Importance.WorthALook, TopicDisks, "The NVMe controller reported an error", "An NVMe SSD's controller reported an error.", "Update the SSD's firmware and the chipset driver. " + DiskAdvice);
            Add("volmgr", I(161), Importance.Serious, TopicCrashes, "Windows crashed and could not save the crash details", "A crash happened but Windows could not write its crash file, so the details are lost.", "Make sure the system drive has free space and the page file is on (System Properties > Advanced > Performance > Advanced > Virtual memory).");
            Add("volmgr", I(45, 46), Importance.WorthALook, TopicCrashes, "Windows could not prepare to save crash details", "Windows could not set up its crash dump file, so a blue screen would leave no details behind.", "Make sure the system drive has free space and the page file is on (System Properties > Advanced > Performance > Advanced > Virtual memory).");
            Add("volmgr", I(162), Importance.ForYourInformation, TopicCrashes, "Windows saved the crash details", "Windows wrote its crash dump file after a blue screen.");
            Add("volsnap", I(25, 36), Importance.WorthALook, TopicDisks, "Windows lost its restore points for a drive", "All shadow copies (restore points) of a drive were deleted because their storage could not grow (25: not in time, under heavy disk load; 36: the size limit was reached).", "Give System Protection more space (System Properties > System Protection > Configure), or avoid heavy disk work during backups.");
            Add("volsnap", I(33), Importance.ForYourInformation, TopicDisks, "The oldest restore point was removed", "Windows removed the oldest restore point to stay within the space allowed for them.");
            Add("srv", I(2013), Importance.WorthALook, TopicDisks, "A drive is almost full", "A drive is at or near its capacity. A full system drive stops updates and crash details from being saved and can make Windows unstable.", "Free up space (Settings > System > Storage) or move files to another drive.");

            // ---- updates ----
            AddF(WindowsUpdate, I(19), Importance.ForYourInformation, TopicUpdates, e => "Update installed: " + UpdateName(e), e => "Windows Update installed this update.");
            AddF(WindowsUpdate, I(20), Importance.WorthALook, TopicUpdates, e => "Update failed to install: " + UpdateName(e), e => "Windows Update could not install this update. It usually tries again by itself.", "If the same update keeps failing, use \"Reset Windows Update\" on the Repair & tools page and check for updates again.");
            Add(WindowsUpdate, I(43, 44), Importance.ForYourInformation, TopicUpdates, "Update download or installation started", "Windows Update started working on an update.");
            Add(WindowsUpdate, I(21), Importance.ForYourInformation, TopicUpdates, "An update needs a restart", "An update finished its first part and needs a restart to complete.");
            Add(WindowsUpdate, I(16, 25, 31), Importance.ForYourInformation, TopicUpdates, "Windows Update could not check for or download updates", "Windows Update could not check for or download updates (the error code is in the message). A single failure usually fixes itself; repeated failures mean the PC is not being patched.", "If it keeps happening, use \"Reset Windows Update\" on the Repair & tools page.");
            Add("Microsoft-Windows-Servicing", null, Importance.ForYourInformation, TopicUpdates, "Windows component servicing", "Windows recorded a step of installing an update or feature.");
            Add("Microsoft-Windows-Setup", null, Importance.ForYourInformation, TopicUpdates, "Windows update package state", "An update package changed state while installing.");

            // ---- memory test ----
            Add(MemoryDiagnostics, I(1101, 1102), Importance.Serious, TopicMemory, "Windows Memory Diagnostic found errors", "The memory test found errors in the RAM.", "Test one memory module at a time to find the faulty one, and try the memory without its XMP/EXPO profile. Faulty modules should be replaced.");
            Add(MemoryDiagnostics, I(1201, 1202), Importance.ForYourInformation, TopicMemory, "Windows Memory Diagnostic found no errors", "The memory test passed. (A short test cannot rule out every memory problem; MemTest86 runs longer.)");

            // ---- apps ----
            AddF("Application Error", I(1000), Importance.WorthALook, TopicApps,
                e => AppName(e) + " crashed",
                e => AppName(e) + " closed unexpectedly" + (string.IsNullOrEmpty(FaultModule(e)) ? "." : " (the problem was in " + FaultModule(e) + ").") + (IsShellProcess(AppName(e)) ? " This is part of Windows' desktop: when it crashes the screen can go black or the taskbar disappears for a moment." : ""),
                "If it keeps crashing, update or reinstall that app. A crash while Windows is shutting down is usually harmless.");
            AddF("Application Error", I(1005), Importance.WorthALook, TopicDisks,
                e => "Windows could not open a file a program needed",
                e => "Windows closed a program because it could not read a file it needed (a network share, a drive or a storage driver problem). The message names the program and file.",
                "Open the file again; if it repeats, check the drive or network share and run a disk check.");
            AddF("Application Hang", I(1002), Importance.WorthALook, TopicApps,
                e => AppName(e) + " stopped responding",
                e => AppName(e) + " froze and was closed, by you or by Windows." + (IsShellProcess(AppName(e)) ? " This is part of Windows' desktop, so the screen or taskbar may have frozen." : ""),
                "If it keeps freezing, update or reinstall that app.");
            AddF(".NET Runtime", I(1025, 1026), Importance.WorthALook, TopicApps, e => AppName(e) + " crashed", e => AppName(e) + " (a .NET program) closed unexpectedly.", "If it keeps crashing, update or reinstall that app.");
            Add(".NET Runtime", I(1023), Importance.WorthALook, TopicApps, ".NET itself failed", "Part of the .NET runtime failed (Fatal Execution Engine Error). A repeat suggests damaged .NET files or unstable memory rather than a bug in one app.", "Repair or reinstall the .NET runtime, and test the memory if it keeps happening.");
            Add(".NET Runtime", I(1022), Importance.UsuallyHarmless, TopicApps, ".NET profiler notice", "A .NET diagnostic tool attached to a program. Harmless.");
            AddF(Wer, I(1001), Importance.ForYourInformation, TopicApps, e => WerTitle(e), e => WerMeaning(e), null);
            Add(Wer, I(1000), Importance.UsuallyHarmless, TopicApps, "Problem report details", "Windows Error Reporting saved details of a problem.");
            Add("Microsoft-Windows-Resource-Exhaustion-Detector", I(2004), Importance.WorthALook, TopicMemory, "Windows was running low on memory",
                "Windows ran low on memory (RAM plus the page file). The message names the programs using the most.",
                "Close the programs named in the message, check them for memory leaks, and keep the page file on.");
            Add("MsiInstaller", null, Importance.ForYourInformation, TopicApps, "App installer activity", "Windows Installer installed, changed or removed a program.");
            Add("ESENT", null, Importance.UsuallyHarmless, TopicApps, "Windows database engine notice", "The small database engine Windows uses (search, update, store) logged a routine notice.");
            Add("SecurityCenter", null, Importance.ForYourInformation, TopicApps, "Security status update", "Windows Security recorded the state of your antivirus or firewall.");
            Add("Microsoft-Windows-Security-SPP", null, Importance.UsuallyHarmless, TopicWindows, "Windows licensing check", "Windows checked its activation and licensing. Routine.");
            Add("Microsoft-Windows-RestartManager", null, Importance.UsuallyHarmless, TopicApps, "Installer closed programs", "An installer asked Windows to close or restart programs it was updating.");
            Add("VSS", null, Importance.UsuallyHarmless, TopicDisks, "Shadow copy service notice", "The Volume Shadow Copy service (restore points, backups) logged a notice. It matters only when backups fail.");
            Add(UserProfiles, I(1530), Importance.UsuallyHarmless, TopicWindows, "User profile notice", "A program still had parts of your profile open at sign-out and Windows cleaned up. Harmless.");
            Add(UserProfiles, I(1534), Importance.ForYourInformation, TopicWindows, "A profile notification failed", "A part of Windows could not complete a step for your user profile (the error code is in the message).");
            Add(UserProfiles, I(1542), Importance.WorthALook, TopicWindows, "Windows could not load part of your user settings", "Your classes settings file (UsrClass.dat) could not be loaded, which can break Start, file associations or apps for this user.", "Sign out and in again; if it repeats, check the drive's health and the user profile.");
            Add(UserProfiles, I(1511), Importance.Serious, TopicWindows, "Windows signed you in with a temporary profile", "Your normal profile could not be loaded. Changes you make this session are lost when you sign out.", "Restart and sign in again; if it repeats, check the user profile and the drive's health.");
            Add(UserProfiles, I(1515), Importance.WorthALook, TopicWindows, "Windows backed up your user profile", "Windows will try to use the backup profile next time.", "Restart and sign in again; if it repeats, check the user profile and the drive's health.");
            Add("Microsoft-Windows-Winlogon", null, Importance.ForYourInformation, TopicWindows, "Sign-in or sign-out", "Windows recorded a sign-in, sign-out or related step.");
            Add("Microsoft-Windows-WMI", I(10), Importance.UsuallyHarmless, TopicWindows, "WMI filter error", "A leftover management query failed. Harmless.");
            Add("Microsoft-Windows-Search", null, Importance.UsuallyHarmless, TopicApps, "Windows Search notice", "The search indexer logged a notice.");
            Add("Microsoft-Windows-Perflib", null, Importance.UsuallyHarmless, TopicWindows, "Performance counter notice", "A program's performance counters could not be loaded. Harmless.");
            Add("Microsoft-Windows-AppModel-Runtime", null, Importance.UsuallyHarmless, TopicApps, "Store app notice", "A Store app's container logged a routine notice.");
            Add("Microsoft-Windows-AppXDeploymentServer", null, Importance.UsuallyHarmless, TopicApps, "Store app install notice", "Windows recorded a step of installing or updating a Store app.");

            // ---- services ----
            AddF(Scm, I(7031, 7034), Importance.WorthALook, TopicServices,
                e => "The " + ServiceName(e) + " service crashed",
                e => "The background service \"" + ServiceName(e) + "\" stopped unexpectedly." + ServiceAction(e),
                "If it keeps happening, update or reinstall the program the service belongs to. A crash while Windows is shutting down is usually harmless.");
            AddF(Scm, I(7023, 7024), Importance.ForYourInformation, TopicServices,
                e => "The " + ServiceName(e) + " service stopped with an error",
                e => "The service \"" + ServiceName(e) + "\" stopped and reported an error.");
            AddF(Scm, I(7038), Importance.ForYourInformation, TopicServices,
                e => "A service could not sign in: " + ServiceName(e),
                e => "The service \"" + ServiceName(e) + "\" is set to run as an account whose password is wrong or has changed, so it cannot run.",
                "Open Services, check the Log On tab for that service and enter the password again.");
            Add(Scm, I(7043), Importance.ForYourInformation, TopicServices, "A service did not stop in time at shutdown", "A service did not shut down properly when Windows was closing, which can make shutdowns and restarts slow.");
            AddF(Scm, I(7000, 7009, 7011, 7001, 7022, 7026), Importance.ForYourInformation, TopicServices,
                e => e.Id == 7026 ? "A driver did not load at start-up" : e.Id == 7009 || e.Id == 7011 ? "A service was slow to respond" : "A service could not start",
                e => e.Id == 7026 ? "A start-up driver could not load (often for hardware that is not connected)." : "A background service did not start or answer in time. Often harmless if nothing seems broken.");
            AddF(Scm, I(7045), Importance.ForYourInformation, TopicServices, e => "A new service or driver was installed: " + ServiceName(e), e => "A program installed a background service or driver. Check that you recognise it.");
            Add(Scm, I(7040, 7036, 7042), Importance.ForYourInformation, TopicServices, "A service changed", "A service was started, stopped, or had its start type changed.");

            // ---- routine noise ----
            Add(Dcom, I(10016), Importance.UsuallyHarmless, TopicWindows, "A Windows component was refused a COM permission",
                "By design, a built-in Windows component was not given a COM permission. Microsoft documents this as safe to ignore, and it is on nearly every PC. It matters only if the named app is a program you rely on that is failing.");
            Add(Dcom, I(10010, 10001, 10005), Importance.ForYourInformation, TopicWindows, "A program or service did not start or register in time",
                "Something Windows was asked to start (a COM server) did not start or did not register in time. Often a one-off at start-up; look into it if the same one repeats or an app fails at the same time.");
            Add(KernelGeneral, I(1), Importance.UsuallyHarmless, TopicWindows, "The clock was adjusted", "Windows synchronised or changed the system time.");
            Add(KernelGeneral, I(5), Importance.WorthALook, TopicWindows, "A Windows settings file was damaged and repaired",
                "Part of the registry was damaged and Windows recovered it; some recent changes may have been lost. It usually follows an unclean shutdown, a failing drive or unstable memory.",
                "If it follows a crash or a forced power-off, that is the likely cause. Otherwise check the drive's health and test the memory.");
            Add(KernelGeneral, I(6), Importance.WorthALook, TopicWindows, "Windows could not save part of its settings",
                "Windows could not write part of the registry to disk.", "Check the drive's health and test the memory. " + DiskAdvice);
            Add(KernelGeneral, I(15, 16, 20), Importance.UsuallyHarmless, TopicWindows, "Routine registry or clock housekeeping", "Windows reorganised a settings file or updated its leap-second setting. Routine.");
            Add(TimeService, I(36), Importance.ForYourInformation, TopicNetwork, "The clock has not synced for a while", "Windows has not been able to sync its clock for a long time. Check the Windows Time service and the network.");
            Add(TimeService, I(129, 134), Importance.ForYourInformation, TopicNetwork, "Windows could not find its time server", "The clock service could not find or reach its time server and will retry.");
            Add(TimeService, null, Importance.UsuallyHarmless, TopicNetwork, "Clock sync notice", "The Windows clock service changed its time source or logged a routine sync notice.");
            Add("Microsoft-Windows-DNS-Client", I(1014, 1012), Importance.UsuallyHarmless, TopicNetwork, "A web address took too long to look up", "A name lookup timed out. It happens on every PC now and then, especially while the network comes up.");
            Add("Schannel", null, Importance.UsuallyHarmless, TopicNetwork, "Secure connection notice", "A secure (TLS) connection was refused or closed by one side. Very common and harmless unless an app you use cannot connect.");
            Add("Tcpip", I(4199), Importance.WorthALook, TopicNetwork, "Another device is using this PC's IP address", "Two devices on the network have the same address, so one of them loses its connection.", "Restart the router, or set the PC to get its address automatically.");
            Add("Tcpip", I(4227, 4231), Importance.ForYourInformation, TopicNetwork, "Network connection limits reached", "Windows ran short of network ports or connections for a moment.");
            Add("Microsoft-Windows-NDIS", I(10400), Importance.ForYourInformation, TopicNetwork, "The network adapter was reset", "The network adapter reset itself, briefly interrupting the connection.", "If it happens often, update the network driver.");
            Add("Microsoft-Windows-NDIS", I(10401), Importance.UsuallyHarmless, TopicNetwork, "Network adapter reset finished", "The network adapter finished resetting.");
            Add("Microsoft-Windows-WLAN-AutoConfig", null, Importance.ForYourInformation, TopicNetwork, "Wi-Fi connection change", "The Wi-Fi connected, disconnected or changed network.");
            Add("NetBT", null, Importance.UsuallyHarmless, TopicNetwork, "Old Windows networking notice", "The legacy NetBIOS networking logged a notice. Harmless on home networks.");
            Add("BTHUSB", null, Importance.UsuallyHarmless, TopicHardware, "Bluetooth adapter notice", "The Bluetooth adapter reported a limitation (for example it cannot store pairing keys for the BIOS). Harmless.");
            Add("BthEnum", null, Importance.UsuallyHarmless, TopicHardware, "Bluetooth device notice", "A Bluetooth device connected, disconnected or reported a routine problem.");
            Add("TPM", null, Importance.UsuallyHarmless, TopicHardware, "Security chip (TPM) check", "Windows checked the TPM security chip. Routine.");
            Add("Microsoft-Windows-TPM-WMI", null, Importance.UsuallyHarmless, TopicHardware, "Security chip (TPM) notice", "Windows logged a routine TPM notice.");
            Add(KernelPnp, I(400, 410, 420, 441, 442), Importance.UsuallyHarmless, TopicHardware, "Device notice", "A device was set up, started, removed, or had its settings carried over. Routine.");
            Add(KernelPnp, I(219), Importance.UsuallyHarmless, TopicHardware, "A device driver did not load", "A driver did not load, often because of start-up timing. Look into it only if the named device does not work.");
            Add(KernelPnp, I(225), Importance.ForYourInformation, TopicHardware, "A program stopped a device from being safely removed", "The program named in the message kept a device in use, so it could not be ejected.");
            Add(KernelPnp, I(411), Importance.ForYourInformation, TopicHardware, "A device had a problem starting", "A device did not start properly. The message names the device and the problem code.", "If that device does not work, update or reinstall its driver.");
            Add(KernelPnp, I(430), Importance.ForYourInformation, TopicHardware, "A device needs a driver", "Windows found a device but its driver is not fully installed.", "Install the driver from the device maker or Windows Update.");
            Add("Microsoft-Windows-IsolatedUserMode", null, Importance.UsuallyHarmless, TopicWindows, "Security feature started", "A Windows security feature (Credential Guard, Windows Hello) started. Routine.");
            Add("Microsoft-Windows-Wininit", null, Importance.UsuallyHarmless, TopicWindows, "Start-up security notice", "Windows started its sign-in security at boot. Routine.");
            Add("Microsoft-Windows-Configuration-Change-Monitor", null, Importance.UsuallyHarmless, TopicWindows, "Configuration change recorded", "Windows noted that a setting changed. Routine.");
            Add("Microsoft-Windows-FilterManager", null, Importance.UsuallyHarmless, TopicWindows, "File system filter notice", "A file system filter (antivirus, OneDrive and similar) loaded or unloaded. Routine.");
            Add("Microsoft-Windows-Hyper-V-Hypervisor", null, Importance.UsuallyHarmless, TopicWindows, "Virtualization started", "Windows' hypervisor (used for security features and virtual machines) started. Routine.");
            Add("Microsoft-Windows-Subsys-SMSS", null, Importance.UsuallyHarmless, TopicWindows, "Start-up notice", "A routine message from early Windows start-up.");
            Add("Microsoft-Windows-HttpEvent", null, Importance.UsuallyHarmless, TopicNetwork, "Web server component notice", "Windows' built-in HTTP component logged a routine notice.");
            Add("Microsoft-Windows-GroupPolicy", null, Importance.UsuallyHarmless, TopicWindows, "Policy processing notice", "Windows applied (or could not reach) group policy. On a home PC this is harmless.");
            Add("Microsoft-Windows-Defrag", null, Importance.UsuallyHarmless, TopicDisks, "Drive optimisation", "Windows optimised (trimmed or defragmented) a drive.");
            Add("Microsoft-Windows-Eventlog", I(104), Importance.ForYourInformation, TopicWindows, "An event log was cleared", "Someone or something cleared an event log, so older events are gone.");

            // Wired network links: Intel drivers log 27 (down) and 32 (up), whatever the language; other drivers only by their English text.
            const string LinkDown = "The wired network connection dropped. This is normal when the PC starts, restarts or sleeps, or when a cable or router is unplugged; when it happens at random it can mean a cable, port or router problem.";
            const string LinkAdvice = "If the connection drops while you use the PC, try another cable or router port and update the network driver.";
            foreach (string driver in IntelNetworkDrivers)
            {
                Add(driver, I(27), Importance.ForYourInformation, TopicNetwork, "The network link went down", LinkDown, LinkAdvice);
                Add(driver, I(32), Importance.UsuallyHarmless, TopicNetwork, "The network link came back up", "The wired network connection is up again.");
            }
            Add(null, I(27), Importance.ForYourInformation, TopicNetwork, "The network link went down", LinkDown, LinkAdvice,
                e => (e.Message ?? "").IndexOf("disconnect", StringComparison.OrdinalIgnoreCase) >= 0 || (e.Message ?? "").IndexOf("link is down", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        /// <summary>The plain-English explanation of an event (never null; unknown events get a generic one).</summary>
        public static EventExplanation Explain(LogEvent e)
        {
            Rule rule = Find(e);
            if (rule != null)
            {
                var x = new EventExplanation { Importance = rule.Importance, Topic = rule.Topic, Advice = rule.Advice };
                try { x.Title = rule.Title(e); x.Meaning = rule.Meaning(e); }
                catch (Exception) { x.Title = e.FirstLine(); x.Meaning = ""; }
                if (e.Is(Whea) && IsPcie(e)) x.Advice = PcieAdvice;
                return x;
            }
            var u = new EventExplanation { Known = false, Importance = Importance.NotExplained, Topic = TopicWindows, Title = e.FirstLine(140) };
            if (string.IsNullOrWhiteSpace(u.Title)) u.Title = FriendlyProvider(e.Provider) + " event " + e.Id;
            u.Meaning = e.IsError || e.IsWarning
                ? "Tweak Bench has no plain-English explanation for this one; Windows' own description is below. Errors and warnings like this are common and many are harmless. It matters when it repeats often or lines up with a problem you noticed."
                : "A routine information event. Windows' own description is below.";
            return u;
        }

        static Rule Find(LogEvent e)
        {
            List<Rule> list;
            if (byProvider.TryGetValue(e.Provider ?? "", out list))
                foreach (Rule r in list)
                    if ((r.Ids == null || Array.IndexOf(r.Ids, e.Id) >= 0) && (r.When == null || r.When(e))) return r;
            foreach (Rule r in anyProvider)
                if ((r.Ids == null || Array.IndexOf(r.Ids, e.Id) >= 0) && (r.When == null || r.When(e))) return r;
            return null;
        }

        /// <summary>The provider name without the "Microsoft-Windows-" prefix.</summary>
        public static string FriendlyProvider(string provider)
        {
            provider = provider ?? "";
            return provider.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) ? provider.Substring(18) : provider;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Parses decimal or 0x-hex text; 0 when empty or invalid.</summary>
        public static ulong Num(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return 0;
            ulong v;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : 0;
            return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        static bool IsSet(string text) { return Num(text) != 0; }
        static bool IsTrue(string text) { return string.Equals((text ?? "").Trim(), "true", StringComparison.OrdinalIgnoreCase); }
        static string StopHex(ulong code) { return "0x" + ((uint)code).ToString("X8", CultureInfo.InvariantCulture); }

        /// <summary>True when User32 1074's shutdown type (param5) is a restart.</summary>
        public static bool IsRestartType(string param5) { return (param5 ?? "").IndexOf("restart", StringComparison.OrdinalIgnoreCase) >= 0; }

        /// <summary>The firmware (BIOS/UEFI) part of a start-up in seconds, from Kernel-Boot 30 (LoadOSImageStart, milliseconds), or 0.</summary>
        public static double FirmwareSeconds(LogEvent e)
        {
            ulong ms = Num(e.Get("LoadOSImageStart"));
            return ms == 0 || ms > 3600000 ? 0 : Math.Round(ms / 1000.0);
        }

        /// <summary>True for a WHEA event that reports an error the hardware could not correct.</summary>
        public static bool IsFatalWhea(LogEvent e)
        {
            if (!e.Is(Whea)) return false;
            if (e.Id == 1 || e.Id == 16 || e.Id == 18 || e.Id == 20 || e.Id == 46 || e.Id == 48) return true;
            if (e.Id == 3 || e.Id == 49) return false;
            if (e.IsError) return true;
            return (e.Message ?? "").IndexOf("fatal hardware error", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>True when a WHEA event was recorded at start-up about the session before (Error Source: BOOT).</summary>
        public static bool IsBootRecord(LogEvent e) { return Regex.IsMatch(e.Message ?? "", @"Error Source:\s*BOOT", RegexOptions.IgnoreCase); }

        static bool IsPcie(LogEvent e) { return Regex.IsMatch(e.Message ?? "", @"Component:\s*PCI", RegexOptions.IgnoreCase); }

        static string Component(LogEvent e, string prefix)
        {
            var m = Regex.Match(e.Message ?? "", @"component:\s*([^\r\n]+)", RegexOptions.IgnoreCase);
            if (!m.Success) return "";
            string c = m.Groups[1].Value.Trim().TrimEnd('.');
            string friendly = c;
            if (c.IndexOf("Processor Core", StringComparison.OrdinalIgnoreCase) >= 0 || c.Equals("Processor", StringComparison.OrdinalIgnoreCase)) friendly = "processor";
            else if (c.IndexOf("Northbridge", StringComparison.OrdinalIgnoreCase) >= 0) friendly = "processor's memory controller";
            else if (c.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) >= 0) friendly = "memory";
            else if (c.IndexOf("PCI Express", StringComparison.OrdinalIgnoreCase) >= 0) friendly = "PCI Express connection (graphics card, SSD or another card)";
            else if (c.IndexOf("PCI", StringComparison.OrdinalIgnoreCase) >= 0) friendly = "PCI device or bus";
            else if (c.IndexOf("Cache", StringComparison.OrdinalIgnoreCase) >= 0) friendly = "processor cache";
            return prefix + friendly;
        }

        /// <summary>Who asked for a restart, in plain words, from the process path in event 1074.</summary>
        public static string Requester(string process)
        {
            string p = (process ?? "").ToLowerInvariant();
            if (p.Contains("mousocoreworker") || p.Contains("usoclient") || p.Contains("wuauclt") || p.Contains("\\uus\\") || p.Contains("musnotification")) return "Windows Update";
            if (p.Contains("trustedinstaller")) return "Windows Update (finishing installing updates)";
            if (p.Contains("explorer.exe") || p.Contains("startmenuexperiencehost")) return "you (from the Start menu)";
            if (p.Contains("winlogon.exe") || p.Contains("logonui")) return "you (from the sign-in or Ctrl+Alt+Del screen)";
            if (p.Contains("shutdown.exe")) return "a shutdown command";
            if (p.Contains("systemsettings")) return "Settings";
            if (p.Contains("msiexec") || p.Contains("setup") || p.Contains("install")) return "an installer";
            if (p.Length == 0) return "an unknown program";
            string name = (process ?? "").Trim();
            int paren = name.IndexOf(" (", StringComparison.Ordinal);
            if (paren > 0) name = name.Substring(0, paren);
            int slash = name.LastIndexOf('\\');
            return slash >= 0 ? name.Substring(slash + 1) : name;
        }

        /// <summary>True when event 1074 came from Windows Update.</summary>
        public static bool IsUpdateRestart(LogEvent e) { return e.Is("User32", 1074) && Requester(e.Get("param1")).StartsWith("Windows Update", StringComparison.Ordinal); }

        public static string UpdateName(LogEvent e)
        {
            string n = e.Get("updateTitle");
            if (string.IsNullOrWhiteSpace(n))
            {
                var m = Regex.Match(e.Message ?? "", @"following update(?: with error [^:]+)?:\s*(.+)$", RegexOptions.Multiline);
                n = m.Success ? m.Groups[1].Value.Trim() : "an update";
            }
            return n.TrimEnd('.');
        }

        /// <summary>The error code of a failed update (data field errorCode, or the message), or null.</summary>
        public static string UpdateError(LogEvent e)
        {
            string c = (e.Get("errorCode") ?? "").Trim();
            if (Regex.IsMatch(c, @"^0x[0-9A-Fa-f]{1,8}$")) return "0x" + c.Substring(2).ToUpperInvariant().PadLeft(8, '0');
            var m = Regex.Match(e.Message ?? "", @"error (0x[0-9A-Fa-f]{8})");
            return m.Success ? "0x" + m.Groups[1].Value.Substring(2).ToUpperInvariant() : null;
        }

        // A keyword after a separator ("AnvilAide.Tests.exe", "probe.exe") or as a capitalised last word ("UiTests.exe", "ForgeProbe.exe"),
        // so ordinary names that merely end in those letters ("speedtest.exe", "latest.exe", "PCHealthCheck.exe") do not count.
        static readonly Regex devName = new Regex(@"(^|[._\- ])(tests?|probes?|spike|harness|selftest|testhost|benchmarks?)\.exe$", RegexOptions.IgnoreCase);
        static readonly Regex devCamel = new Regex(@"[a-z0-9](Tests|Checks|Probe|Spike|Harness|Benchmarks?)\.exe$");
        static readonly Regex devPath = new Regex(@"\\bin\\(debug|release)\\|\\obj\\|\\test-results\\", RegexOptions.IgnoreCase);

        /// <summary>
        /// True for a crash of a program that looks like a test, probe or development build: its name ends in a test-like word
        /// (Tests, Probe, Spike, Harness...) after a separator or as a capitalised last word, or it ran from a build output folder
        /// (bin\Debug, bin\Release, obj, test-results).
        /// </summary>
        public static bool IsDevProgram(LogEvent e)
        {
            string name = AppName(e);
            if (devName.IsMatch(name) || devCamel.IsMatch(name)) return true;
            string path = e.Get("AppPath");
            if (string.IsNullOrEmpty(path))
            {
                var m = Regex.Match(e.Message ?? "", @"Faulting application path:\s*([^\r\n]+)");
                path = m.Success ? m.Groups[1].Value.Trim() : "";
            }
            return path.Length > 0 && devPath.IsMatch(path);
        }

        /// <summary>"9MSMLRH6LZF3-Microsoft.WindowsNotepad" -> "WindowsNotepad": a Store app update name without its id and publisher.</summary>
        public static string StoreAppName(string updateName)
        {
            string n = Regex.Replace(updateName ?? "", @"^9[A-Z0-9]{11}-", "");
            int dot = n.LastIndexOf('.');
            if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
            return n.Length > 0 ? n : updateName;
        }

        static readonly string[] shellProcesses = { "dwm.exe", "explorer.exe", "logonui.exe", "winlogon.exe", "csrss.exe", "shellexperiencehost.exe", "startmenuexperiencehost.exe" };

        /// <summary>True for the Windows processes that draw the desktop and sign-in screen.</summary>
        public static bool IsShellProcess(string app) { return Array.IndexOf(shellProcesses, (app ?? "").Trim().ToLowerInvariant()) >= 0; }

        public static string AppName(LogEvent e)
        {
            string n = e.Get("AppName");
            if (string.IsNullOrWhiteSpace(n) && e.Is(".NET Runtime"))
            {
                var dn = Regex.Match(e.Message ?? "", @"Application:\s*(\S+)");
                if (dn.Success) n = dn.Groups[1].Value;
            }
            if (string.IsNullOrWhiteSpace(n)) n = e.Get("0") ?? e.Get("param1");
            if (string.IsNullOrWhiteSpace(n))
            {
                var m = Regex.Match(e.Message ?? "", @"(?:Faulting application name|The program)\s*:?\s*([^\s,]+)");
                n = m.Success ? m.Groups[1].Value : "A program";
            }
            return n.Trim();
        }

        static string FaultModule(LogEvent e)
        {
            string n = e.Get("ModuleName") ?? e.Get("3");
            if (string.IsNullOrWhiteSpace(n))
            {
                var m = Regex.Match(e.Message ?? "", @"Faulting module name:\s*([^\s,]+)");
                n = m.Success ? m.Groups[1].Value : null;
            }
            return n;
        }

        public static string ServiceName(LogEvent e)
        {
            string n = e.Get("param1") ?? e.Get("0");
            if (string.IsNullOrWhiteSpace(n))
            {
                var m = Regex.Match(e.Message ?? "", @"^The (.+?) service", RegexOptions.Multiline);
                n = m.Success ? m.Groups[1].Value : "a";
            }
            return n.Trim();
        }

        static string ServiceAction(LogEvent e)
        {
            if (e.Id != 7031) return "";
            var m = Regex.Match(e.Message ?? "", @"corrective action will be taken in \d+ milliseconds:\s*(.+?)\.", RegexOptions.IgnoreCase);
            return m.Success ? " Windows' response: " + m.Groups[1].Value.Trim() + "." : " Windows was set to restart it.";
        }

        /// <summary>The Windows Error Reporting event name ("LiveKernelEvent", "APPCRASH"...) and its first parameter.</summary>
        public static string WerEventName(LogEvent e, out string p1)
        {
            string m = e.Message ?? "";
            var name = Regex.Match(m, @"Event Name:\s*(\S+)");
            var p = Regex.Match(m, @"^P1:\s*(\S*)", RegexOptions.Multiline);
            p1 = p.Success ? p.Groups[1].Value : (e.Get("P1") ?? e.Get("5"));
            if (name.Success) return name.Groups[1].Value;
            return e.Get("EventName") ?? e.Get("2") ?? "";
        }

        static string WerP2(LogEvent e)
        {
            var p = Regex.Match(e.Message ?? "", @"^P2:\s*(\S*)", RegexOptions.Multiline);
            return p.Success ? p.Groups[1].Value : (e.Get("P2") ?? e.Get("6"));
        }

        /// <summary>The live kernel event code ("141", "1a8"...) of a Windows Error Reporting event, lower case without leading zeros, or null.</summary>
        public static string LiveKernelCode(LogEvent e)
        {
            if (!e.Is(Wer, 1001)) return null;
            string p1;
            if (!WerEventName(e, out p1).Equals("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) return null;
            return (p1 ?? "").Trim().ToLowerInvariant().TrimStart('0');
        }

        static readonly string[] gpuResetCodes = { "141", "117", "193", "1b0" };
        static readonly string[] blackScreenCodes = { "1a8", "1b8" };

        /// <summary>True when Windows recorded the graphics card stopping and its driver being reset (live kernel events 141, 117, 193, 1b0).</summary>
        public static bool IsGraphicsReset(LogEvent e) { string c = LiveKernelCode(e); return c != null && Array.IndexOf(gpuResetCodes, c) >= 0; }

        /// <summary>True when Windows captured a black-screen report (live kernel events 1a8, 1b8).</summary>
        public static bool IsBlackScreenReport(LogEvent e) { string c = LiveKernelCode(e); return c != null && Array.IndexOf(blackScreenCodes, c) >= 0; }

        /// <summary>True for live kernel events about the graphics card or black screens.</summary>
        public static bool IsGraphicsLiveKernel(LogEvent e) { return IsGraphicsReset(e) || IsBlackScreenReport(e); }

        /// <summary>What triggered a black-screen report (P2 of live kernel event 1a8/1b8), in plain words, or null.</summary>
        public static string BlackScreenTrigger(LogEvent e)
        {
            string v = (WerP2(e) ?? "").Trim();
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) v = v.Substring(2);
            v = v.TrimStart('0');
            switch (Num("0x" + (v.Length == 0 ? "0" : v)))
            {
                case 0x8: return "the power button was held down";
                case 0x1: return "a keyboard shortcut";
                case 0xA: return "Windows could not set a screen mode";
                default: return null;
            }
        }

        static string WerTitle(LogEvent e)
        {
            string p1;
            string name = WerEventName(e, out p1);
            if (name.Equals("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) return LiveKernelTitle(p1, e);
            if (name.Equals("BlueScreen", StringComparison.OrdinalIgnoreCase)) return "Problem report about a blue screen crash";
            if (name.StartsWith("AppHang", StringComparison.OrdinalIgnoreCase)) return "Problem report: " + (string.IsNullOrEmpty(p1) ? "an app" : p1) + " stopped responding";
            if (name.Equals("APPCRASH", StringComparison.OrdinalIgnoreCase) || name.StartsWith("BEX", StringComparison.OrdinalIgnoreCase) || name.Equals("MoAppCrash", StringComparison.OrdinalIgnoreCase))
                return "Problem report: " + (string.IsNullOrEmpty(p1) ? "an app" : p1) + " crashed";
            return "Windows saved a problem report" + (name.Length > 0 ? " (" + name + ")" : "");
        }

        static string WerMeaning(LogEvent e)
        {
            string p1;
            string name = WerEventName(e, out p1);
            if (name.Equals("LiveKernelEvent", StringComparison.OrdinalIgnoreCase))
            {
                if (IsBlackScreenReport(e))
                {
                    string trigger = BlackScreenTrigger(e);
                    return "Windows saved diagnostic details about a black or frozen screen" + (trigger != null ? " when " + trigger : "") + ". It is a report, not a crash.";
                }
                return "Windows noticed a driver or device misbehaving (code " + (p1 ?? "?") + ") and recovered without crashing. It saved a report about it.";
            }
            return "Windows Error Reporting saved a report about a problem. The same problem usually has its own event right before this one.";
        }

        /// <summary>A "live kernel event" (Windows recovered from a driver or device problem) in plain words.</summary>
        public static string LiveKernelTitle(string code, LogEvent e = null)
        {
            switch ((code ?? "").Trim().ToLowerInvariant().TrimStart('0'))
            {
                case "141": case "117": return "The graphics card stopped responding (Windows recovered)";
                case "193": case "1b0": return "Graphics driver problem (Windows recovered)";
                case "1a8": case "1b8":
                    {
                        string trigger = e != null ? BlackScreenTrigger(e) : null;
                        return "Windows captured a black-screen report" + (trigger != null ? " (" + trigger + ")" : "");
                    }
                case "1a1": return "The Windows desktop stopped responding for a while (Windows recovered)";
                case "144": return "USB controller problem (Windows recovered)";
                case "15e": return "Network driver problem (Windows recovered)";
                case "15f": return "The PC did not reach its deepest low-power state with the screen off";
                case "1d4": return "USB-C connector problem (Windows recovered)";
                case "1d5": return "A driver took too long to start, stop or power a device (Windows recovered)";
                case "ab": return "Session clean-up problem (Windows recovered)";
                default: return "A driver or device problem (Windows recovered)";
            }
        }

        // ------------------------------------------------------------------ stop codes

        static void S(uint code, string name, string kind, string meaning) { stopCodes[code] = new StopCode { Code = code, Name = name, Kind = kind, Meaning = meaning }; }

        static void AddStopCodes()
        {
            // Source: https://learn.microsoft.com/en-us/windows-hardware/drivers/debugger/bug-check-code-reference2
            S(0x0A, "IRQL_NOT_LESS_OR_EQUAL", "driver", "A driver used memory it was not allowed to. Usually a faulty driver, sometimes unstable memory.");
            S(0x19, "BAD_POOL_HEADER", "driver", "Windows found its kernel memory damaged. Usually a driver, sometimes unstable memory.");
            S(0x1A, "MEMORY_MANAGEMENT", "memory", "Windows found its memory bookkeeping damaged. Most often faulty or unstable RAM (including XMP/EXPO speed profiles), sometimes a driver.");
            S(0x1E, "KMODE_EXCEPTION_NOT_HANDLED", "driver", "A driver hit an error it did not handle.");
            S(0x24, "NTFS_FILE_SYSTEM", "disk", "The file system driver hit a problem, often damage on the drive.");
            S(0x3B, "SYSTEM_SERVICE_EXCEPTION", "driver", "A driver or system component crashed while working for a program. Often a graphics, antivirus or anti-cheat driver.");
            S(0x4E, "PFN_LIST_CORRUPT", "memory", "Windows' list of memory pages was damaged, by a driver or by faulty or unstable RAM (memory speed profiles such as XMP or EXPO are a common cause).");
            S(0x50, "PAGE_FAULT_IN_NONPAGED_AREA", "memory", "Windows tried to use memory that was not there. Faulty RAM, a driver, or (less often) the drive.");
            S(0x7A, "KERNEL_DATA_INPAGE_ERROR", "disk", "Windows could not read part of itself back from the drive. Usually the drive, its cable or its controller.");
            S(0x7B, "INACCESSIBLE_BOOT_DEVICE", "disk", "Windows could not reach the drive it starts from: often after an update, a storage driver or controller-mode change, or drive trouble.");
            S(0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "driver", "A driver hit an error it did not handle.");
            S(0x7F, "UNEXPECTED_KERNEL_MODE_TRAP", "hardware", "The processor hit a condition Windows could not handle. Often hardware or overclocking.");
            S(0x8E, "KERNEL_MODE_EXCEPTION_NOT_HANDLED", "driver", "A driver or system component hit an error it did not handle, usually a bad memory access. Most often a driver; sometimes unstable memory or an overclock.");
            S(0x9C, "MACHINE_CHECK_EXCEPTION", "hardware", "The processor reported a fatal hardware error.");
            S(0x9F, "DRIVER_POWER_STATE_FAILURE", "power", "A driver did not finish going to sleep, waking up or shutting down in time.");
            S(0xA0, "INTERNAL_POWER_ERROR", "power", "Windows' power management hit a fatal error, often while going to sleep or hibernating.");
            S(0xA5, "ACPI_BIOS_ERROR", "power", "The BIOS/UEFI's power-management tables have a problem Windows cannot work with. A BIOS update usually fixes it.");
            S(0xBE, "ATTEMPTED_WRITE_TO_READONLY_MEMORY", "driver", "A driver tried to write to memory that is read-only.");
            S(0xC2, "BAD_POOL_CALLER", "driver", "A driver misused kernel memory.");
            S(0xC4, "DRIVER_VERIFIER_DETECTED_VIOLATION", "driver", "Driver Verifier caught a driver breaking the rules (Driver Verifier is a test tool someone turned on).");
            S(0xC5, "DRIVER_CORRUPTED_EXPOOL", "driver", "A driver damaged kernel memory.");
            S(0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", "driver", "A driver used memory it was not allowed to. Network, graphics and USB drivers are common culprits.");
            S(0xE0, "ACPI_BIOS_FATAL_ERROR", "power", "The BIOS/UEFI reported a fatal power-management error. A BIOS update usually fixes it.");
            S(0xE2, "MANUALLY_INITIATED_CRASH", "other", "Someone triggered the crash on purpose (a keyboard shortcut or a debugger).");
            S(0xEA, "THREAD_STUCK_IN_DEVICE_DRIVER", "graphics", "The graphics driver got stuck waiting for the graphics card.");
            S(0xED, "UNMOUNTABLE_BOOT_VOLUME", "disk", "Windows could not mount the drive it starts from: often file system damage or a failing drive.");
            S(0xEF, "CRITICAL_PROCESS_DIED", "system", "A process Windows cannot run without stopped. Damaged system files, a failing drive or a driver.");
            S(0xF4, "CRITICAL_OBJECT_TERMINATION", "system", "A process Windows cannot run without stopped, often because the drive stopped responding.");
            S(0xF7, "DRIVER_OVERRAN_STACK_BUFFER", "driver", "A driver overran its memory buffer.");
            S(0xFC, "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "driver", "A driver tried to run code from memory that is not allowed to hold code.");
            S(0xFE, "BUGCODE_USB_DRIVER", "driver", "The USB driver hit a fatal problem, often caused by a USB device.");
            S(0x101, "CLOCK_WATCHDOG_TIMEOUT", "hardware", "A processor core stopped responding. Usually processor overclocking or undervolting, the BIOS, or the processor itself.");
            S(0x109, "CRITICAL_STRUCTURE_CORRUPTION", "driver", "Windows found its core code or data changed. Usually a driver; sometimes faulty memory.");
            S(0x10E, "VIDEO_MEMORY_MANAGEMENT_INTERNAL", "graphics", "The graphics driver's memory handling failed.");
            S(0x113, "VIDEO_DXGKRNL_FATAL_ERROR", "graphics", "Windows' graphics system hit a fatal error.");
            S(0x116, "VIDEO_TDR_FAILURE", "graphics", "The graphics card stopped responding and Windows could not reset its driver.");
            S(0x117, "VIDEO_TDR_TIMEOUT_DETECTED", "graphics", "The graphics card stopped responding.");
            S(0x119, "VIDEO_SCHEDULER_INTERNAL_ERROR", "graphics", "The graphics scheduler found something it could not handle; usually the graphics driver.");
            S(0x124, "WHEA_UNCORRECTABLE_ERROR", "hardware", "The hardware reported an error it could not correct: usually the processor, memory or an overclock/undervolt, sometimes the power supply.");
            S(0x12B, "FAULTY_HARDWARE_CORRUPTED_PAGE", "memory", "Windows found a memory page damaged in a way only hardware can cause. Defective or unstable RAM (including EXPO/XMP) is the usual cause.");
            S(0x133, "DPC_WATCHDOG_VIOLATION", "driver", "A driver (often storage or graphics, or SSD firmware) took far too long.");
            S(0x139, "KERNEL_SECURITY_CHECK_FAILURE", "driver", "Windows caught damaged data in the kernel. A driver, or faulty memory.");
            S(0x13A, "KERNEL_MODE_HEAP_CORRUPTION", "driver", "A driver damaged kernel memory.");
            S(0x144, "BUGCODE_USB3_DRIVER", "driver", "The USB 3 driver hit a fatal problem, often caused by a USB device.");
            S(0x154, "UNEXPECTED_STORE_EXCEPTION", "disk", "Windows' memory compression store hit an error. Often the drive, sometimes memory.");
            S(0x18B, "SECURE_KERNEL_ERROR", "system", "The secure kernel (used by Windows security features) hit an error.");
            S(0x1C8, "MANUALLY_INITIATED_POWER_BUTTON_HOLD", "power-button", "The power button was held down and Windows saved a diagnostic report just before turning off. It is not a fault in itself: the PC had stopped responding and was turned off by hand.");
            S(0x1CA, "SYNTHETIC_WATCHDOG_TIMEOUT", "hardware", "The system stopped responding long enough that a watchdog fired: a hang caused by hardware or a driver.");
            S(0xC000021A, "STATUS_SYSTEM_PROCESS_TERMINATED", "system", "A vital Windows process failed, often after damaged system files or a bad update.");
            S(0xDEADDEAD, "MANUALLY_INITIATED_CRASH1", "other", "Someone triggered the crash on purpose.");
        }

        static readonly uint[] withParameters = { 0x1000007E, 0x1000007F, 0x1000008E, 0x100000EA };

        /// <summary>
        /// The stop code in plain words (unknown codes get a generic description). 0x1000007E, 0x1000007F, 0x1000008E and 0x100000EA are
        /// the same codes as 0x7E, 0x7F, 0x8E and 0xEA. For 0x4E, the first parameter tells a memory fault from a driver bug.
        /// </summary>
        public static StopCode Stop(ulong raw, ulong? param1 = null)
        {
            uint code = (uint)raw;
            if (Array.IndexOf(withParameters, code) >= 0) code &= 0x0FFFFFFFu;
            StopCode s;
            if (!stopCodes.TryGetValue(code, out s))
                return new StopCode { Code = code, Name = "stop code 0x" + code.ToString("X", CultureInfo.InvariantCulture), Kind = "other", Meaning = "Windows hit an error it could not recover from." };
            if (code == 0x4E && param1.HasValue)
            {
                if (param1 == 0x6 || param1 == 0x8D)
                    return new StopCode { Code = code, Name = s.Name, Kind = "memory", Meaning = "Windows' list of memory pages was damaged. With this detail code it is usually faulty or unstable RAM (memory speed profiles such as XMP or EXPO are a common cause), sometimes a driver." };
                if (param1 == 0x7 || param1 == 0x9A)
                    return new StopCode { Code = code, Name = s.Name, Kind = "driver", Meaning = "A driver released or unlocked a memory page wrongly, damaging Windows' list of memory pages." };
            }
            return s;
        }

        /// <summary>The stop code of a blue screen event (BugCheck 1001 or Kernel-Power 41), or null.</summary>
        public static StopCode StopCodeOf(LogEvent e)
        {
            if (e.Is(KernelPower, 41))
            {
                ulong c = Num(e.Get("BugcheckCode"));
                if (c == 0) return null;
                string p = e.Get("BugcheckParameter1");
                return Stop(c, string.IsNullOrEmpty(p) ? (ulong?)null : Num(p));
            }
            if (e.Is(BugCheckProvider, 1001))
            {
                string text = e.Get("param1") ?? e.Get("0") ?? "";
                var m = Regex.Match(text.Length > 0 ? text : e.Message ?? "", @"0x([0-9a-fA-F]{1,8})(?:\s*\(\s*0x([0-9a-fA-F]{1,16}))?");
                if (m.Success) return Stop(Num("0x" + m.Groups[1].Value), m.Groups[2].Success ? Num("0x" + m.Groups[2].Value) : (ulong?)null);
            }
            return null;
        }

        /// <summary>What to do about a blue screen of this kind.</summary>
        public static string StopAdvice(StopCode s)
        {
            switch (s == null ? "other" : s.Kind)
            {
                case "memory": return MemoryAdvice;
                case "driver": return DriverAdvice;
                case "graphics": return "Update the graphics driver (or go back to the previous one if this started after an update). Check the graphics card's temperature, its power cables, and remove any graphics overclock.";
                case "disk": return DiskAdvice;
                case "hardware": return HardwareAdvice;
                case "power": return "Update the chipset, graphics and network drivers and the BIOS/UEFI. If it happens when the PC sleeps, test with sleep turned off for a while.";
                case "system": return "Run \"Check system files\" and \"Repair Windows image\" on the Repair & tools page, and check the drive Windows is on.";
                case "power-button": return "See what made the PC stop responding before the button was held.";
                default: return "If it happens again, note what you were doing. Update Windows, your drivers and the BIOS/UEFI.";
            }
        }
    }
}
